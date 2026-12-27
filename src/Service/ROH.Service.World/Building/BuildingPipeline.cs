using System.Security.Cryptography;
using System.Text;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Service.World.Building;

/// <summary>
/// Shared server-authoritative construction pipeline for both players and NPC
/// architects. Never trusts client-supplied owner, cost, health or permissions.
/// </summary>
public sealed class BuildingPipeline
{
    internal const int CommandsPerSecond = 16;
    private readonly IBuildingStore _store;
    private readonly WorldManifest _world;
    private readonly BuildingCatalog _catalog;
    private readonly Func<double, double, float> _slopeSampler;
    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, RateBucket> _rateLimits = new();
    private readonly Lock _rateGate = new();

    public WorldManifest World => _world;
    public BuildingCatalog Catalog => _catalog;

    public BuildingPipeline(
        IBuildingStore store,
        WorldManifest world,
        BuildingCatalog catalog,
        Func<double, double, float>? slopeSampler = null,
        TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _slopeSampler = slopeSampler ?? ((_, _) => 0f);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<BuildingPreviewResult> PreviewAsync(BuildingActor actor, BuildingCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var evaluation = await EvaluateAsync(actor, command, isPreview: true, token).ConfigureAwait(false);
        return new BuildingPreviewResult(
            evaluation.Status == BuildingStatus.PreviewApproved,
            evaluation.Status,
            evaluation.Reason,
            evaluation.SlopeDegrees,
            evaluation.Cost);
    }

    public Task<BuildingReceipt> ExecuteAsync(BuildingActor actor, BuildingCommand command, CancellationToken token) =>
        ExecuteAsync(actor, command, null, token);

    // Only the server-side executor can attach plan provenance. The wire command has no plan fields.
    internal async Task<BuildingReceipt> ExecuteAsync(BuildingActor actor, BuildingCommand command,
        ArchitectPlacement? placement, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (placement is not null && (actor.Role is not (BuildingActorRole.NpcArchitect or BuildingActorRole.Admin) ||
            command.Type != BuildingCommandType.Place || string.IsNullOrWhiteSpace(placement.PlanId) || placement.StepIndex < 0))
            return new BuildingReceipt(BuildingStatus.Invalid, reason: "Invalid architect placement.");
        if (actor.ActorId == Guid.Empty || actor.WorldId != _world.WorldId)
            return new BuildingReceipt(BuildingStatus.Denied, reason: "Invalid actor or world.");

        if (!TryAcquireRate(actor.ActorId))
            return new BuildingReceipt(BuildingStatus.Throttled, reason: "Rate limit exceeded.");

        if (command.MutationId == Guid.Empty || command.ExpectedRevision < 0)
            return new BuildingReceipt(BuildingStatus.Invalid, reason: "Invalid mutation ID or expected revision.");

        // Charge the request budget once even if MongoDB retries validation.
        if (_store is ITransactionalStore<IBuildingStore> { UseTransactions: true } transactions)
            return await transactions.RunAsync((store, ct) =>
                new BuildingPipeline(store, _world, _catalog, _slopeSampler, _clock)
                    .ExecuteCoreAsync(actor, command, placement, ct), token).ConfigureAwait(false);

        return await ExecuteCoreAsync(actor, command, placement, token).ConfigureAwait(false);
    }

    internal static BuildingReceipt ReplayReceipt(BuildingAuditEntry existing, BuildingActor actor, BuildingCommand command)
    {
        if (existing.ActorId != actor.ActorId || existing.ActorRole != actor.Role ||
            existing.CommandType != command.Type || existing.CommandFingerprint != Fingerprint(actor, command))
            return new BuildingReceipt(BuildingStatus.MutationIdReused, reason: "MutationId was already used for a different command.");
        return new BuildingReceipt(BuildingStatus.Replayed, existing.Revision, existing.StructureId, "Replayed previous receipt.");
    }

    private async Task<BuildingReceipt> ExecuteCoreAsync(BuildingActor actor, BuildingCommand command,
        ArchitectPlacement? placement, CancellationToken token)
    {
        string mutationKey = command.MutationId.ToString("D");

        var existing = await _store.FindReceiptAsync(_world.WorldId, _world.BaseVersion, mutationKey, token).ConfigureAwait(false);
        if (existing is not null)
            return ReplayReceipt(existing, actor, command);

        var eval = await EvaluateAsync(actor, command, isPreview: false, token).ConfigureAwait(false);
        if (eval.Status != BuildingStatus.PreviewApproved)
            return new BuildingReceipt(eval.Status, eval.CurrentRevision, eval.Target?.StructureId, eval.Reason);

        bool debited = false;
        if (eval.Cost.Count > 0 && actor.Role != BuildingActorRole.Admin)
        {
            debited = await _store.TryDebitResourcesAsync(actor.ActorId, _world.WorldId, eval.Cost, token).ConfigureAwait(false);
            if (!debited)
                return new BuildingReceipt(BuildingStatus.InsufficientResources, eval.CurrentRevision, reason: "Insufficient resources.");
        }

        DateTime now = _clock.GetUtcNow().UtcDateTime;
        PlacedStructure next = BuildNextStructure(actor, command, eval, now);
        if (placement is not null) next = next with { ArchitectPlacement = placement };
        bool saved = await _store.TryUpsertStructureAsync(next, eval.CurrentRevision, token).ConfigureAwait(false);
        if (!saved)
        {
            if (debited)
                await _store.CreditResourcesAsync(actor.ActorId, _world.WorldId, eval.Cost, token).ConfigureAwait(false);
            long latest = await _store.GetChunkRevisionAsync(_world.WorldId, _world.BaseVersion, next.ChunkX, next.ChunkZ, token).ConfigureAwait(false);
            return new BuildingReceipt(BuildingStatus.Conflict, latest, reason: "Concurrent chunk modification.");
        }

        if (eval.Refund.Count > 0 && actor.Role != BuildingActorRole.Admin)
            await _store.CreditResourcesAsync(actor.ActorId, _world.WorldId, eval.Refund, token).ConfigureAwait(false);

        long appliedRevision = checked(eval.CurrentRevision + 1);
        var audit = new BuildingAuditEntry(
            Guid.NewGuid().ToString("D"), _world.WorldId, _world.BaseVersion,
            mutationKey, Fingerprint(actor, command), actor.ActorId, actor.Role, command.Type,
            next.StructureId, appliedRevision, BuildingStatus.Applied, eval.Reason, now);
        await _store.TryRecordReceiptAsync(audit, token).ConfigureAwait(false);

        return new BuildingReceipt(BuildingStatus.Applied, appliedRevision, next.StructureId, "Applied.", eval.Cost);
    }

    private async Task<Evaluation> EvaluateAsync(BuildingActor actor, BuildingCommand command, bool isPreview, CancellationToken token)
    {
        if (actor.ActorId == Guid.Empty || actor.WorldId != _world.WorldId)
            return Evaluation.Fail(BuildingStatus.Denied, "Actor is not authorized for this world.");
        if (!double.IsFinite(command.LocalX) || !double.IsFinite(command.Y) || !double.IsFinite(command.LocalZ) ||
            !float.IsFinite(command.RotationDegrees))
            return Evaluation.Fail(BuildingStatus.Invalid, "Non-finite coordinates or rotation.");

        double worldX = (double)command.ChunkX * _world.ChunkSizeMeters + command.LocalX;
        double worldZ = (double)command.ChunkZ * _world.ChunkSizeMeters + command.LocalZ;

        return command.Type switch
        {
            BuildingCommandType.Place => await EvaluatePlaceAsync(actor, command, worldX, worldZ, isPreview, token).ConfigureAwait(false),
            BuildingCommandType.Remove => await EvaluateRemoveAsync(actor, command, token).ConfigureAwait(false),
            BuildingCommandType.Repair => await EvaluateRepairAsync(actor, command, token).ConfigureAwait(false),
            BuildingCommandType.Upgrade => await EvaluateUpgradeAsync(actor, command, token).ConfigureAwait(false),
            _ => Evaluation.Fail(BuildingStatus.Invalid, "Unknown command type.")
        };
    }

    private async Task<Evaluation> EvaluatePlaceAsync(BuildingActor actor, BuildingCommand command, double worldX, double worldZ, bool isPreview, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(command.PrefabId) ||
            !_catalog.Prefabs.TryResolve(_world, command.PrefabId, out var prefab) ||
            !_catalog.TryGetBlueprint(command.PrefabId, out var bp))
            return Evaluation.Fail(BuildingStatus.Invalid, "Unknown or unapproved blueprint.");

        if (!prefab.FitsInChunk(_world, command.LocalX, command.LocalZ))
            return Evaluation.Fail(BuildingStatus.OutOfBounds, "Structure footprint exceeds chunk boundaries.");

        var claim = await _store.GetClaimAtAsync(_world.WorldId, _world.BaseVersion, worldX, worldZ, token).ConfigureAwait(false);
        if (claim is null)
            return Evaluation.Fail(BuildingStatus.NotOwner, "Location is outside any buildable land claim.");
        if (actor.Role == BuildingActorRole.NpcArchitect && claim.OwnerRole == BuildingActorRole.Player)
            return Evaluation.Fail(BuildingStatus.ProtectedZone, "NPC architects cannot modify player-owned land.");
        if (!claim.CanBuild(actor))
            return Evaluation.Fail(claim.IsProtected ? BuildingStatus.ProtectedZone : BuildingStatus.NotOwner, "Actor lacks permission on this land claim.");

        if (actor.Role == BuildingActorRole.Player)
        {
            double dist = Distance3D(actor.PositionX, actor.PositionY, actor.PositionZ, worldX, command.Y, worldZ);
            if (dist > bp.MaxInteractDistanceMeters)
                return Evaluation.Fail(BuildingStatus.OutOfRange, $"Target is {dist:0.0} m away (limit {bp.MaxInteractDistanceMeters:0.0} m).");
        }

        float slope = _slopeSampler(worldX, worldZ);
        if (!float.IsFinite(slope) || slope > bp.MaxSlopeDegrees)
            return Evaluation.Fail(BuildingStatus.SlopeTooSteep, $"Slope {slope:0.0} deg exceeds limit {bp.MaxSlopeDegrees:0.0} deg.", slope: slope);

        long currentRev = await _store.GetChunkRevisionAsync(_world.WorldId, _world.BaseVersion, command.ChunkX, command.ChunkZ, token).ConfigureAwait(false);
        if (!isPreview && currentRev != command.ExpectedRevision)
            return Evaluation.Fail(BuildingStatus.Conflict, $"Expected revision {command.ExpectedRevision} but chunk is at {currentRev}.", currentRev, slope);

        var claimStructures = await _store.ListClaimStructuresAsync(claim.ClaimId, includeRemoved: false, token).ConfigureAwait(false);
        if (claimStructures.Count >= claim.MaxStructures)
            return Evaluation.Fail(BuildingStatus.LimitReached, $"Claim reached maximum of {claim.MaxStructures} structures.", currentRev, slope);

        var chunkStructures = await _store.ListChunkStructuresAsync(_world.WorldId, _world.BaseVersion, command.ChunkX, command.ChunkZ, includeRemoved: false, token).ConfigureAwait(false);
        foreach (var existing in chunkStructures)
        {
            if (!_catalog.Prefabs.TryResolve(_world, existing.PrefabId, out var other))
                continue;
            if (Math.Abs(command.LocalX - existing.LocalX) < ((double)prefab.Width + other.Width) / 2.0 &&
                Math.Abs(command.LocalZ - existing.LocalZ) < ((double)prefab.Depth + other.Depth) / 2.0)
                return Evaluation.Fail(BuildingStatus.Occupied, $"Overlaps existing structure '{existing.StructureId}'.", currentRev, slope);
        }

        if (actor.Role != BuildingActorRole.Admin && !await HasResourcesAsync(actor.ActorId, bp.BuildCost, token).ConfigureAwait(false))
            return Evaluation.Fail(BuildingStatus.InsufficientResources, "Insufficient resources for blueprint.", currentRev, slope, bp.BuildCost);

        return Evaluation.Ok(currentRev, claim, bp, null, slope, bp.BuildCost, []);
    }

