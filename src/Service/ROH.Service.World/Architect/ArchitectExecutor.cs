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
    private readonly Dictionary<string, List<string>> _appliedStructuresByPlan = new(StringComparer.Ordinal);

    public bool IsEnabled { get; set; } = true;

    public ArchitectExecutor(BuildingPipeline pipeline, IBuildingStore store)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _store = store ?? throw new ArgumentNullException(nameof(store));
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
            var prior = await _store.FindReceiptAsync(_pipeline.World.WorldId, _pipeline.World.BaseVersion, step.MutationId.ToString("D"), token).ConfigureAwait(false);
            if (prior is not null)
            {
                if (prior.ActorId == plan.ArchitectId && prior.CommandType == step.CommandType)
                {
                    replayed++;
                    if (!string.IsNullOrEmpty(prior.StructureId)) created.Add(prior.StructureId);
                    outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.Replayed, prior.StructureId, "Replayed durable receipt."));
                }
                else
                {
                    rejected++;
                    outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, BuildingStatus.MutationIdReused, null, "MutationId belongs to a different command."));
                }
                continue;
            }

            long expectedRev = await _store.GetChunkRevisionAsync(_pipeline.World.WorldId, _pipeline.World.BaseVersion, step.ChunkX, step.ChunkZ, token).ConfigureAwait(false);
            var cmd = new BuildingCommand(step.MutationId, step.CommandType, expectedRev, step.PrefabId, null,
                step.ChunkX, step.ChunkZ, step.LocalX, step.Y, step.LocalZ, step.RotationDegrees);
            var receipt = await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false);

            if (receipt.Status == BuildingStatus.Applied)
            {
                applied++;
                if (receipt.StructureId is not null) created.Add(receipt.StructureId);
            }
            else if (receipt.Status == BuildingStatus.Replayed)
            {
                replayed++;
                if (receipt.StructureId is not null) created.Add(receipt.StructureId);
            }
            else
            {
                rejected++;
            }

            outcomes.Add(new ArchitectStepOutcome(step.StepIndex, step.PrefabId, receipt.Status, receipt.StructureId, receipt.Reason));
        }

        if (created.Count > 0)
        {
            if (!_appliedStructuresByPlan.TryGetValue(plan.PlanId, out var list))
                _appliedStructuresByPlan[plan.PlanId] = list = [];
            foreach (string id in created)
                if (!list.Contains(id, StringComparer.Ordinal)) list.Add(id);
        }

        return new ArchitectApplyReport(plan.PlanId, false, false, applied, replayed, rejected, outcomes, created);
    }

    public async Task<int> RollbackPlanAsync(string planId, Guid architectId, CancellationToken token)
    {
        if (!_appliedStructuresByPlan.TryGetValue(planId, out var ids) || ids.Count == 0)
            return 0;

        var actor = new BuildingActor(architectId, _pipeline.World.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        int removed = 0;
        for (int i = ids.Count - 1; i >= 0; i--)
        {
            var structure = await _store.GetStructureAsync(ids[i], token).ConfigureAwait(false);
            if (structure is null || structure.IsRemoved) continue;
            long rev = await _store.GetChunkRevisionAsync(structure.WorldId, structure.BaseVersion, structure.ChunkX, structure.ChunkZ, token).ConfigureAwait(false);
            var cmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Remove, rev, null, structure.StructureId,
                structure.ChunkX, structure.ChunkZ, structure.LocalX, structure.Y, structure.LocalZ, structure.RotationDegrees);
            var receipt = await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false);
            if (receipt.Status == BuildingStatus.Applied) removed++;
        }
        ids.Clear();
        return removed;
    }
}
