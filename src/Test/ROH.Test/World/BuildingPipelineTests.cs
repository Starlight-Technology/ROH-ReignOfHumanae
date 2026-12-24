using MongoDB.Driver;
using ROH.Service.World.Building;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class BuildingPipelineTests
{
    private static readonly WorldManifest Manifest = new("roh-alpha", 1, 1, 42, 256, 1);

    private static async Task<(BuildingPipeline Pipeline, InMemoryBuildingStore Store, BuildingActor Player, BuildingActor Stranger, BuildingActor Npc)> SetupAsync(Func<double, double, float>? slope = null)
    {
        var store = new InMemoryBuildingStore();
        var player = new BuildingActor(Guid.NewGuid(), Manifest.WorldId, BuildingActorRole.Player, 20, 0, 20);
        var stranger = new BuildingActor(Guid.NewGuid(), Manifest.WorldId, BuildingActorRole.Player, 20, 0, 20);
        var npc = new BuildingActor(Guid.NewGuid(), Manifest.WorldId, BuildingActorRole.NpcArchitect, 20, 0, 20);

        await store.SaveClaimAsync(new LandClaim(
            "claim-player-1", Manifest.WorldId, Manifest.BaseVersion,
            player.ActorId, BuildingActorRole.Player, 0, 0, 80, 80, IsProtected: true, MaxStructures: 10, AllowedBuilders: []), CancellationToken.None);

        await store.SetBalanceAsync(player.ActorId, Manifest.WorldId, "wood", 100, CancellationToken.None);
        await store.SetBalanceAsync(player.ActorId, Manifest.WorldId, "stone", 100, CancellationToken.None);
        await store.SetBalanceAsync(npc.ActorId, Manifest.WorldId, "wood", 500, CancellationToken.None);
        await store.SetBalanceAsync(npc.ActorId, Manifest.WorldId, "stone", 500, CancellationToken.None);

        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1), slope);
        return (pipeline, store, player, stranger, npc);
    }

    [Fact]
    public async Task PlaceHouseAndWall_PreviewDebitsIdempotencyUpgradeRepairRemove()
    {
        var (pipeline, store, player, _, _) = await SetupAsync();

        var houseCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 20, 0, 20, 0);
        var preview = await pipeline.PreviewAsync(player, houseCmd, CancellationToken.None);
        Assert.True(preview.Approved);
        Assert.Equal(100, await store.GetBalanceAsync(player.ActorId, Manifest.WorldId, "wood", CancellationToken.None));

        var receipt1 = await pipeline.ExecuteAsync(player, houseCmd, CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, receipt1.Status);
        Assert.Equal(1, receipt1.Revision);
        Assert.Equal(80, await store.GetBalanceAsync(player.ActorId, Manifest.WorldId, "wood", CancellationToken.None));
        Assert.Equal(90, await store.GetBalanceAsync(player.ActorId, Manifest.WorldId, "stone", CancellationToken.None));

        // Replay must not double-charge.
        var replay = await pipeline.ExecuteAsync(player, houseCmd, CancellationToken.None);
        Assert.Equal(BuildingStatus.Replayed, replay.Status);
        Assert.Equal(receipt1.StructureId, replay.StructureId);
        Assert.Equal(80, await store.GetBalanceAsync(player.ActorId, Manifest.WorldId, "wood", CancellationToken.None));

        // Reusing same MutationId for a different command fails.
        var reused = new BuildingCommand(houseCmd.MutationId, BuildingCommandType.Place, 1, "wall_modular", null, 0, 0, 32, 0, 20, 0);
        var reusedReceipt = await pipeline.ExecuteAsync(player, reused, CancellationToken.None);
        Assert.Equal(BuildingStatus.MutationIdReused, reusedReceipt.Status);

        // Modular wall adjacent to house succeeds.
        var wallCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 1, "wall_modular", null, 0, 0, 30, 0, 20, 0);
        var wallReceipt = await pipeline.ExecuteAsync(player, wallCmd, CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, wallReceipt.Status);
        Assert.Equal(2, wallReceipt.Revision);

        // Upgrade house -> house_tier2.
        var upgradeCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Upgrade, 2, null, receipt1.StructureId, 0, 0, 20, 0, 20, 0);
        var upgradeReceipt = await pipeline.ExecuteAsync(player, upgradeCmd, CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, upgradeReceipt.Status);
        var upgraded = await store.GetStructureAsync(receipt1.StructureId!, CancellationToken.None);
        Assert.Equal("house_tier2", upgraded!.PrefabId);
        Assert.Equal(2, upgraded.Tier);

        // Damage and repair.
        store.ForceStructureHealth(receipt1.StructureId!, 150);
        var repairCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Repair, 3, null, receipt1.StructureId, 0, 0, 20, 0, 20, 0);
        var repairReceipt = await pipeline.ExecuteAsync(player, repairCmd, CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, repairReceipt.Status);
        var repaired = await store.GetStructureAsync(receipt1.StructureId!, CancellationToken.None);
        Assert.Equal(repaired!.MaxHealth, repaired.Health);

        // Remove tombstones the wall and refunds partial resources.
        long stoneBefore = await store.GetBalanceAsync(player.ActorId, Manifest.WorldId, "stone", CancellationToken.None);
        var removeCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Remove, 4, null, wallReceipt.StructureId, 0, 0, 30, 0, 20, 0);
        var removeReceipt = await pipeline.ExecuteAsync(player, removeCmd, CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, removeReceipt.Status);
        Assert.Equal(stoneBefore + 3, await store.GetBalanceAsync(player.ActorId, Manifest.WorldId, "stone", CancellationToken.None));
        var active = await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, includeRemoved: false, CancellationToken.None);
        Assert.Single(active);
    }

    [Fact]
    public async Task Rejections_ProtectOwnershipRangeSlopeOccupancyAndResources()
    {
        var (pipeline, store, player, stranger, npc) = await SetupAsync(slope: (x, z) => x > 50 ? 45f : 5f);

        // Stranger cannot build on player's protected plot.
        var cmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 20, 0, 20, 0);
        Assert.Equal(BuildingStatus.ProtectedZone, (await pipeline.ExecuteAsync(stranger, cmd, CancellationToken.None)).Status);

        // NPC architect cannot silently overwrite player land.
        Assert.Equal(BuildingStatus.ProtectedZone, (await pipeline.ExecuteAsync(npc, cmd, CancellationToken.None)).Status);

        // Steep terrain rejected.
        var steepCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 60, 0, 20, 0);
        var farPlayer = player with { PositionX = 60, PositionZ = 20 };
        Assert.Equal(BuildingStatus.SlopeTooSteep, (await pipeline.ExecuteAsync(farPlayer, steepCmd, CancellationToken.None)).Status);

        // Out of interaction range rejected.
        var distantPlayer = player with { PositionX = 200, PositionZ = 200 };
        Assert.Equal(BuildingStatus.OutOfRange, (await pipeline.ExecuteAsync(distantPlayer, cmd, CancellationToken.None)).Status);

        // Out of chunk bounds rejected.
        var oobCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 1, 0, 1, 0);
        Assert.Equal(BuildingStatus.OutOfBounds, (await pipeline.ExecuteAsync(player, oobCmd, CancellationToken.None)).Status);

        // Valid place succeeds, overlapping place rejected, conflict rejected.
        Assert.Equal(BuildingStatus.Applied, (await pipeline.ExecuteAsync(player, cmd, CancellationToken.None)).Status);
        var overlapCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 1, "house_basic", null, 0, 0, 22, 0, 22, 0);
        Assert.Equal(BuildingStatus.Occupied, (await pipeline.ExecuteAsync(player, overlapCmd, CancellationToken.None)).Status);

        var staleCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "wall_modular", null, 0, 0, 32, 0, 20, 0);
        Assert.Equal(BuildingStatus.Conflict, (await pipeline.ExecuteAsync(player, staleCmd, CancellationToken.None)).Status);

        // NPC cannot remove player's house either.
        var active = await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, CancellationToken.None);
        var removeByNpc = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Remove, 1, null, active[0].StructureId, 0, 0, 20, 0, 20, 0);
        Assert.Equal(BuildingStatus.ProtectedZone, (await pipeline.ExecuteAsync(npc, removeByNpc, CancellationToken.None)).Status);

        // Insufficient resources rejected.
        await store.SetBalanceAsync(player.ActorId, Manifest.WorldId, "wood", 0, CancellationToken.None);
        var brokeCmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 1, "house_basic", null, 0, 0, 36, 0, 20, 0);
        Assert.Equal(BuildingStatus.InsufficientResources, (await pipeline.ExecuteAsync(player, brokeCmd, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task MongoStore_PersistsStructuresAndBalancesAcrossRestart()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT"), out int port))
            return;

        var client = new MongoClient($"mongodb://127.0.0.1:{port}/?directConnection=true");
        var db = client.GetDatabase("roh_building_restart_test");
        var store = new MongoBuildingStore(db);
        var pipeline = new BuildingPipeline(store, Manifest, BuildingCatalog.CreateDevelopmentDefault(1));

        bool verifyRestart = Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") == "1";
        Guid ownerId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var actor = new BuildingActor(ownerId, Manifest.WorldId, BuildingActorRole.Player, 20, 0, 20);
        var placeId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        if (!verifyRestart)
        {
            await db.Client.DropDatabaseAsync("roh_building_restart_test", CancellationToken.None);
            await store.SaveClaimAsync(new LandClaim(
                "claim-restart", Manifest.WorldId, Manifest.BaseVersion,
                ownerId, BuildingActorRole.Player, 0, 0, 100, 100, true, 10, []), CancellationToken.None);
            await store.SetBalanceAsync(ownerId, Manifest.WorldId, "wood", 50, CancellationToken.None);
            await store.SetBalanceAsync(ownerId, Manifest.WorldId, "stone", 50, CancellationToken.None);

            var cmd = new BuildingCommand(placeId, BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 20, 0, 20, 0);
            var res = await pipeline.ExecuteAsync(actor, cmd, CancellationToken.None);
            Assert.Equal(BuildingStatus.Applied, res.Status);
        }
        else
        {
            var structures = await store.ListChunkStructuresAsync(Manifest.WorldId, Manifest.BaseVersion, 0, 0, false, CancellationToken.None);
            Assert.Single(structures);
            Assert.Equal("house_basic", structures[0].PrefabId);
            Assert.Equal(30, await store.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None));
            Assert.Equal(40, await store.GetBalanceAsync(ownerId, Manifest.WorldId, "stone", CancellationToken.None));

            // Replaying after restart must not double charge.
            var cmd = new BuildingCommand(placeId, BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 20, 0, 20, 0);
            var replay = await pipeline.ExecuteAsync(actor, cmd, CancellationToken.None);
            Assert.Equal(BuildingStatus.Replayed, replay.Status);
            Assert.Equal(30, await store.GetBalanceAsync(ownerId, Manifest.WorldId, "wood", CancellationToken.None));
        }
    }
}
