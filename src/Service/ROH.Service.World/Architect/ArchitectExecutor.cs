using ROH.Service.World.Building;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Service.World.Architect;

/// <summary>
/// Validates and applies architect plans through the shared BuildingPipeline
/// and attached TerrainSandbox. Enforces kill switch, op caps, human approval
/// threshold, player-property protection, idempotent replay and targeted plan
/// rollback for both structures and plan-owned terrain revisions.
/// </summary>
public sealed class ArchitectExecutor
{
    private readonly BuildingPipeline _pipeline;
    private readonly IBuildingStore _store;
    private readonly TerrainSandbox? _terrain;
    private readonly Lock _planGate = new();
    private readonly Dictionary<(Guid ArchitectId, string PlanId), List<string>> _legacyStructuresByPlan = new();

    public bool IsEnabled { get; set; } = true;

    public ArchitectExecutor(BuildingPipeline pipeline, IBuildingStore store, TerrainSandbox? terrain = null)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _terrain = terrain;
    }

    private static ArchitectStepOutcome? CheckStepIdentity(ArchitectPlan plan, ArchitectPlanStep step)
    {
        // Both planners derive this ID on the server. A copied step must not
        // register another plan's structure as a rollback target.
        if (step.MutationId == DeterministicArchitectPlanner.DeterministicId(plan.PlanId, plan.Seed, step.StepIndex))
            return null;
        return new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.MutationIdReused, null,
            "MutationId does not belong to this plan, seed and step.");
    }

    public async Task<ArchitectPreviewReport> PreviewAsync(
        ArchitectProfile profile,
        ArchitectPlan plan,
        ArchitectMode mode,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsEnabled)
            return new ArchitectPreviewReport(plan.PlanId, false, true, false, 0, plan.Steps.Count, [], []);

        if (plan.Steps.Count > profile.MaxOperationsPerPlan)
        {
            return new ArchitectPreviewReport(plan.PlanId, false, false, true, 0, plan.Steps.Count,
                [new ArchitectStepOutcome(-1, "", BuildingStatus.LimitReached, null,
                    $"Plan has {plan.Steps.Count} steps, exceeding cap {profile.MaxOperationsPerPlan}.")], []);
        }

        var actor = new BuildingActor(plan.ArchitectId, _pipeline.World.WorldId,
            mode == ArchitectMode.Development ? BuildingActorRole.Admin : BuildingActorRole.NpcArchitect,
            0, 0, 0);

        var outcomes = new List<ArchitectStepOutcome>(plan.Steps.Count);
        var costTotals = new Dictionary<string, long>(StringComparer.Ordinal);
        int accepted = 0, rejected = 0;

        foreach (var step in plan.Steps)
        {
            if (CheckStepIdentity(plan, step) is { } invalid)
            {
                outcomes.Add(invalid);
                rejected++;
                continue;
            }
            if (step.IsTerrain)
            {
                if (_terrain is null)
                {
                    rejected++;
                    outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.Invalid, null,
                        "Terrain sandbox is not attached to this executor."));
                    continue;
                }
                var (terrainCommand, terrainReason) = await BuildTerrainCommandAsync(plan, step, _terrain, token)
                    .ConfigureAwait(false);
                if (terrainCommand is null)
                {
                    rejected++;
                    outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.Invalid, null,
                        terrainReason));
                    continue;
                }
                TerrainPatchReceipt terrainPreview = await _terrain.PreviewPlannedAsync(
                    new ChunkActor(plan.ArchitectId, _pipeline.World.WorldId),
                    new ChunkAddress(_pipeline.World, step.ChunkX, step.ChunkZ),
                    terrainCommand, plan.PlanId, step.StepIndex, token).ConfigureAwait(false);
                bool terrainApproved = terrainPreview.Status is TerrainPatchStatus.PreviewApproved or TerrainPatchStatus.Replayed;
                if (terrainApproved) accepted++;
                else rejected++;
                outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId,
                    terrainApproved ? BuildingStatus.PreviewApproved : MapTerrainStatus(terrainPreview.Status),
                    null, TerrainReason(terrainPreview.Status)));
                continue;
            }

            var cmd = new BuildingCommand(step.MutationId, step.CommandType, 0, step.PrefabId, null,
                step.ChunkX, step.ChunkZ, step.LocalX, step.Y, step.LocalZ, step.RotationDegrees);
            var preview = await _pipeline.PreviewAsync(actor, cmd, token).ConfigureAwait(false);
            if (preview.Approved)
            {
                accepted++;
                foreach (var c in preview.RequiredResources)
                    costTotals[c.ResourceId] = costTotals.GetValueOrDefault(c.ResourceId) + c.Amount;
            }
            else
            {
                rejected++;
            }
            outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, preview.Status, null, preview.Reason));
        }

        bool needsApproval = mode == ArchitectMode.LiveWorld && plan.Steps.Count > profile.ApprovalThreshold;
        var totalCost = costTotals.Select(kv => new ResourceAmount(kv.Key, kv.Value)).ToArray();
        return new ArchitectPreviewReport(plan.PlanId, rejected == 0 && accepted > 0, false, needsApproval, accepted, rejected, outcomes, totalCost);
    }

    public async Task<ArchitectApplyReport> ApplyAsync(
        ArchitectProfile profile,
        ArchitectPlan plan,
        ArchitectMode mode,
        bool humanApprovalGranted,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsEnabled)
            return new ArchitectApplyReport(plan.PlanId, true, false, 0, 0, plan.Steps.Count, [], []);

        if (plan.Steps.Count > profile.MaxOperationsPerPlan)
            return new ArchitectApplyReport(plan.PlanId, false, true, 0, 0, plan.Steps.Count,
                [new ArchitectStepOutcome(-1, "", BuildingStatus.LimitReached, null, "Plan exceeds MaxOperationsPerPlan.")], []);

        if (mode == ArchitectMode.LiveWorld && plan.Steps.Count > profile.ApprovalThreshold && !humanApprovalGranted)
            return new ArchitectApplyReport(plan.PlanId, false, true, 0, 0, plan.Steps.Count,
                [new ArchitectStepOutcome(-1, "", BuildingStatus.Denied, null, "Human approval required for high-impact live plan.")], []);

        // In LiveWorld, always run as NpcArchitect so player property is strictly protected.
        var role = mode == ArchitectMode.Development ? BuildingActorRole.Admin : BuildingActorRole.NpcArchitect;
        var actor = new BuildingActor(plan.ArchitectId, _pipeline.World.WorldId, role, 0, 0, 0);

        var outcomes = new List<ArchitectStepOutcome>(plan.Steps.Count);
        var created = new List<string>();
        int applied = 0, replayed = 0, rejected = 0;

        foreach (var step in plan.Steps)
        {
            if (CheckStepIdentity(plan, step) is { } invalid)
            {
                outcomes.Add(invalid);
                rejected++;
                continue;
            }
            if (step.IsTerrain)
            {
                if (_terrain is null)
                {
                    rejected++;
                    outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.Invalid, null,
                        "Terrain sandbox is not attached to this executor."));
                    continue;
                }
                var (terrainCommand, terrainReason) = await BuildTerrainCommandAsync(plan, step, _terrain, token)
                    .ConfigureAwait(false);
                if (terrainCommand is null)
                {
                    rejected++;
                    outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.Invalid, null,
                        terrainReason));
                    continue;
                }
                TerrainPatchReceipt terrainReceipt = await _terrain.ApplyPlannedAsync(
                    new ChunkActor(plan.ArchitectId, _pipeline.World.WorldId),
                    new ChunkAddress(_pipeline.World, step.ChunkX, step.ChunkZ),
                    terrainCommand, plan.PlanId, step.StepIndex, token).ConfigureAwait(false);
                outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId,
                    MapTerrainStatus(terrainReceipt.Status), null, TerrainReason(terrainReceipt.Status)));
                if (terrainReceipt.Status == TerrainPatchStatus.Applied) applied++;
                else if (terrainReceipt.Status == TerrainPatchStatus.Replayed) replayed++;
                else rejected++;
                continue;
            }
            var prior = await _store.FindReceiptAsync(_pipeline.World.WorldId, _pipeline.World.BaseVersion, step.MutationId.ToString("D"), token).ConfigureAwait(false);
            // Each accepted step increments its chunk revision once. Later steps may have
            // advanced it again, so reconstruct the original command from its receipt.
            long expectedRev = prior is null
                ? await _store.GetChunkRevisionAsync(_pipeline.World.WorldId, _pipeline.World.BaseVersion, step.ChunkX, step.ChunkZ, token).ConfigureAwait(false)
                : prior.Revision - 1;
            var cmd = new BuildingCommand(step.MutationId, step.CommandType, expectedRev, step.PrefabId, null,
                step.ChunkX, step.ChunkZ, step.LocalX, step.Y, step.LocalZ, step.RotationDegrees);
            var receipt = prior is null
                ? await _pipeline.ExecuteAsync(actor, cmd, new ArchitectPlacement(plan.PlanId, step.StepIndex), token).ConfigureAwait(false)
                : BuildingPipeline.ReplayReceipt(prior, actor, cmd);

            outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, receipt.Status, receipt.StructureId, receipt.Reason));
            if (receipt.Status == BuildingStatus.Applied) applied++;
            else if (receipt.Status == BuildingStatus.Replayed) replayed++;
            else
            {
                rejected++;
                continue;
            }

            if (receipt.StructureId is not { } id) continue;
            created.Add(id);
            // Older structures have no plan metadata. Only an exact receipt replay
            // can associate them with a plan, without rewriting the stored structure.
            if (receipt.Status != BuildingStatus.Replayed) continue;
            var structure = await _store.GetStructureAsync(id, token).ConfigureAwait(false);
            if (structure is not { IsRemoved: false, ArchitectPlacement: null }) continue;
            var key = (plan.ArchitectId, plan.PlanId);
            lock (_planGate)
            {
                if (!_legacyStructuresByPlan.TryGetValue(key, out var list))
                    _legacyStructuresByPlan[key] = list = [];
                if (!list.Contains(id, StringComparer.Ordinal)) list.Add(id);
            }
        }

        return new ArchitectApplyReport(plan.PlanId, false, false, applied, replayed, rejected, outcomes, created);
    }

    public async Task<int> RollbackPlanAsync(string planId, Guid architectId, CancellationToken token) =>
        (await RollbackPlanDetailedAsync(planId, architectId, token).ConfigureAwait(false)).RemovedStructures;

    public async Task<ArchitectRollbackReport> RollbackPlanDetailedAsync(string planId, Guid architectId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (architectId == Guid.Empty || string.IsNullOrWhiteSpace(planId)) return new(0, 0, 0);
        var world = _pipeline.World;
        var ids = await _store.ListPlanStructureIdsAsync(world.WorldId, world.BaseVersion, architectId, planId,
            BuildingPipeline.CommandsPerSecond, token).ConfigureAwait(false);
        var key = (architectId, planId);
        lock (_planGate)
        {
            if (_legacyStructuresByPlan.TryGetValue(key, out var registered))
                ids = ids.Concat(registered.AsEnumerable().Reverse()).Take(BuildingPipeline.CommandsPerSecond).ToArray();
        }

        var actor = new BuildingActor(architectId, _pipeline.World.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        int removed = 0;
        foreach (string id in ids)
        {
            var structure = await _store.GetStructureAsync(id, token).ConfigureAwait(false);
            if (structure is null || structure.IsRemoved)
            {
                Forget(id);
                continue;
            }
            if (structure.WorldId != world.WorldId || structure.BaseVersion != world.BaseVersion ||
                structure.OwnerId != architectId || structure.OwnerRole == BuildingActorRole.Player ||
                (structure.ArchitectPlacement is { } placement && placement.PlanId != planId)) continue;
            long rev = await _store.GetChunkRevisionAsync(structure.WorldId, structure.BaseVersion, structure.ChunkX, structure.ChunkZ, token).ConfigureAwait(false);
            var cmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Remove, rev, null, structure.StructureId,
                structure.ChunkX, structure.ChunkZ, structure.LocalX, structure.Y, structure.LocalZ, structure.RotationDegrees);
            var receipt = await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false);
            if (receipt.Status == BuildingStatus.Applied)
            {
                Forget(id);
                removed++;
            }
        }

        int terrainRolledBack = 0, terrainBlocked = 0;
        if (_terrain is not null)
        {
            var mutations = await _terrain.ListPlanMutationsAsync(architectId, planId, token).ConfigureAwait(false);
            if (mutations.Count > 0)
            {
                bool contiguous = true;
                for (int i = 1; i < mutations.Count; i++)
                {
                    if (mutations[i].X != mutations[0].X || mutations[i].Z != mutations[0].Z ||
                        mutations[i].ExpectedRevision != mutations[i - 1].Revision)
                    {
                        contiguous = false;
                        break;
                    }
                }
                if (!contiguous)
                {
                    terrainBlocked = mutations.Count;
                }
                else
                {
                    // One append-only rollback restores the state before the plan's
                    // first terrain patch, but only while the plan owns the head of
                    // the terrain history for this chunk. External edits block it.
                    Guid rollbackId = DeterministicArchitectPlanner.DeterministicId(
                        $"{planId}:terrain-rollback", 0, 0);
                    var terrainActor = new ChunkActor(architectId, world.WorldId);
                    var address = new ChunkAddress(world, mutations[0].X, mutations[0].Z);
                    TerrainPatchReceipt receipt = await _terrain.RollbackAsync(terrainActor, address,
                        new TerrainRollbackCommand(rollbackId, mutations[^1].Revision,
                            mutations[0].ExpectedRevision), token).ConfigureAwait(false);
                    if (receipt.Status == TerrainPatchStatus.Applied) terrainRolledBack = mutations.Count;
                    else if (receipt.Status != TerrainPatchStatus.Replayed) terrainBlocked = mutations.Count;
                }
            }
        }

        return new ArchitectRollbackReport(removed, terrainRolledBack, terrainBlocked);

        void Forget(string id)
        {
            lock (_planGate)
            {
                if (!_legacyStructuresByPlan.TryGetValue(key, out var registered)) return;
                registered.Remove(id);
                if (registered.Count == 0) _legacyStructuresByPlan.Remove(key);
            }
        }
    }

    private async Task<(TerrainPatchCommand? Command, string Reason)> BuildTerrainCommandAsync(
        ArchitectPlan plan, ArchitectPlanStep step, TerrainSandbox terrain, CancellationToken token)
    {
        if (step.Terrain is null)
            return (null, "Terrain edit is missing.");
        TerrainRevision? prior = await terrain.FindMutationAsync(step.MutationId, token).ConfigureAwait(false);
        long expectedRevision = prior?.ExpectedRevision
            ?? await terrain.GetLatestRevisionAsync(token).ConfigureAwait(false);
        if (!ArchitectTerrainPatchBuilder.TryBuild(terrain.BaseSpec, _pipeline.World.ChunkSizeMeters,
                step.Terrain, step.MutationId, expectedRevision, out TerrainPatchCommand? command, out string reason))
            return (null, reason);
        return (command, string.Empty);
    }

    private static BuildingStatus MapTerrainStatus(TerrainPatchStatus status) => status switch
    {
        TerrainPatchStatus.Applied => BuildingStatus.Applied,
        TerrainPatchStatus.Replayed => BuildingStatus.Replayed,
        TerrainPatchStatus.PreviewApproved => BuildingStatus.PreviewApproved,
        TerrainPatchStatus.Denied => BuildingStatus.Denied,
        TerrainPatchStatus.Invalid => BuildingStatus.Invalid,
        TerrainPatchStatus.Throttled => BuildingStatus.Throttled,
        TerrainPatchStatus.Incompatible => BuildingStatus.Incompatible,
        TerrainPatchStatus.Conflict => BuildingStatus.Conflict,
        TerrainPatchStatus.MutationIdReused => BuildingStatus.MutationIdReused,
        TerrainPatchStatus.TargetNotFound => BuildingStatus.NotFound,
        _ => BuildingStatus.Invalid
    };

    private static string TerrainReason(TerrainPatchStatus status) => status switch
    {
        TerrainPatchStatus.PreviewApproved => "Terrain preview approved.",
        TerrainPatchStatus.Replayed => "Replayed previous terrain receipt.",
        TerrainPatchStatus.Applied => "Terrain patch applied.",
        TerrainPatchStatus.Denied => "Terrain plot owner denied this actor.",
        TerrainPatchStatus.Incompatible => "Terrain address does not match the attached sandbox.",
        TerrainPatchStatus.Invalid => "Terrain patch is invalid for the configured spec.",
        TerrainPatchStatus.Conflict => "Terrain revision conflict.",
        TerrainPatchStatus.Throttled => "Terrain rate limit exceeded.",
        TerrainPatchStatus.MutationIdReused => "MutationId belongs to another terrain command or plan.",
        TerrainPatchStatus.TargetNotFound => "Terrain rollback target was not found.",
        _ => status.ToString()
    };
}
