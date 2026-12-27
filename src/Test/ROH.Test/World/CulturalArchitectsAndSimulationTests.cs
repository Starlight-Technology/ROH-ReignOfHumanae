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
        private readonly Lock _gate = new();
        private readonly Dictionary<string, SettlementState> _items = new(StringComparer.Ordinal);
        private string? _leaseOwner;
        private long _leaseTick;
        private DateTime _leaseExpiresUtc;

        public Task SaveAsync(SettlementState state, CancellationToken token)
        {
            lock (_gate)
            {
                _items[state.SettlementId] = state;
                _leaseOwner = null;
                _leaseTick = 0;
            }
            return Task.CompletedTask;
        }

        public Task<SettlementState?> GetAsync(string id, CancellationToken token)
        {
            lock (_gate) return Task.FromResult(_items.GetValueOrDefault(id));
        }

        public Task<bool> TryAcquireTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner,
            DateTime nowUtc, TimeSpan duration, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(leaseOwner)) throw new ArgumentException("A lease owner is required.", nameof(leaseOwner));
            if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
            lock (_gate)
            {
                if (!_items.TryGetValue(settlementId, out var state) || state.LastProcessedTick >= tickNumber)
                    return Task.FromResult(false);
                if (_leaseOwner is not null && _leaseExpiresUtc > nowUtc)
                    return Task.FromResult(false);
                _leaseOwner = leaseOwner;
                _leaseTick = tickNumber;
                _leaseExpiresUtc = nowUtc.Add(duration);
                return Task.FromResult(true);
            }
        }

        public Task ReleaseTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner, CancellationToken token)
        {
            lock (_gate)
            {
                if (_items.ContainsKey(settlementId) && _leaseTick == tickNumber && _leaseOwner == leaseOwner)
                {
                    _leaseOwner = null;
                    _leaseTick = 0;
                }
            }
            return Task.CompletedTask;
        }

        public Task<bool> TryAdvanceTickAsync(string settlementId, long expectedLastProcessedTick, long tickNumber,
            string leaseOwner, long woodGathered, long stoneGathered, int repairsApplied, CancellationToken token)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(settlementId, out var state) ||
                    state.LastProcessedTick != expectedLastProcessedTick ||
                    _leaseTick != tickNumber || _leaseOwner != leaseOwner)
                    return Task.FromResult(false);
                _items[settlementId] = state with
                {
                    LastProcessedTick = tickNumber,
                    TotalWoodGathered = state.TotalWoodGathered + woodGathered,
                    TotalStoneGathered = state.TotalStoneGathered + stoneGathered,
                    TotalRepairsApplied = state.TotalRepairsApplied + repairsApplied
                };
                _leaseOwner = null;
                _leaseTick = 0;
                return Task.FromResult(true);
            }
        }
    }

    private sealed class FlakySettlementStore : ISettlementStore
    {
        private readonly ISettlementStore _inner;
        public bool FailNextAdvance { get; set; }

        public FlakySettlementStore(ISettlementStore inner) => _inner = inner;

        public Task SaveAsync(SettlementState state, CancellationToken token) => _inner.SaveAsync(state, token);
        public Task<SettlementState?> GetAsync(string settlementId, CancellationToken token) => _inner.GetAsync(settlementId, token);

        public Task<bool> TryAcquireTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner,
            DateTime nowUtc, TimeSpan duration, CancellationToken token) =>
            _inner.TryAcquireTickLeaseAsync(settlementId, tickNumber, leaseOwner, nowUtc, duration, token);

        public Task ReleaseTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner, CancellationToken token) =>
            _inner.ReleaseTickLeaseAsync(settlementId, tickNumber, leaseOwner, token);

        public Task<bool> TryAdvanceTickAsync(string settlementId, long expectedLastProcessedTick, long tickNumber,
            string leaseOwner, long woodGathered, long stoneGathered, int repairsApplied, CancellationToken token)
        {
            if (FailNextAdvance)
            {
                FailNextAdvance = false;
                throw new IOException("Simulated transient settlement write failure.");
            }
            return _inner.TryAdvanceTickAsync(settlementId, expectedLastProcessedTick, tickNumber,
                leaseOwner, woodGathered, stoneGathered, repairsApplied, token);
        }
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
        var simulator = new LivingWorldSimulator(settlementStore, buildingStore, pipeline, clock);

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
    public async Task OfflineSimulationTick_RetriesAfterTransientAdvanceFailureWithoutDoubleCrediting()
    {
        var clock = new ManualClock();
        var buildingStore = new InMemoryBuildingStore();
        var settlementStore = new InMemorySettlementStore();
        var flaky = new FlakySettlementStore(settlementStore) { FailNextAdvance = true };
        var pipeline = new BuildingPipeline(buildingStore, Manifest, BuildingCatalog.CreateDevelopmentDefault(1), clock: clock);
        var simulator = new LivingWorldSimulator(flaky, buildingStore, pipeline, clock);

        var ownerId = Guid.NewGuid();
        await buildingStore.SaveClaimAsync(new LandClaim(
            "claim-recovery", Manifest.WorldId, Manifest.BaseVersion,
            ownerId, BuildingActorRole.NpcArchitect, 0, 0, 100, 100, true, 20, []), CancellationToken.None);
        await buildingStore.SetBalanceAsync(ownerId, Manifest.WorldId, "wood", 20, CancellationToken.None);
        await buildingStore.SetBalanceAsync(ownerId, Manifest.WorldId, "stone", 20, CancellationToken.None);

        var actor = new BuildingActor(ownerId, Manifest.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        var r1 = await pipeline.ExecuteAsync(actor, new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "wall_modular", null, 0, 0, 20, 0, 20, 0), CancellationToken.None);
        var r2 = await pipeline.ExecuteAsync(actor, new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 1, "wall_modular", null, 0, 0, 30, 0, 20, 0), CancellationToken.None);
        buildingStore.ForceStructureHealth(r1.StructureId!, 20);
        buildingStore.ForceStructureHealth(r2.StructureId!, 40);
        long woodBefore = await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None);
        long stoneBefore = await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "stone", CancellationToken.None);

        await settlementStore.SaveAsync(new SettlementState(
            "settle-recovery", Manifest.WorldId, Manifest.BaseVersion, "claim-recovery", ownerId,
            ArchitectCulture.Demon, 0, 0, WorkerCount: 3, WoodPerWorkerPerTick: 2, StonePerWorkerPerTick: 2,
            MaxRepairsPerTick: 1, LastProcessedTick: 0, 0, 0, 0), CancellationToken.None);

        await Assert.ThrowsAsync<IOException>(() => simulator.AdvanceTickAsync("settle-recovery", 1, CancellationToken.None));
        Assert.Equal(woodBefore + 6, await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None));
        // The first attempt already applied one repair (2 stone) before the simulated write failure.
        Assert.Equal(stoneBefore + 6 - 2, await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "stone", CancellationToken.None));

        var retry = await simulator.AdvanceTickAsync("settle-recovery", 1, CancellationToken.None);
        Assert.False(retry.SkippedAsDuplicate);
        Assert.False(retry.LeaseBusy);
        Assert.Equal(6, retry.WoodGathered);
        Assert.Equal(1, retry.RepairsApplied);
        Assert.Equal(1, retry.RepairsDeferred);
        Assert.Equal(woodBefore + 6, await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None));
        Assert.Equal(stoneBefore + 6 - 2, await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "stone", CancellationToken.None));

        var state = await settlementStore.GetAsync("settle-recovery", CancellationToken.None);
        Assert.NotNull(state);
        Assert.Equal(1, state!.LastProcessedTick);
        Assert.Equal(6, state.TotalWoodGathered);
        Assert.Equal(6, state.TotalStoneGathered);
        Assert.Equal(1, state.TotalRepairsApplied);
    }

    [Fact]
    public async Task OfflineSimulationTick_ReturnsLeaseBusyWhenAnotherWorkerHoldsLease()
    {
        var clock = new ManualClock();
        var buildingStore = new InMemoryBuildingStore();
        var settlementStore = new InMemorySettlementStore();
        var pipeline = new BuildingPipeline(buildingStore, Manifest, BuildingCatalog.CreateDevelopmentDefault(1), clock: clock);
        var simulator = new LivingWorldSimulator(settlementStore, buildingStore, pipeline, clock);
        var ownerId = Guid.NewGuid();
        await settlementStore.SaveAsync(new SettlementState(
            "settle-busy", Manifest.WorldId, Manifest.BaseVersion, "claim-busy", ownerId,
            ArchitectCulture.Human, 0, 0, WorkerCount: 1, WoodPerWorkerPerTick: 2, StonePerWorkerPerTick: 0,
            MaxRepairsPerTick: 0, LastProcessedTick: 0, 0, 0, 0), CancellationToken.None);

        Assert.True(await settlementStore.TryAcquireTickLeaseAsync("settle-busy", 1, "other-worker",
            clock.Now.UtcDateTime, TimeSpan.FromSeconds(30), CancellationToken.None));

        var busy = await simulator.AdvanceTickAsync("settle-busy", 1, CancellationToken.None);
        Assert.True(busy.LeaseBusy);
        Assert.False(busy.SkippedAsDuplicate);
        Assert.Equal(0, await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None));

        await settlementStore.ReleaseTickLeaseAsync("settle-busy", 1, "other-worker", CancellationToken.None);
        var applied = await simulator.AdvanceTickAsync("settle-busy", 1, CancellationToken.None);
        Assert.False(applied.LeaseBusy);
        Assert.Equal(2, await buildingStore.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None));
    }

    [Fact]
    public async Task SettlementLease_IsExclusiveAndStaleOwnerIsFencedAfterExpiry()
    {
        var store = new InMemorySettlementStore();
        var ownerId = Guid.NewGuid();
        await store.SaveAsync(new SettlementState(
            "settle-lease", Manifest.WorldId, Manifest.BaseVersion, "claim-lease", ownerId,
            ArchitectCulture.Elven, 0, 0, 1, 5, 0, 0, 0, 0, 0, 0), CancellationToken.None);
        DateTime t0 = new(2026, 12, 24, 3, 0, 0, DateTimeKind.Utc);

        Assert.True(await store.TryAcquireTickLeaseAsync("settle-lease", 1, "worker-a", t0, TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.False(await store.TryAcquireTickLeaseAsync("settle-lease", 1, "worker-b", t0.AddSeconds(1), TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.False(await store.TryAdvanceTickAsync("settle-lease", 0, 1, "worker-b", 5, 0, 0, CancellationToken.None));

        Assert.True(await store.TryAcquireTickLeaseAsync("settle-lease", 1, "worker-b", t0.AddSeconds(6), TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.False(await store.TryAdvanceTickAsync("settle-lease", 0, 1, "worker-a", 5, 0, 0, CancellationToken.None));
        Assert.True(await store.TryAdvanceTickAsync("settle-lease", 0, 1, "worker-b", 5, 0, 0, CancellationToken.None));

        var state = await store.GetAsync("settle-lease", CancellationToken.None);
        Assert.NotNull(state);
        Assert.Equal(1, state!.LastProcessedTick);
        Assert.Equal(5, state.TotalWoodGathered);
        Assert.False(await store.TryAcquireTickLeaseAsync("settle-lease", 1, "worker-c", t0.AddSeconds(7), TimeSpan.FromSeconds(5), CancellationToken.None));
    }

    [Mongo]
    public async Task PauseSurvivesRestartAndRejectsNewLeasesAndStaleDecisions()
    {
        var client = new MongoClient($"mongodb://127.0.0.1:{Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")}/?directConnection=true");
        var db = client.GetDatabase("roh_settlement_pause_test");
        var store = new MongoSettlementStore(db);
        var buildings = new MongoBuildingStore(db);
        var simulator = new LivingWorldSimulator(store, buildings,
            new BuildingPipeline(buildings, Manifest, BuildingCatalog.CreateDevelopmentDefault(1)));
        var admin = Guid.Parse("6372c9b2-5aec-4652-9319-07a169529d74");
        var state = new SettlementState("village", Manifest.WorldId, 1, "territory", Guid.NewGuid(),
            ArchitectCulture.Human, -1, 2, 3, 4, 1, 0, 0, 0, 0, 0);
        var token = CancellationToken.None;
        Task<bool> Change(long revision, bool paused) =>
            store.TrySetPausedAsync(state.WorldId, 1, state.SettlementId, revision, paused, admin, token);

        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            await store.SaveAsync(state, token);
            Assert.False(await store.TrySetPausedAsync("other", 1, "village", 0, true, admin, token));
            Assert.False(await store.TrySetPausedAsync(state.WorldId, 2, "village", 0, true, admin, token));
            Assert.False(await store.TrySetPausedAsync(state.WorldId, 1, "village", 0, true, Guid.Empty, token));
            Assert.True(await store.TryAcquireTickLeaseAsync("village", 1, "worker", DateTime.UtcNow, TimeSpan.FromMinutes(1), token));
            Assert.Single(await Task.WhenAll(Change(0, true), Change(0, true)), ok => ok);
            Assert.True(await store.TryAdvanceTickAsync("village", 0, 1, "worker", 0, 0, 0, token));
            await store.SaveAsync(state with { LastProcessedTick = 1 }, token);
        }

        var saved = Assert.Single(await store.ListAsync(state.WorldId, 1, null, 10, token));
        Assert.True(saved.Control!.Paused);
        Assert.Equal(admin.ToString("D"), saved.Control.ChangedBy);
        Assert.Empty(await store.ListAsync(state.WorldId, 1, saved.SettlementId, 10, token));
        Assert.False(await store.TryAcquireTickLeaseAsync("village", 2, "worker", DateTime.UtcNow, TimeSpan.FromMinutes(1), token));
        Assert.True((await simulator.AdvanceTickAsync("village", 2, token)).Paused);
        Assert.Equal(1, (await store.GetAsync("village", token))!.LastProcessedTick);
        Assert.Equal(0, await buildings.GetBalanceAsync(saved.OwnerId, state.WorldId, "wood", token));

        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") == "1")
        {
            Assert.False(await Change(0, false));
            Assert.True(await Change(1, false));
            Assert.False(await Change(0, true));
            Assert.Equal(12, (await simulator.AdvanceTickAsync("village", 2, token)).WoodGathered);
            Assert.Equal(2, (await store.GetAsync("village", token))!.Control!.Revision);
        }
    }

    [Fact]
    public async Task MongoSettlementStore_PersistsOfflineTicksAcrossRestart()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT"), out int port))
            return;

        var client = new MongoClient($"mongodb://127.0.0.1:{port}/?directConnection=true");
        var db = client.GetDatabase("roh_simulation_restart_test");
        var settlementStore = new MongoSettlementStore(db);
        var buildingStore = new MongoBuildingStore(db);
        var pipeline = new BuildingPipeline(buildingStore, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var simulator = new LivingWorldSimulator(settlementStore, buildingStore, pipeline);
        Guid ownerId = Guid.Parse("33333333-4444-5555-6666-777777777777");

        Guid walletOwner = Guid.Parse("44444444-5555-6666-7777-888888888888");
        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            await db.Client.DropDatabaseAsync("roh_simulation_restart_test", CancellationToken.None);
            await settlementStore.SaveAsync(new SettlementState(
                "settle-restart", Manifest.WorldId, Manifest.BaseVersion, "claim-r", ownerId,
                ArchitectCulture.Dwarven, 0, 0, 2, 5, 4, 1, 0, 0, 0, 0), CancellationToken.None);
            var tick = await simulator.AdvanceTickAsync("settle-restart", 1, CancellationToken.None);
            Assert.Equal(10, tick.WoodGathered);

            // Lease acquisition is exclusive and lease methods remain compatible with restart persistence.
            DateTime now = new(2026, 12, 24, 4, 0, 0, DateTimeKind.Utc);
            Assert.True(await settlementStore.TryAcquireTickLeaseAsync("settle-restart", 2, "worker-a", now,
                TimeSpan.FromSeconds(30), CancellationToken.None));
            Assert.False(await settlementStore.TryAcquireTickLeaseAsync("settle-restart", 2, "worker-b", now.AddSeconds(1),
                TimeSpan.FromSeconds(30), CancellationToken.None));
            await settlementStore.ReleaseTickLeaseAsync("settle-restart", 2, "worker-a", CancellationToken.None);

            // Idempotent wallet credit survives duplicate calls and restart.
            var credit = new[] { new ResourceAmount("wood", 5) };
            await buildingStore.CreditResourcesOnceAsync(walletOwner, Manifest.WorldId, credit, "mongo-op-1", CancellationToken.None);
            await buildingStore.CreditResourcesOnceAsync(walletOwner, Manifest.WorldId, credit, "mongo-op-1", CancellationToken.None);
            Assert.Equal(5, await buildingStore.GetBalanceAsync(walletOwner, Manifest.WorldId, "wood", CancellationToken.None));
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

            var credit = new[] { new ResourceAmount("wood", 5) };
            await buildingStore.CreditResourcesOnceAsync(walletOwner, Manifest.WorldId, credit, "mongo-op-1", CancellationToken.None);
            Assert.Equal(5, await buildingStore.GetBalanceAsync(walletOwner, Manifest.WorldId, "wood", CancellationToken.None));
        }
    }
}
