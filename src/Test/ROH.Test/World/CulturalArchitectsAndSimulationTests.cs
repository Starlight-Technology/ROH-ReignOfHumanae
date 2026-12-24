using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.Service.World.Simulation;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class CulturalArchitectsAndSimulationTests
{
    private static readonly WorldManifest Manifest = new("roh-alpha", 1, 1, 42, 256, 1);

    private sealed class InMemorySettlementStore : ISettlementStore
    {
        private readonly Dictionary<string, SettlementState> _items = new(StringComparer.Ordinal);
        public Task SaveAsync(SettlementState state, CancellationToken token) { _items[state.SettlementId] = state; return Task.CompletedTask; }
        public Task<SettlementState?> GetAsync(string id, CancellationToken token) => Task.FromResult(_items.GetValueOrDefault(id));
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 3, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    [Fact]
    public async Task AllFourCulturalArchitects_ShareEngineAndRespectTerritories()
    {
        var clock = new ManualClock();
        var store = new InMemoryBuildingStore();
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1), clock: clock);
        var executor = new ArchitectExecutor(pipeline, store);
        var planner = new DeterministicArchitectPlanner();

        (ArchitectProfile Profile, double CenterX, double CenterZ)[] setups =
        [
            (ArchitectProfile.DemonDefault(), 40, 40),
            (ArchitectProfile.ElvenDefault(), 120, 40),
            (ArchitectProfile.DwarvenDefault(), 40, 120),
            (ArchitectProfile.HumanDefault(), 120, 120)
        ];

        var landmarks = new HashSet<string>(StringComparer.Ordinal);
        var ids = new List<Guid>();

        foreach (var (profile, cx, cz) in setups)
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            await store.SaveClaimAsync(new LandClaim(
                $"claim-{profile.Culture}", Manifest.WorldId, Manifest.BaseVersion,
                id, BuildingActorRole.NpcArchitect, cx - 35, cz - 35, cx + 35, cz + 35,
                IsProtected: true, MaxStructures: 20, AllowedBuilders: []), CancellationToken.None);
            await store.SetBalanceAsync(id, Manifest.WorldId, "wood", 500, CancellationToken.None);
            await store.SetBalanceAsync(id, Manifest.WorldId, "stone", 500, CancellationToken.None);

            clock.Now = clock.Now.AddSeconds(2);
            var obj = new ArchitectObjective($"plan-{profile.Culture}", 101, Manifest.WorldId, 0, 0, cx, cz, 2, true, true);
            var plan = await planner.PlanAsync(id, profile, obj, CancellationToken.None);
            landmarks.Add(plan.Steps[0].PrefabId);

            var result = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, false, CancellationToken.None);
            Assert.Equal(7, result.AppliedCount);
            Assert.Equal(0, result.RejectedCount);
        }

        // All four cultures use distinct landmark prefabs.
        Assert.Equal(4, landmarks.Count);

        // Elven architect cannot build inside Dwarven protected territory.
        clock.Now = clock.Now.AddSeconds(2);
        var conflictPlan = await planner.PlanAsync(ids[1], ArchitectProfile.ElvenDefault(),
            new ArchitectObjective("conflict-elf-dwarf", 1, Manifest.WorldId, 0, 0, 40, 120, 0, false, true), CancellationToken.None);
        var conflict = await executor.ApplyAsync(ArchitectProfile.ElvenDefault(), conflictPlan, ArchitectMode.LiveWorld, false, CancellationToken.None);
        Assert.Equal(0, conflict.AppliedCount);
        Assert.Equal(BuildingStatus.ProtectedZone, conflict.Steps[0].Status);
    }

    [Fact]
    public async Task OfflineSimulationTick_GathersResourcesRepairsWithinQuotaAndIsIdempotent()
    {
        var clock = new ManualClock();
        var buildingStore = new InMemoryBuildingStore();
        var settlementStore = new InMemorySettlementStore();
        var pipeline = new BuildingPipeline(buildingStore, Manifest, BuildingCatalog.CreateDevelopmentDefault(1), clock: clock);
        var simulator = new LivingWorldSimulator(settlementStore, buildingStore, pipeline);

        var ownerId = Guid.NewGuid();
        await buildingStore.SaveClaimAsync(new LandClaim(
            "claim-offline", Manifest.WorldId, Manifest.BaseVersion,
            ownerId, BuildingActorRole.NpcArchitect, 0, 0, 100, 100, true, 20, []), CancellationToken.None);
        await buildingStore.SetBalanceAsync(ownerId, Manifest.WorldId, "wood", 20, CancellationToken.None);
        await buildingStore.SetBalanceAsync(ownerId, Manifest.WorldId, "stone", 20, CancellationToken.None);

        var actor = new BuildingActor(ownerId, Manifest.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        var r1 = await pipeline.ExecuteAsync(actor, new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "wall_modular", null, 0, 0, 20, 0, 20, 0), CancellationToken.None);
        var r2 = await pipeline.ExecuteAsync(actor, new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 1, "wall_modular", null, 0, 0, 30, 0, 20, 0), CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, r1.Status);
        Assert.Equal(BuildingStatus.Applied, r2.Status);
        buildingStore.ForceStructureHealth(r1.StructureId!, 20);
        buildingStore.ForceStructureHealth(r2.StructureId!, 40);

        await settlementStore.SaveAsync(new SettlementState(
            "settle-1", Manifest.WorldId, Manifest.BaseVersion, "claim-offline", ownerId,
            ArchitectCulture.Demon, 0, 0, WorkerCount: 3, WoodPerWorkerPerTick: 2, StonePerWorkerPerTick: 2,
            MaxRepairsPerTick: 1, LastProcessedTick: 0, 0, 0, 0), CancellationToken.None);

        // Tick 1 gathers 6 wood / 6 stone and repairs only 1 of 2 damaged walls (quota=1).
        var tick1 = await simulator.AdvanceTickAsync("settle-1", 1, CancellationToken.None);
        Assert.False(tick1.SkippedAsDuplicate);
        Assert.Equal(6, tick1.WoodGathered);
        Assert.Equal(6, tick1.StoneGathered);
        Assert.Equal(1, tick1.RepairsApplied);
        Assert.Equal(1, tick1.RepairsDeferred);

        // Duplicate tick 1 is ignored cleanly.
        var dup = await simulator.AdvanceTickAsync("settle-1", 1, CancellationToken.None);
        Assert.True(dup.SkippedAsDuplicate);
        Assert.Equal(0, dup.RepairsApplied);

        // Tick 2 repairs the second damaged wall.
        var tick2 = await simulator.AdvanceTickAsync("settle-1", 2, CancellationToken.None);
        Assert.Equal(1, tick2.RepairsApplied);
        Assert.Equal(0, tick2.RepairsDeferred);
    }

    [Fact]
    public async Task MongoSettlementStore_PersistsOfflineTicksAcrossRestart()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT"), out int port))
            return;

        var client = new MongoClient($"mongodb://127.0.0.1:{port}");
        var db = client.GetDatabase("roh_simulation_restart_test");
        var settlementStore = new MongoSettlementStore(db);
        var buildingStore = new MongoBuildingStore(db);
        var pipeline = new BuildingPipeline(buildingStore, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var simulator = new LivingWorldSimulator(settlementStore, buildingStore, pipeline);
        Guid ownerId = Guid.Parse("33333333-4444-5555-6666-777777777777");

        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            await db.Client.DropDatabaseAsync("roh_simulation_restart_test", CancellationToken.None);
            await settlementStore.SaveAsync(new SettlementState(
                "settle-restart", Manifest.WorldId, Manifest.BaseVersion, "claim-r", ownerId,
                ArchitectCulture.Dwarven, 0, 0, 2, 5, 4, 1, 0, 0, 0, 0), CancellationToken.None);
            var tick = await simulator.AdvanceTickAsync("settle-restart", 1, CancellationToken.None);
            Assert.Equal(10, tick.WoodGathered);
        }
        else
        {
            var state = await settlementStore.GetAsync("settle-restart", CancellationToken.None);
            Assert.NotNull(state);
            Assert.Equal(1, state!.LastProcessedTick);
            Assert.Equal(10, state.TotalWoodGathered);
            Assert.Equal(8, state.TotalStoneGathered);

            var dup = await simulator.AdvanceTickAsync("settle-restart", 1, CancellationToken.None);
            Assert.True(dup.SkippedAsDuplicate);
        }
    }
}
