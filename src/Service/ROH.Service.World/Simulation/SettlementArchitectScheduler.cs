using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Service.World.Simulation;

/// <summary>
/// One founding plan per settlement in a flat development sandbox. Scheduling only
/// writes previews. All world mutations require a separate human decision.
/// </summary>
public sealed class SettlementArchitectScheduler(IMongoDatabase database, WorldManifest world, TimeProvider? clock = null)
{
    public const int BatchSize = 8;
    private readonly MongoSettlementStore _settlements = new(database);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly BuildingCatalog _catalog = BuildingCatalog.CreateDevelopmentDefault(world.CatalogVersion);

    public async Task<int> ScheduleAsync(CancellationToken token)
    {
        var retryBefore = _clock.GetUtcNow().UtcDateTime.AddMinutes(-5);
        var due = await _settlements.DueAsync(world, retryBefore, BatchSize, token);
        var store = new MongoBuildingStore(database);
        int recorded = 0;
        foreach (var state in due)
        {
            token.ThrowIfCancellationRequested();
            var preview = await PreviewAsync(store, state, Guid.NewGuid().ToString("N"), token);
            if (await _settlements.TryProposeAsync(state, preview.Proposal, token))
                recorded++;
        }
        return recorded;
    }

    public async Task<bool> ReviewAsync(string settlementId, string planId, Guid administrator,
        bool approve, CancellationToken token)
    {
        if (administrator == Guid.Empty || string.IsNullOrWhiteSpace(settlementId) || !Guid.TryParseExact(planId, "N", out _))
            return false;
        if (!approve)
            return await _settlements.TryReviewAsync(null, world, settlementId, planId, ProposalStatus.Rejected,
                administrator, _clock.GetUtcNow().UtcDateTime, token);

        // A standalone MongoDB must never fall back to separate writes. Both
        // placements, their receipts, payment and review commit together.
        return await MongoWorldTransaction.RunAsync(database.Client, async (session, ct) =>
        {
            var state = await _settlements.ForApprovalAsync(session, world, settlementId, planId, ct);
            if (state?.Proposal is not { } shown || state.Control?.Paused == true || state.WorkerCount <= 0)
                return false;
            var store = new MongoBuildingStore(database, session);
            var current = await PreviewAsync(store, state, planId, ct);
            if (current.Plan is null || current.Profile is null || !Matches(shown, current.Proposal))
            {
                // Invalidate the stale approval target. A later batch can issue a new ID.
                await _settlements.TryReviewAsync(session, world, settlementId, planId, ProposalStatus.Blocked,
                    administrator, _clock.GetUtcNow().UtcDateTime, ct);
                return false;
            }
            if (!await _settlements.TryReviewAsync(session, world, settlementId, planId, ProposalStatus.Applied,
                    administrator, _clock.GetUtcNow().UtcDateTime, ct))
                return false;
            var report = await Executor(store).ApplyAsync(current.Profile, current.Plan, ArchitectMode.LiveWorld,
                humanApprovalGranted: true, ct);
            if (report.AppliedCount != current.Plan.Steps.Count)
                throw new InvalidOperationException("Incomplete founding plan. Aborting transaction.");
            return true;
        }, token);
    }

    private static bool Matches(SettlementProposal shown, SettlementProposal current) =>
        current.Status == ProposalStatus.Pending && shown.ChunkRevision == current.ChunkRevision &&
        shown.OwnerId == current.OwnerId && shown.ClaimId == current.ClaimId && shown.Culture == current.Culture &&
        shown.ChunkX == current.ChunkX && shown.ChunkZ == current.ChunkZ &&
        shown.Buildings.SequenceEqual(current.Buildings) && shown.Costs.SequenceEqual(current.Costs);

    private ArchitectExecutor Executor(MongoBuildingStore store) =>
        new(new BuildingPipeline(store, world, _catalog, clock: _clock), store);

    private sealed record Preview(SettlementProposal Proposal, ArchitectProfile? Profile = null, ArchitectPlan? Plan = null);

