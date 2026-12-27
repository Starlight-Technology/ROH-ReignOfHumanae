using ROH.Service.World.Building;
using ROH.StandardModels.World;

namespace ROH.Service.World.Architect;

/// <summary>
/// Validates and applies architect plans through the shared BuildingPipeline.
/// Enforces kill switch, op caps, human approval threshold, player-property
/// protection, idempotent replay and targeted plan rollback.
/// </summary>
public sealed class ArchitectExecutor
{
    private readonly BuildingPipeline _pipeline;
    private readonly IBuildingStore _store;
    private readonly Lock _planGate = new();
    private readonly Dictionary<(Guid ArchitectId, string PlanId), List<string>> _appliedStructuresByPlan = new();

    public bool IsEnabled { get; set; } = true;

    public ArchitectExecutor(BuildingPipeline pipeline, IBuildingStore store)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _store = store ?? throw new ArgumentNullException(nameof(store));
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
            var prior = await _store.FindReceiptAsync(_pipeline.World.WorldId, _pipeline.World.BaseVersion, step.MutationId.ToString("D"), token).ConfigureAwait(false);
            // Each accepted step increments its chunk revision once. Later steps may have
            // advanced it again, so reconstruct the original command from its receipt.
            long expectedRev = prior is null
                ? await _store.GetChunkRevisionAsync(_pipeline.World.WorldId, _pipeline.World.BaseVersion, step.ChunkX, step.ChunkZ, token).ConfigureAwait(false)
                : prior.Revision - 1;
            var cmd = new BuildingCommand(step.MutationId, step.CommandType, expectedRev, step.PrefabId, null,
                step.ChunkX, step.ChunkZ, step.LocalX, step.Y, step.LocalZ, step.RotationDegrees);
            var receipt = prior is null
                ? await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false)
                : BuildingPipeline.ReplayReceipt(prior, actor, cmd);

            outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, receipt.Status, receipt.StructureId, receipt.Reason));
            if (receipt.Status == BuildingStatus.Applied) applied++;
            else if (receipt.Status == BuildingStatus.Replayed) replayed++;
            else
            {
                rejected++;
                continue;
            }

            // Keep successful steps available for rollback if a later step is cancelled.
            if (receipt.StructureId is not { } id) continue;
            created.Add(id);
            var key = (plan.ArchitectId, plan.PlanId);
            lock (_planGate)
            {
                if (!_appliedStructuresByPlan.TryGetValue(key, out var list))
                    _appliedStructuresByPlan[key] = list = [];
                if (!list.Contains(id, StringComparer.Ordinal)) list.Add(id);
            }
        }

        return new ArchitectApplyReport(plan.PlanId, false, false, applied, replayed, rejected, outcomes, created);
    }

    public async Task<int> RollbackPlanAsync(string planId, Guid architectId, CancellationToken token)
    {
        var key = (architectId, planId);
        string[] ids;
        lock (_planGate)
        {
            if (!_appliedStructuresByPlan.TryGetValue(key, out var registered)) return 0;
            ids = registered.ToArray();
        }

        var actor = new BuildingActor(architectId, _pipeline.World.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        int removed = 0;
        for (int i = ids.Length - 1; i >= 0; i--)
        {
            var structure = await _store.GetStructureAsync(ids[i], token).ConfigureAwait(false);
            if (structure is null || structure.IsRemoved)
            {
                Forget(ids[i]);
                continue;
            }
            if (structure.OwnerId != architectId) continue;
            long rev = await _store.GetChunkRevisionAsync(structure.WorldId, structure.BaseVersion, structure.ChunkX, structure.ChunkZ, token).ConfigureAwait(false);
            var cmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Remove, rev, null, structure.StructureId,
                structure.ChunkX, structure.ChunkZ, structure.LocalX, structure.Y, structure.LocalZ, structure.RotationDegrees);
            var receipt = await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false);
            if (receipt.Status == BuildingStatus.Applied)
            {
                Forget(ids[i]);
                removed++;
            }
        }
        return removed;

        void Forget(string id)
        {
            lock (_planGate)
            {
                if (!_appliedStructuresByPlan.TryGetValue(key, out var registered)) return;
                registered.Remove(id);
                if (registered.Count == 0) _appliedStructuresByPlan.Remove(key);
            }
        }
    }
}
