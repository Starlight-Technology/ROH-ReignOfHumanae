using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class DemonArchitectTests
{
    private static readonly WorldManifest Manifest = new("roh-alpha", 1, 1, 42, 256, 1);

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 3, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private static async Task<(BuildingPipeline Pipeline, InMemoryBuildingStore Store, ArchitectExecutor Executor, ManualClock Clock, Guid DemonId, Guid PlayerId)> SetupAsync()
    {
        var clock = new ManualClock();
        var store = new InMemoryBuildingStore();
        var demonId = Guid.NewGuid();
        var playerId = Guid.NewGuid();

        await store.SaveClaimAsync(new LandClaim(
            "claim-demon", Manifest.WorldId, Manifest.BaseVersion,
            demonId, BuildingActorRole.NpcArchitect, 0, 0, 200, 200, IsProtected: false, MaxStructures: 40, AllowedBuilders: []), CancellationToken.None);

        // Player owns a protected plot right inside the area!
        await store.SaveClaimAsync(new LandClaim(
            "claim-player", Manifest.WorldId, Manifest.BaseVersion,
            playerId, BuildingActorRole.Player, 110, 110, 140, 140, IsProtected: true, MaxStructures: 10, AllowedBuilders: []), CancellationToken.None);

        await store.SetBalanceAsync(demonId, Manifest.WorldId, "wood", 1000, CancellationToken.None);
        await store.SetBalanceAsync(demonId, Manifest.WorldId, "stone", 1000, CancellationToken.None);

        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1), clock: clock);
        var executor = new ArchitectExecutor(pipeline, store);
        return (pipeline, store, executor, clock, demonId, playerId);
    }

    [Fact]
    public async Task DemonArchitect_PreviewApplyReplayRollbackAndRespectsPlayerPlot()
    {
        var (_, store, executor, clock, demonId, _) = await SetupAsync();
        var profile = ArchitectProfile.DemonDefault();
        var planner = new DeterministicArchitectPlanner();
        var objective = new ArchitectObjective("demon-outpost-1", 12345, Manifest.WorldId, 0, 0, 80, 80, 3, IncludePerimeterWalls: true, IncludeLandmark: true);

        var planA = await planner.PlanAsync(demonId, profile, objective, CancellationToken.None);
        var planB = await planner.PlanAsync(demonId, profile, objective, CancellationToken.None);
        Assert.Equal(planA.Steps.Select(s => s.MutationId), planB.Steps.Select(s => s.MutationId));

        // Preview approves all steps and mutates nothing.
        var preview = await executor.PreviewAsync(profile, planA, ArchitectMode.LiveWorld, CancellationToken.None);
        Assert.True(preview.Approved);
        Assert.Equal(8, preview.AcceptedCount);
        Assert.Empty(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, CancellationToken.None));

        // Apply once -> creates 8 structures.
        var applied = await executor.ApplyAsync(profile, planA, ArchitectMode.LiveWorld, humanApprovalGranted: false, CancellationToken.None);
        Assert.Equal(8, applied.AppliedCount);
        Assert.Equal(0, applied.RejectedCount);

        // Replay is strictly idempotent.
        var replayed = await executor.ApplyAsync(profile, planA, ArchitectMode.LiveWorld, humanApprovalGranted: false, CancellationToken.None);
        Assert.Equal(0, replayed.AppliedCount);
        Assert.Equal(8, replayed.ReplayedCount);

        // Rollback removes only the plan's structures.
        int rolledBack = await executor.RollbackPlanAsync(planA.PlanId, demonId, CancellationToken.None);
        Assert.Equal(8, rolledBack);
        Assert.Empty(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, CancellationToken.None));

        // Plan targeting a player-owned protected plot is rejected!
        clock.Now = clock.Now.AddSeconds(2);
        var trespass = new ArchitectObjective("demon-trespass", 99, Manifest.WorldId, 0, 0, 125, 125, 1, false, true);
        var trespassPlan = await planner.PlanAsync(demonId, profile, trespass, CancellationToken.None);
        var trespassResult = await executor.ApplyAsync(profile, trespassPlan, ArchitectMode.LiveWorld, false, CancellationToken.None);
        Assert.Contains(trespassResult.Steps, s => s.StepIndex == 0 && s.Status == BuildingStatus.ProtectedZone);
        // Landmark (inside player plot 110..140) was refused; building outside player plot (radius 16 -> 141) succeeded on Demon land.
        Assert.Equal(1, trespassResult.RejectedCount);
        Assert.Equal(1, trespassResult.AppliedCount);
    }

    [Fact]
    public async Task DemonArchitect_EnforcesKillSwitchAndApprovalThreshold()
    {
        var (_, _, executor, _, demonId, _) = await SetupAsync();
        var profile = ArchitectProfile.DemonDefault();
        var planner = new DeterministicArchitectPlanner();
        var largeObjective = new ArchitectObjective("demon-large", 77, Manifest.WorldId, 0, 0, 80, 80, 6, true, true);
        var plan = await planner.PlanAsync(demonId, profile, largeObjective, CancellationToken.None);

        // > 8 ops requires explicit approval in LiveWorld.
        var blocked = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, humanApprovalGranted: false, CancellationToken.None);
        Assert.True(blocked.BlockedForApproval);
        Assert.Equal(0, blocked.AppliedCount);

        // Kill switch blocks everything immediately.
        executor.IsEnabled = false;
        var killed = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, humanApprovalGranted: true, CancellationToken.None);
        Assert.True(killed.KillSwitchActive);
        Assert.Equal(0, killed.AppliedCount);
    }
}
