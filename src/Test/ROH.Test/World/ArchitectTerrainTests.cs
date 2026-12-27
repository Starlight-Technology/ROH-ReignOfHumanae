using MongoDB.Bson;
using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.Service.World.State;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class ArchitectTerrainTests
{
    private static readonly WorldManifest Manifest = new("roh-alpha", 1, 1, 42, 256, 1);

    private static TerrainPatchSpec Spec => new(64, 32, 1, 32, 8, 1);

    private static TerrainTileState BaseState()
    {
        var spec = Spec;
        return new TerrainTileState(spec, new float[spec.HeightCount], new byte[spec.PaintCount],
            new byte[spec.HoleCount], new byte[spec.DetailCount]);
    }

    private static MongoClient Client() =>
        new($"mongodb://127.0.0.1:{int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!)}/?directConnection=true");

    private static async Task SeedAsync(InMemoryBuildingStore store, Guid architectId)
    {
        await store.SaveClaimAsync(new LandClaim(
            "claim-demon", Manifest.WorldId, Manifest.BaseVersion,
            architectId, BuildingActorRole.NpcArchitect, 0, 0, 200, 200,
            IsProtected: false, MaxStructures: 20, AllowedBuilders: []), CancellationToken.None);
        await store.SetBalanceAsync(architectId, Manifest.WorldId, "wood", 1000, CancellationToken.None);
        await store.SetBalanceAsync(architectId, Manifest.WorldId, "stone", 1000, CancellationToken.None);
    }

    private static async Task SeedMongoAsync(MongoBuildingStore store, Guid architectId)
    {
        await store.SaveClaimAsync(new LandClaim(
            "claim-demon", Manifest.WorldId, Manifest.BaseVersion,
            architectId, BuildingActorRole.NpcArchitect, 0, 0, 200, 200,
            IsProtected: false, MaxStructures: 20, AllowedBuilders: []), CancellationToken.None);
    }

    [Fact]
    public async Task TerrainEditsAreDeterministicPerCultureAndKeepBuildingsIntactByDefault()
    {
        var planner = new DeterministicArchitectPlanner();
        var architectId = Guid.NewGuid();
        var demon = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("terrain-demon", 51, Manifest.WorldId, 0, 0, 80, 80,
            TargetBuildingCount: 1, IncludePerimeterWalls: false, IncludeLandmark: false,
            IncludeTerrainWorks: true);

        var first = await planner.PlanAsync(architectId, demon, objective, CancellationToken.None);
        var second = await planner.PlanAsync(architectId, demon, objective, CancellationToken.None);
        Assert.Equal(first.Steps.Select(s => s.MutationId), second.Steps.Select(s => s.MutationId));
        Assert.Equal(
            new[]
            {
                ArchitectTerrainEditKind.GradePad,
                ArchitectTerrainEditKind.PaintSurface,
                ArchitectTerrainEditKind.CarveOpening
            },
            first.Steps.Where(s => s.IsTerrain).Select(s => s.Terrain!.Kind));
        Assert.Equal(4, first.Steps.Count);

        var human = await planner.PlanAsync(architectId, ArchitectProfile.HumanDefault(),
            objective with { PlanId = "terrain-human" }, CancellationToken.None);
        Assert.Contains(human.Steps, s => s.Terrain?.Kind == ArchitectTerrainEditKind.Road);

        var buildingsOnly = await planner.PlanAsync(architectId, demon,
            objective with { PlanId = "buildings-only", IncludeTerrainWorks = false }, CancellationToken.None);
        Assert.DoesNotContain(buildingsOnly.Steps, s => s.IsTerrain);
    }

    [Mongo]
    public async Task TerrainStepsPreviewApplyReplayRejectForeignPlotAndRollback()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_architect_terrain_" + Guid.NewGuid().ToString("N"));
        var architectId = Guid.NewGuid();
        var playerId = Guid.NewGuid();
        var store = new InMemoryBuildingStore();
        await SeedAsync(store, architectId);
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var baseState = BaseState();
        var repository = new TerrainRepository(db, Manifest);
        var terrain = new TerrainSandbox(repository, 0, 0, architectId, baseState);
        var executor = new ArchitectExecutor(pipeline, store, terrain);
        var profile = ArchitectProfile.DemonDefault();
        var planner = new DeterministicArchitectPlanner();
        var objective = new ArchitectObjective("terrain-plan", 77, Manifest.WorldId, 0, 0, 80, 80,
            TargetBuildingCount: 1, IncludePerimeterWalls: false, IncludeLandmark: false,
            IncludeTerrainWorks: true);
        var plan = await planner.PlanAsync(architectId, profile, objective, CancellationToken.None);
        var terrainSteps = plan.Steps.Where(s => s.IsTerrain).ToArray();
        Assert.Equal(3, terrainSteps.Length);

        // No attached terrain sandbox: terrain steps are rejected and nothing is persisted.
        var missingSandbox = new ArchitectExecutor(pipeline, store);
        var missingPreview = await missingSandbox.PreviewAsync(profile, plan, ArchitectMode.LiveWorld,
            CancellationToken.None);
        Assert.False(missingPreview.Approved);
        Assert.Equal(3, missingPreview.RejectedCount);
        Assert.All(missingPreview.Steps.Where(s => terrainSteps.Any(t => t.StepIndex == s.StepIndex)),
            s => Assert.Equal(BuildingStatus.Invalid, s.Status));
        Assert.Null(await repository.LoadAsync(0, 0, CancellationToken.None));

        // Preview validates the full plan without writing buildings or terrain.
        var preview = await executor.PreviewAsync(profile, plan, ArchitectMode.LiveWorld, CancellationToken.None);
        Assert.True(preview.Approved);
        Assert.Equal(4, preview.AcceptedCount);
        Assert.Equal(0, preview.RejectedCount);
        Assert.Null(await repository.LoadAsync(0, 0, CancellationToken.None));

        // A plot owned by someone else denies terrain writes even for high-impact plans.
        var terrainOnly = plan with
        {
            PlanId = "terrain-only",
            Steps = terrainSteps.Select((s, i) =>
                s with { StepIndex = i, MutationId = DeterministicArchitectPlanner.DeterministicId("terrain-only", plan.Seed, i) })
                .ToArray()
        };
        var foreignBase = BaseState();
        var foreignTerrain = new TerrainSandbox(repository, 0, 0, playerId, foreignBase);
        var foreignExecutor = new ArchitectExecutor(pipeline, store, foreignTerrain);
        var denied = await foreignExecutor.ApplyAsync(profile, terrainOnly, ArchitectMode.LiveWorld,
            humanApprovalGranted: true, CancellationToken.None);
        Assert.Equal(0, denied.AppliedCount);
        Assert.Equal(3, denied.RejectedCount);
        Assert.All(denied.Steps, s => Assert.Equal(BuildingStatus.Denied, s.Status));
        Assert.Null(await repository.LoadAsync(0, 0, CancellationToken.None));

        // Apply once: all terrain patches and the building are persisted.
        var applied = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld,
            humanApprovalGranted: false, CancellationToken.None);
        Assert.Equal(4, applied.AppliedCount);
        Assert.Equal(0, applied.RejectedCount);
        var afterApply = await repository.LoadAsync(0, 0, CancellationToken.None);
        Assert.NotNull(afterApply);
        Assert.Equal(3, afterApply!.Revision);
        Assert.Equal(0.25f, afterApply.State.Heights[20 * 64 + 20]);
        Assert.Equal((byte)4, afterApply.State.Paint[10 * 32 + 10]);
        Assert.Contains(afterApply.State.Holes, value => value == 1);
        Assert.Single(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0,
            false, CancellationToken.None));

        // Replay after a fresh executor/sandbox is idempotent for every step.
        var restarted = new ArchitectExecutor(pipeline, store,
            new TerrainSandbox(new TerrainRepository(db, Manifest), 0, 0, architectId, BaseState()));
        var replayed = await restarted.ApplyAsync(profile, plan, ArchitectMode.LiveWorld,
            humanApprovalGranted: false, CancellationToken.None);
        Assert.Equal(0, replayed.AppliedCount);
        Assert.Equal(4, replayed.ReplayedCount);
        Assert.Equal(0, replayed.RejectedCount);
        Assert.Equal(3, (await repository.LoadAsync(0, 0, CancellationToken.None))!.Revision);

        // A copied plan cannot reuse the terrain mutation with a different edit.
        var tamperedTerrain = terrainSteps[0] with
        {
            Terrain = terrainSteps[0].Terrain! with { Height = 0.5f }
        };
        var tampered = await restarted.ApplyAsync(profile, plan with { Steps = [tamperedTerrain] },
            ArchitectMode.LiveWorld, humanApprovalGranted: false, CancellationToken.None);
        Assert.Equal(BuildingStatus.MutationIdReused, Assert.Single(tampered.Steps).Status);
        Assert.Equal(3, (await repository.LoadAsync(0, 0, CancellationToken.None))!.Revision);

        // Rollback removes the building and restores the base terrain in one append.
        var rollback = await restarted.RollbackPlanDetailedAsync(plan.PlanId, architectId, CancellationToken.None);
        Assert.Equal(1, rollback.RemovedStructures);
        Assert.Equal(3, rollback.RolledBackTerrainSteps);
        Assert.Equal(0, rollback.BlockedTerrainSteps);
        Assert.Empty(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0,
            false, CancellationToken.None));
        var afterRollback = await repository.LoadAsync(0, 0, CancellationToken.None);
        Assert.Equal(4, afterRollback!.Revision);
        Assert.All(afterRollback.State.Heights, h => Assert.Equal(0f, h));
        Assert.All(afterRollback.State.Paint, p => Assert.Equal(0, p));
        Assert.All(afterRollback.State.Holes, h => Assert.Equal(0, h));

        // Repeating rollback is a no-op.
        var repeat = await restarted.RollbackPlanDetailedAsync(plan.PlanId, architectId, CancellationToken.None);
        Assert.Equal(new ArchitectRollbackReport(0, 0, 0), repeat);
        Assert.Equal(4, (await repository.LoadAsync(0, 0, CancellationToken.None))!.Revision);
    }

    [Mongo]
    public async Task TerrainRollbackDoesNotOverwriteExternalTerrainEdits()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_architect_terrain_conflict_" + Guid.NewGuid().ToString("N"));
        var architectId = Guid.NewGuid();
        var store = new InMemoryBuildingStore();
        await SeedAsync(store, architectId);
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var repository = new TerrainRepository(db, Manifest);
        var terrain = new TerrainSandbox(repository, 0, 0, architectId, BaseState());
        var executor = new ArchitectExecutor(pipeline, store, terrain);
        var profile = ArchitectProfile.DemonDefault();
        var plan = await new DeterministicArchitectPlanner().PlanAsync(architectId, profile,
            new ArchitectObjective("terrain-conflict", 9, Manifest.WorldId, 0, 0, 80, 80,
                TargetBuildingCount: 0, IncludePerimeterWalls: false, IncludeLandmark: false,
                IncludeTerrainWorks: true), CancellationToken.None);

        var applied = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, true, CancellationToken.None);
        Assert.Equal(3, applied.AppliedCount);
        Assert.Equal(3, (await repository.LoadAsync(0, 0, CancellationToken.None))!.Revision);

        // External owner edit advances the head after the plan.
        var external = new TerrainPatchCommand(Guid.NewGuid(), 3,
            [new TerrainHeightArea(5, 5, 1, 1, [0.9f])], [], [], []);
        var externalReceipt = await terrain.ApplyAsync(new ChunkActor(architectId, Manifest.WorldId),
            terrain.Address, external, CancellationToken.None);
        Assert.Equal(TerrainPatchStatus.Applied, externalReceipt.Status);
        Assert.Equal(4, externalReceipt.Revision);

        var rollback = await executor.RollbackPlanDetailedAsync(plan.PlanId, architectId, CancellationToken.None);
        Assert.Equal(0, rollback.RemovedStructures);
        Assert.Equal(0, rollback.RolledBackTerrainSteps);
        Assert.Equal(3, rollback.BlockedTerrainSteps);
        var latest = await repository.LoadAsync(0, 0, CancellationToken.None);
        Assert.Equal(4, latest!.Revision);
        Assert.Equal(0.9f, latest.State.Heights[5 * 64 + 5]);
    }

    [Mongo]
    public async Task InvalidTerrainEditsAreRejectedWithoutWrites()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_architect_terrain_invalid_" + Guid.NewGuid().ToString("N"));
        var architectId = Guid.NewGuid();
        var store = new InMemoryBuildingStore();
        await SeedAsync(store, architectId);
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var repository = new TerrainRepository(db, Manifest);
        var terrain = new TerrainSandbox(repository, 0, 0, architectId, BaseState());
        var executor = new ArchitectExecutor(pipeline, store, terrain);
        var profile = ArchitectProfile.DemonDefault();
        var plan = await new DeterministicArchitectPlanner().PlanAsync(architectId, profile,
            new ArchitectObjective("terrain-invalid", 31, Manifest.WorldId, 0, 0, 80, 80,
                TargetBuildingCount: 0, IncludePerimeterWalls: false, IncludeLandmark: false,
                IncludeTerrainWorks: true), CancellationToken.None);
        var terrainSteps = plan.Steps.Where(s => s.IsTerrain).ToArray();
        Assert.Equal(3, terrainSteps.Length);

        var invalid = plan with
        {
            Steps =
            [
                terrainSteps[0] with { Terrain = terrainSteps[0].Terrain! with { LocalX = 1, LocalZ = 1 } },
                terrainSteps[1] with { Terrain = terrainSteps[1].Terrain! with { Layer = 7 } },
                terrainSteps[2] with { Terrain = terrainSteps[2].Terrain! with { SizeX = double.NaN } }
            ]
        };

        var preview = await executor.PreviewAsync(profile, invalid, ArchitectMode.LiveWorld,
            CancellationToken.None);
        Assert.False(preview.Approved);
        Assert.Equal(0, preview.AcceptedCount);
        Assert.Equal(3, preview.RejectedCount);
        Assert.All(preview.Steps, s => Assert.Equal(BuildingStatus.Invalid, s.Status));
        Assert.Null(await repository.LoadAsync(0, 0, CancellationToken.None));

        var apply = await executor.ApplyAsync(profile, invalid, ArchitectMode.LiveWorld, false,
            CancellationToken.None);
        Assert.Equal(0, apply.AppliedCount);
        Assert.Equal(3, apply.RejectedCount);
        Assert.All(apply.Steps, s => Assert.Equal(BuildingStatus.Invalid, s.Status));
        Assert.Null(await repository.LoadAsync(0, 0, CancellationToken.None));
    }

    [Mongo]
    public async Task PersistentTerrainPlanReplaysAndRollsBackAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var architectId = new Guid("7a6e1d32-28f0-4f6e-a8f4-0f6a5e3c9b11");
        var profile = ArchitectProfile.DemonDefault();
        var objective = new ArchitectObjective("persistent-terrain-plan", 14, Manifest.WorldId, 0, 0, 80, 80,
            TargetBuildingCount: 2, IncludePerimeterWalls: false, IncludeLandmark: false,
            IncludeTerrainWorks: true);
        var planner = new DeterministicArchitectPlanner();
        using var client = Client();
        var db = client.GetDatabase("roh_architect_terrain_restart");
        var store = new MongoBuildingStore(db,
            useTransactions: Environment.GetEnvironmentVariable("ROH_SMOKE_REPLICA_SET") is not null);
        var repository = new TerrainRepository(db, Manifest);
        var terrain = new TerrainSandbox(repository, 0, 0, architectId, BaseState());
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));
        var executor = new ArchitectExecutor(pipeline, store, terrain);
        bool restart = Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") == "1";

        var plan = await planner.PlanAsync(architectId, profile, objective, token);
        Assert.Equal(5, plan.Steps.Count);
        Assert.Equal(3, plan.Steps.Count(s => s.IsTerrain));

        if (!restart)
        {
            await SeedMongoAsync(store, architectId);
            await store.SetBalanceAsync(architectId, Manifest.WorldId, "wood", 100, token);
            await store.SetBalanceAsync(architectId, Manifest.WorldId, "stone", 100, token);
            var applied = await executor.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, false, token);
            Assert.Equal(5, applied.AppliedCount);
            Assert.Equal(0, applied.RejectedCount);
            var persisted = await repository.LoadAsync(0, 0, token);
            Assert.Equal(3, persisted!.Revision);
            Assert.Contains(persisted.State.Holes, h => h == 1);
            long tagged = await db.GetCollection<BsonDocument>("world_terrain")
                .CountDocumentsAsync(Builders<BsonDocument>.Filter.Eq("PlanId", plan.PlanId), cancellationToken: token);
            Assert.Equal(3, tagged);
        }

        // A fresh executor and sandbox must replay without duplicates or costs.
        var restartedRepository = new TerrainRepository(db, Manifest);
        var restarted = new ArchitectExecutor(pipeline, store,
            new TerrainSandbox(restartedRepository, 0, 0, architectId, BaseState()));
        var replay = await restarted.ApplyAsync(profile, plan, ArchitectMode.LiveWorld, false, token);
        Assert.Equal(0, replay.AppliedCount);
        Assert.Equal(5, replay.ReplayedCount);
        Assert.Equal(0, replay.RejectedCount);
        Assert.Equal(3, (await restartedRepository.LoadAsync(0, 0, token))!.Revision);
        Assert.Equal(60, await store.GetBalanceAsync(architectId, Manifest.WorldId, "wood", token));
        Assert.Equal(80, await store.GetBalanceAsync(architectId, Manifest.WorldId, "stone", token));

        if (restart)
        {
            var rollback = await restarted.RollbackPlanDetailedAsync(plan.PlanId, architectId, token);
            Assert.Equal(2, rollback.RemovedStructures);
            Assert.Equal(3, rollback.RolledBackTerrainSteps);
            Assert.Equal(0, rollback.BlockedTerrainSteps);
            Assert.Empty(await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0,
                false, token));
            var restored = await restartedRepository.LoadAsync(0, 0, token);
            Assert.Equal(4, restored!.Revision);
            Assert.All(restored.State.Heights, h => Assert.Equal(0f, h));
            Assert.All(restored.State.Paint, p => Assert.Equal(0, p));
            Assert.All(restored.State.Holes, h => Assert.Equal(0, h));
            var repeat = await restarted.RollbackPlanDetailedAsync(plan.PlanId, architectId, token);
            Assert.Equal(new ArchitectRollbackReport(0, 0, 0), repeat);
            Assert.Equal(4, (await restartedRepository.LoadAsync(0, 0, token))!.Revision);
        }
    }
}