    private async Task<Preview> PreviewAsync(MongoBuildingStore store, SettlementState state, string planId, CancellationToken token)
    {
        var proposal = new SettlementProposal(planId, ProposalStatus.Blocked, _clock.GetUtcNow().UtcDateTime,
            state.OwnerId.ToString("D"), state.ClaimId, state.Culture, state.ChunkX, state.ChunkZ, 0, [], []);
        Preview Block(BuildingStatus status) => new(proposal with { Blocker = status });

        var profile = state.Culture switch
        {
            ArchitectCulture.Demon => ArchitectProfile.DemonDefault(),
            ArchitectCulture.Elven => ArchitectProfile.ElvenDefault(),
            ArchitectCulture.Dwarven => ArchitectProfile.DwarvenDefault(),
            ArchitectCulture.Human => ArchitectProfile.HumanDefault(),
            _ => null
        };
        if (profile is null || state.OwnerId == Guid.Empty) return Block(BuildingStatus.Invalid);

        var claim = await store.GetClaimByIdAsync(state.ClaimId, token);
        if (claim is null || claim.WorldId != world.WorldId || claim.BaseVersion != world.BaseVersion ||
            claim.OwnerRole != BuildingActorRole.NpcArchitect || claim.OwnerId != state.OwnerId || claim.IsProtected)
            return Block(BuildingStatus.ProtectedZone);

        double originX = (double)state.ChunkX * world.ChunkSizeMeters;
        double originZ = (double)state.ChunkZ * world.ChunkSizeMeters;
        double Center(double min, double max, double origin) =>
            (Math.Max(0, min - origin) + Math.Min(world.ChunkSizeMeters, max - origin)) / 2;
        var objective = new ArchitectObjective(planId, world.Seed, world.WorldId, state.ChunkX, state.ChunkZ,
            Center(claim.MinX, claim.MaxX, originX), Center(claim.MinZ, claim.MaxZ, originZ), 1, false, true);
        var plan = await new DeterministicArchitectPlanner(_clock).PlanAsync(state.OwnerId, profile, objective, token);
        var existing = await store.ListClaimStructuresAsync(state.ClaimId, false, token);
        if (existing.Count + plan.Steps.Count > claim.MaxStructures) return Block(BuildingStatus.LimitReached);

        foreach (var step in plan.Steps)
        {
            if (!_catalog.Prefabs.TryResolve(world, step.PrefabId, out var prefab))
                return Block(BuildingStatus.Invalid);
            double x = originX + step.LocalX, z = originZ + step.LocalZ;
            double halfWidth = prefab.Width / 2, halfDepth = prefab.Depth / 2;
            if (!claim.Contains(x - halfWidth, z - halfDepth) || !claim.Contains(x + halfWidth, z + halfDepth) ||
                await store.OverlapsOtherClaimAsync(claim, x, z, halfWidth, halfDepth, token))
                return Block(BuildingStatus.ProtectedZone);
        }

        long revision = await store.GetChunkRevisionAsync(world.WorldId, world.BaseVersion, state.ChunkX, state.ChunkZ, token);
        var report = await Executor(store).PreviewAsync(profile, plan, ArchitectMode.LiveWorld, token);
        if (!report.Approved)
            return Block(report.Steps.FirstOrDefault(s => s.Status != BuildingStatus.PreviewApproved)?.Status ?? BuildingStatus.Denied);
        // Individual steps may fit the wallet even when their combined cost does not.
        foreach (var cost in report.TotalCost)
            if (await store.GetBalanceAsync(state.OwnerId, world.WorldId, cost.ResourceId, token) < cost.Amount)
                return Block(BuildingStatus.InsufficientResources);

        return new Preview(proposal with
        {
            Status = ProposalStatus.Pending,
            ChunkRevision = revision,
            Buildings = plan.Steps.Select(s => new ProposedBuilding(s.PrefabId, s.LocalX, s.LocalZ, s.RotationDegrees)).ToArray(),
            Costs = report.TotalCost.Select(c => new ProposedCost(c.ResourceId, c.Amount)).ToArray()
        }, profile, plan);
    }
}