    private async Task<Evaluation> EvaluateRemoveAsync(BuildingActor actor, BuildingCommand command, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(command.TargetStructureId))
            return Evaluation.Fail(BuildingStatus.Invalid, "TargetStructureId is required.");

        var target = await _store.GetStructureAsync(command.TargetStructureId, token).ConfigureAwait(false);
        if (target is null || target.IsRemoved || target.WorldId != _world.WorldId || target.BaseVersion != _world.BaseVersion)
            return Evaluation.Fail(BuildingStatus.NotFound, "Structure not found.");

        var claim = await _store.GetClaimByIdAsync(target.ClaimId, token).ConfigureAwait(false);
        if (actor.Role == BuildingActorRole.NpcArchitect && target.OwnerRole == BuildingActorRole.Player)
            return Evaluation.Fail(BuildingStatus.ProtectedZone, "NPC architects cannot remove player structures.");
        if (actor.Role != BuildingActorRole.Admin && target.OwnerId != actor.ActorId && (claim is null || !claim.CanBuild(actor)))
            return Evaluation.Fail(BuildingStatus.NotOwner, "Actor does not own this structure.");

        long currentRev = await _store.GetChunkRevisionAsync(_world.WorldId, _world.BaseVersion, target.ChunkX, target.ChunkZ, token).ConfigureAwait(false);
        if (currentRev != command.ExpectedRevision)
            return Evaluation.Fail(BuildingStatus.Conflict, $"Expected revision {command.ExpectedRevision} but chunk is at {currentRev}.", currentRev);

