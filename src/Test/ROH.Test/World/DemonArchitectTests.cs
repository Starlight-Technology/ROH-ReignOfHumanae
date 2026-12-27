using MongoDB.Driver;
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
    public async Task LegacyRollbackRequiresExactReplayOfOriginalPlacementAndRole()
    {
        var (pipeline, store, _, _, demonId, playerId) = await SetupAsync();
        var token = CancellationToken.None;
        var profile = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("outpost", 10, Manifest.WorldId, 0, 0, 80, 80, 0, false, true);
        var plan = await new DeterministicArchitectPlanner().PlanAsync(demonId, profile, objective, token);
        var step = Assert.Single(plan.Steps);
        // Older placements have a durable receipt but no plan metadata.
        var actor = new BuildingActor(demonId, Manifest.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        var command = new BuildingCommand(step.MutationId, step.CommandType, 0, step.PrefabId, null,
            step.ChunkX, step.ChunkZ, step.LocalX, step.Y, step.LocalZ, step.RotationDegrees);
        var applied = await pipeline.ExecuteAsync(actor, command, token);
        string structureId = Assert.IsType<string>(applied.StructureId);
        Assert.Null((await store.GetStructureAsync(structureId, token))!.ArchitectPlacement);
        long balance = await store.GetBalanceAsync(demonId, Manifest.WorldId, "stone", token);

        var restarted = new ArchitectExecutor(pipeline, store);
        var copied = plan with { PlanId = "other-plan" };
        var preview = await restarted.PreviewAsync(profile, copied, ArchitectMode.LiveWorld, token);
        Assert.Equal(BuildingStatus.MutationIdReused, Assert.Single(preview.Steps).Status);
        var copiedResult = await restarted.ApplyAsync(profile, copied, ArchitectMode.LiveWorld, false, token);
        Assert.Equal(BuildingStatus.MutationIdReused, Assert.Single(copiedResult.Steps).Status);
        Assert.Equal(0, await restarted.RollbackPlanAsync(copied.PlanId, demonId, token));
        foreach (var changed in new[]
        {
            step with { PrefabId = profile.PrimaryBuildingPrefabId },
            step with { LocalX = step.LocalX + 1 },
            step with { RotationDegrees = 90 },
            step with { ChunkZ = -1 }
        })
        {
            var refused = await restarted.ApplyAsync(profile, plan with { Steps = [changed] }, ArchitectMode.LiveWorld, false, token);
            Assert.Equal(BuildingStatus.MutationIdReused, Assert.Single(refused.Steps).Status);
            Assert.Empty(refused.CreatedStructureIds);
        }
        var wrongMode = await restarted.ApplyAsync(profile, plan, ArchitectMode.Development, false, token);
        Assert.Equal(BuildingStatus.MutationIdReused, Assert.Single(wrongMode.Steps).Status);
        Assert.Equal(0, await restarted.RollbackPlanAsync(plan.PlanId, demonId, token));
        Assert.Equal(1, await store.GetChunkRevisionAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, token));
        Assert.Equal(balance, await store.GetBalanceAsync(demonId, Manifest.WorldId, "stone", token));

        var replay = await restarted.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, false, token);
        Assert.Equal(1, replay.ReplayedCount);
        Assert.Equal(structureId, Assert.Single(replay.CreatedStructureIds));
        Assert.Equal(0, await restarted.RollbackPlanAsync(plan.PlanId, playerId, token));
        Assert.Equal(1, await restarted.RollbackPlanAsync(plan.PlanId, demonId, token));
        Assert.Equal(0, await restarted.RollbackPlanAsync(plan.PlanId, demonId, token));
    }

    [Fact]
    public async Task FreshExecutorRollsBackOnlyTheRequestedPlanAndOwner()
    {
        var (pipeline, store, executor, _, demonId, playerId) = await SetupAsync();
        var token = CancellationToken.None;
        var profile = ArchitectProfile.DemonDefault();
        var planner = new DeterministicArchitectPlanner();
        var objective = new ArchitectObjective("first", 10, Manifest.WorldId, 0, 0, 40, 40, 1, false, false);
        var first = await planner.PlanAsync(demonId, profile, objective, token);
        var second = await planner.PlanAsync(demonId, profile, objective with { PlanId = "second", CenterLocalZ = 80 }, token);
        var firstId = Assert.Single((await executor.ApplyAsync(profile, first, ArchitectMode.LiveWorld, false, token)).CreatedStructureIds);
        var secondId = Assert.Single((await executor.ApplyAsync(profile, second, ArchitectMode.LiveWorld, false, token)).CreatedStructureIds);
        Assert.Equal(new ArchitectPlacement("first", 0), (await store.GetStructureAsync(firstId, token))!.ArchitectPlacement);
        Assert.Empty(await store.ListPlanStructureIdsAsync("other", Manifest.BaseVersion, demonId, "first", 16, token));
        Assert.Empty(await store.ListPlanStructureIdsAsync(Manifest.WorldId, Manifest.BaseVersion + 1, demonId, "first", 16, token));

        var restarted = new ArchitectExecutor(pipeline, store);
        Assert.Equal(0, await restarted.RollbackPlanAsync("first", playerId, token));
        Assert.Equal(1, await restarted.RollbackPlanAsync("first", demonId, token));
        Assert.Equal(0, await restarted.RollbackPlanAsync("first", demonId, token));
        var survivor = Assert.Single(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, token));
        Assert.Equal(secondId, survivor.StructureId);
    }

    [Fact]
    public async Task DevelopmentRollbackCannotMintResourcesAndLiveRollbackRefundsOnlyOnce()
    {
        var (pipeline, store, executor, _, demonId, _) = await SetupAsync();
        var token = CancellationToken.None;
        var profile = ArchitectProfile.DemonDefault();
        var planner = new DeterministicArchitectPlanner();
        var objective = new ArchitectObjective("dev-house", 12, Manifest.WorldId, 0, 0, 50, 50, 1, false, false);
        var dev = await planner.PlanAsync(demonId, profile, objective, token);
        var live = await planner.PlanAsync(demonId, profile, objective with { PlanId = "live-house" }, token);

        async Task CheckBalanceAsync(long wood, long stone)
        {
            Assert.Equal(wood, await store.GetBalanceAsync(demonId, Manifest.WorldId, "wood", token));
            Assert.Equal(stone, await store.GetBalanceAsync(demonId, Manifest.WorldId, "stone", token));
        }

        Assert.Equal(1, (await executor.ApplyAsync(profile, dev, ArchitectMode.Development, false, token)).AppliedCount);
        await CheckBalanceAsync(1000, 1000);
        var fresh = new ArchitectExecutor(pipeline, store);
        Assert.Equal(1, await fresh.RollbackPlanAsync(dev.PlanId, demonId, token));
        await CheckBalanceAsync(1000, 1000);

        Assert.Equal(1, (await fresh.ApplyAsync(profile, live, ArchitectMode.LiveWorld, false, token)).AppliedCount);
        await CheckBalanceAsync(980, 990);
        Assert.Equal(1, await executor.RollbackPlanAsync(live.PlanId, demonId, token));
        Assert.Equal(0, await fresh.RollbackPlanAsync(live.PlanId, demonId, token));
        await CheckBalanceAsync(990, 995);
    }

    [Fact]
    public async Task RollbackRetainsThrottledStepsForRetry()
    {
        var (pipeline, store, executor, clock, demonId, _) = await SetupAsync();
        var token = CancellationToken.None;
        var profile = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("retry-rollback", 7, Manifest.WorldId, 0, 0, 80, 80, 8, false, true);
        var plan = await new DeterministicArchitectPlanner().PlanAsync(demonId, profile, objective, token);
        var applied = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, true, token);
        Assert.Equal(9, applied.AppliedCount);

        // Nine placements leave seven removals in the current sixteen-command window.
        Assert.Equal(7, await executor.RollbackPlanAsync(plan.PlanId, demonId, token));
        clock.Now = clock.Now.AddSeconds(2);
        Assert.Equal(2, await new ArchitectExecutor(pipeline, store).RollbackPlanAsync(plan.PlanId, demonId, token));
        Assert.Empty(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, token));
    }

    [Mongo]
    public async Task PersistentPlanReplaysOriginalRevisionsAndSupportsDirectRollbackAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using var client = new MongoClient($"mongodb://127.0.0.1:{port}/?directConnection=true");
        var store = new MongoBuildingStore(client.GetDatabase("roh_architect_replay"),
            useTransactions: Environment.GetEnvironmentVariable("ROH_SMOKE_REPLICA_SET") is not null);
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var executor = new ArchitectExecutor(pipeline, store);
        var architectId = new Guid("e827338d-4fe8-43aa-91b8-5a4215a94489");
        var profile = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("persistent-outpost", 14, Manifest.WorldId, 0, 0, 80, 80, 2, false, false);
        var planner = new DeterministicArchitectPlanner();
        var plan = await planner.PlanAsync(architectId, profile, objective, token);
        bool restart = Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") == "1";
        if (!restart)
        {
            await store.SaveClaimAsync(new LandClaim("outpost", Manifest.WorldId, Manifest.BaseVersion,
                architectId, BuildingActorRole.NpcArchitect, 0, 0, 200, 200, false, 10, []), token);
            await store.SetBalanceAsync(architectId, Manifest.WorldId, "wood", 100, token);
            await store.SetBalanceAsync(architectId, Manifest.WorldId, "stone", 100, token);
            var initial = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, false, token);
            Assert.Equal(2, initial.AppliedCount);
            executor = new ArchitectExecutor(pipeline, store);
        }

        var moved = await planner.PlanAsync(architectId, profile, objective with { CenterLocalX = 85 }, token);
        var refused = await executor.ApplyAsync(profile, moved, ArchitectMode.LiveWorld, false, token);
        Assert.Equal(2, refused.RejectedCount);
        Assert.Empty(refused.CreatedStructureIds);
        Assert.Equal(0, await executor.RollbackPlanAsync(plan.PlanId, Guid.NewGuid(), token));
        var ids = await store.ListPlanStructureIdsAsync(Manifest.WorldId, Manifest.BaseVersion, architectId, plan.PlanId, 16, token);
        Assert.Equal(2, ids.Count);
        Assert.Equal(new ArchitectPlacement(plan.PlanId, 1), (await store.GetStructureAsync(ids[0], token))!.ArchitectPlacement);
        var replay = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, false, token);
        Assert.Equal(2, replay.ReplayedCount);
        Assert.Equal(2, await store.GetChunkRevisionAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, token));
        Assert.Equal(60, await store.GetBalanceAsync(architectId, Manifest.WorldId, "wood", token));
        if (restart)
        {
            var fresh = new ArchitectExecutor(pipeline, store);
            Assert.Equal(2, await fresh.RollbackPlanAsync(plan.PlanId, architectId, token));
            Assert.Equal(0, await fresh.RollbackPlanAsync(plan.PlanId, architectId, token));
            Assert.Empty(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, token));
        }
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