        var refund = new List<ResourceAmount>();
        // Administrative placement skips the debit. A later NPC removal must not create resources.
        if (_catalog.TryGetBlueprint(target.PrefabId, out var bp) &&
            target.OwnerRole != BuildingActorRole.Admin && bp.RefundRatioOnRemove > 0f)
        {
            foreach (var item in bp.BuildCost)
            {
                long amount = (long)Math.Floor(item.Amount * bp.RefundRatioOnRemove);
                if (amount > 0) refund.Add(new ResourceAmount(item.ResourceId, amount));
            }
        }
        return Evaluation.Ok(currentRev, claim, bp, target, 0f, [], refund);
    }

    private async Task<Evaluation> EvaluateRepairAsync(BuildingActor actor, BuildingCommand command, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(command.TargetStructureId))
            return Evaluation.Fail(BuildingStatus.Invalid, "TargetStructureId is required.");

        var target = await _store.GetStructureAsync(command.TargetStructureId, token).ConfigureAwait(false);
        if (target is null || target.IsRemoved || target.WorldId != _world.WorldId || target.BaseVersion != _world.BaseVersion)
            return Evaluation.Fail(BuildingStatus.NotFound, "Structure not found.");

        var claim = await _store.GetClaimByIdAsync(target.ClaimId, token).ConfigureAwait(false);
        if (actor.Role != BuildingActorRole.Admin && target.OwnerId != actor.ActorId && (claim is null || !claim.CanBuild(actor)))
            return Evaluation.Fail(BuildingStatus.NotOwner, "Actor lacks permission to repair this structure.");
        if (!_catalog.TryGetBlueprint(target.PrefabId, out var bp))
            return Evaluation.Fail(BuildingStatus.Incompatible, "Blueprint missing from catalog.");
        if (target.Health >= target.MaxHealth)
            return Evaluation.Fail(BuildingStatus.Invalid, "Structure is already at full health.");

        long currentRev = await _store.GetChunkRevisionAsync(_world.WorldId, _world.BaseVersion, target.ChunkX, target.ChunkZ, token).ConfigureAwait(false);
        if (currentRev != command.ExpectedRevision)
            return Evaluation.Fail(BuildingStatus.Conflict, $"Expected revision {command.ExpectedRevision} but chunk is at {currentRev}.", currentRev);

        if (actor.Role != BuildingActorRole.Admin && !await HasResourcesAsync(actor.ActorId, bp.RepairCost, token).ConfigureAwait(false))
            return Evaluation.Fail(BuildingStatus.InsufficientResources, "Insufficient resources to repair.", currentRev, 0f, bp.RepairCost);

        return Evaluation.Ok(currentRev, claim, bp, target, 0f, bp.RepairCost, []);
    }

    private async Task<Evaluation> EvaluateUpgradeAsync(BuildingActor actor, BuildingCommand command, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(command.TargetStructureId))
            return Evaluation.Fail(BuildingStatus.Invalid, "TargetStructureId is required.");

        var target = await _store.GetStructureAsync(command.TargetStructureId, token).ConfigureAwait(false);
        if (target is null || target.IsRemoved || target.WorldId != _world.WorldId || target.BaseVersion != _world.BaseVersion)
            return Evaluation.Fail(BuildingStatus.NotFound, "Structure not found.");

        var claim = await _store.GetClaimByIdAsync(target.ClaimId, token).ConfigureAwait(false);
        if (actor.Role == BuildingActorRole.NpcArchitect && target.OwnerRole == BuildingActorRole.Player)
            return Evaluation.Fail(BuildingStatus.ProtectedZone, "NPC architects cannot modify player structures.");
        if (actor.Role != BuildingActorRole.Admin && target.OwnerId != actor.ActorId && (claim is null || !claim.CanBuild(actor)))
            return Evaluation.Fail(BuildingStatus.NotOwner, "Actor lacks permission to upgrade this structure.");
        if (!_catalog.TryGetBlueprint(target.PrefabId, out var currentBp) || currentBp.UpgradeToPrefabId is null)
            return Evaluation.Fail(BuildingStatus.Invalid, "Structure cannot be upgraded.");
        if (!_catalog.TryGetBlueprint(currentBp.UpgradeToPrefabId, out var nextBp))
            return Evaluation.Fail(BuildingStatus.Incompatible, "Upgrade blueprint missing from catalog.");

        long currentRev = await _store.GetChunkRevisionAsync(_world.WorldId, _world.BaseVersion, target.ChunkX, target.ChunkZ, token).ConfigureAwait(false);
        if (currentRev != command.ExpectedRevision)
            return Evaluation.Fail(BuildingStatus.Conflict, $"Expected revision {command.ExpectedRevision} but chunk is at {currentRev}.", currentRev);

        if (actor.Role != BuildingActorRole.Admin && !await HasResourcesAsync(actor.ActorId, currentBp.UpgradeCost, token).ConfigureAwait(false))
            return Evaluation.Fail(BuildingStatus.InsufficientResources, "Insufficient resources to upgrade.", currentRev, 0f, currentBp.UpgradeCost);

        return Evaluation.Ok(currentRev, claim, nextBp, target, 0f, currentBp.UpgradeCost, []);
    }

    private PlacedStructure BuildNextStructure(BuildingActor actor, BuildingCommand command, Evaluation eval, DateTime now)
    {
        return command.Type switch
        {
            BuildingCommandType.Place => new PlacedStructure(
                Guid.NewGuid().ToString("D"), _world.WorldId, _world.BaseVersion, eval.Claim!.ClaimId,
                eval.Blueprint!.PrefabId, actor.ActorId, actor.Role,
                command.ChunkX, command.ChunkZ, command.LocalX, command.Y, command.LocalZ, command.RotationDegrees,
                eval.Blueprint.MaxHealth, eval.Blueprint.MaxHealth, 1, eval.CurrentRevision + 1, false, now),
            BuildingCommandType.Remove => eval.Target! with { IsRemoved = true, Revision = eval.CurrentRevision + 1, UpdatedUtc = now },
            BuildingCommandType.Repair => eval.Target! with { Health = eval.Target.MaxHealth, Revision = eval.CurrentRevision + 1, UpdatedUtc = now },
            BuildingCommandType.Upgrade => eval.Target! with
            {
                PrefabId = eval.Blueprint!.PrefabId,
                MaxHealth = eval.Blueprint.MaxHealth,
                Health = eval.Blueprint.MaxHealth,
                Tier = eval.Target.Tier + 1,
                Revision = eval.CurrentRevision + 1,
                UpdatedUtc = now
            },
            _ => throw new InvalidOperationException("Unsupported command type.")
        };
    }

    private async Task<bool> HasResourcesAsync(Guid ownerId, IReadOnlyList<ResourceAmount> cost, CancellationToken token)
    {
        foreach (var group in cost.GroupBy(c => c.ResourceId, StringComparer.Ordinal))
        {
            long required = group.Sum(x => x.Amount);
            if (required <= 0) continue;
            long have = await _store.GetBalanceAsync(ownerId, _world.WorldId, group.Key, token).ConfigureAwait(false);
            if (have < required) return false;
        }
        return true;
    }

    private bool TryAcquireRate(Guid actorId)
    {
        lock (_rateGate)
        {
            if (!_rateLimits.TryGetValue(actorId, out var bucket))
            {
                bucket = new RateBucket();
                _rateLimits[actorId] = bucket;
            }
            return bucket.TryAcquire(_clock);
        }
    }

    private static string Fingerprint(BuildingActor actor, BuildingCommand command)
    {
        string raw = $"{actor.ActorId:D}|{command.Type}|{command.ExpectedRevision}|{command.PrefabId}|{command.TargetStructureId}|{command.ChunkX}|{command.ChunkZ}|{command.LocalX:R}|{command.Y:R}|{command.LocalZ:R}|{command.RotationDegrees:R}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static double Distance3D(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double dz = z2 - z1;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private sealed class RateBucket
    {
        private long _start;
        private int _used;

        public bool TryAcquire(TimeProvider clock)
        {
            long now = clock.GetTimestamp();
            if (_used == 0 || clock.GetElapsedTime(_start, now) >= TimeSpan.FromSeconds(1))
            {
                _start = now;
                _used = 0;
            }
            if (_used >= CommandsPerSecond) return false;
            _used++;
            return true;
        }
    }

    private sealed record Evaluation(
        BuildingStatus Status,
        string Reason,
        long CurrentRevision,
        LandClaim? Claim,
        BuildingBlueprint? Blueprint,
        PlacedStructure? Target,
        float SlopeDegrees,
        IReadOnlyList<ResourceAmount> Cost,
        IReadOnlyList<ResourceAmount> Refund)
    {
        public static Evaluation Fail(BuildingStatus status, string reason, long currentRev = 0, float slope = 0f, IReadOnlyList<ResourceAmount>? cost = null) =>
            new(status, reason, currentRev, null, null, null, slope, cost ?? [], []);

        public static Evaluation Ok(long currentRev, LandClaim? claim, BuildingBlueprint? bp, PlacedStructure? target, float slope, IReadOnlyList<ResourceAmount> cost, IReadOnlyList<ResourceAmount> refund) =>
            new(BuildingStatus.PreviewApproved, "OK", currentRev, claim, bp, target, slope, cost, refund);
    }
}
