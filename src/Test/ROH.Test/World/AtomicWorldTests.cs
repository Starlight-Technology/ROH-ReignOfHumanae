using MongoDB.Bson;
using MongoDB.Driver;
using ROH.Service.World.Building;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public sealed class AtomicWorldTests
{
    private sealed class ReplicaSetAttribute : FactAttribute
    {
        public ReplicaSetAttribute()
        {
            if (Environment.GetEnvironmentVariable("ROH_SMOKE_REPLICA_SET") != "rohSmoke")
                Skip = "Requires the disposable replica set from scripts/roh-realtime-smoke.sh.";
        }
    }

    private static MongoClient Client()
    {
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        return new($"mongodb://127.0.0.1:{port}/?directConnection=true&replicaSet=rohSmoke&serverSelectionTimeoutMS=5000");
    }

    private static bool Restart => Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") == "1";

    // Force a real server rejection of the final write, after the domain writes.
    private static Task RejectReceiptAsync(IMongoDatabase db, string collection, string key, Guid id, CancellationToken token) =>
        db.CreateCollectionAsync(collection, new CreateCollectionOptions<BsonDocument>
        {
            Validator = Builders<BsonDocument>.Filter.Ne(key, id.ToString("D"))
        }, token);

    [ReplicaSet]
    public async Task BuildingReceiptFailureRollsBackWalletRevisionAndStructure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var client = Client();
        var db = client.GetDatabase("roh_atomic_building");
        var store = new MongoBuildingStore(db, useTransactions: true);
        var world = new WorldManifest("plot", 1, 1, 42, 256, 1);
        BuildingPipeline Pipeline() => new(store, world, BuildingCatalog.CreateDevelopmentDefault());
        var actor = new BuildingActor(new("7316ef9e-b670-40e7-b15f-a355015285af"), world.WorldId,
            BuildingActorRole.Player, 8, 0, -8);
        BuildingCommand Place(Guid id) => new(id, BuildingCommandType.Place, 0, "house_basic",
            null, 0, -1, 8, 0, 248, 0);
        var rejected = Place(new("6c4d24e7-be0f-439b-a578-735181c82110"));
        var accepted = Place(new("89785bac-a2db-40e2-b80a-579d977f0299"));
        Task<long> Balance(string id) => store.GetBalanceAsync(actor.ActorId, world.WorldId, id, token);
        Task<long> Revision() => store.GetChunkRevisionAsync(world.WorldId, 1, 0, -1, token);

        if (!Restart)
        {
            await RejectReceiptAsync(db, "world_build_receipts", "MutationId", rejected.MutationId, token);
            await store.SaveClaimAsync(new("home", world.WorldId, 1, actor.ActorId, actor.Role,
                0, -32, 32, 0, true, 10, []), token);
            await store.SetBalanceAsync(actor.ActorId, world.WorldId, "wood", 50, token);
            await store.SetBalanceAsync(actor.ActorId, world.WorldId, "stone", 50, token);

            var failure = await Assert.ThrowsAsync<MongoWriteException>(() => Pipeline().ExecuteAsync(actor, rejected, token));
            Assert.Equal(121, failure.WriteError.Code);
            Assert.Equal((50L, 50L, 0L), (await Balance("wood"), await Balance("stone"), await Revision()));
            Assert.Empty(await store.ListClaimStructuresAsync("home", true, token));
            Assert.Empty(await store.ListAuditAsync(world.WorldId, 1, 10, token));

            var results = await Task.WhenAll(Pipeline().ExecuteAsync(actor, accepted, token),
                Pipeline().ExecuteAsync(actor, accepted, token));
            Assert.Single(results, r => r.Status == BuildingStatus.Applied);
            Assert.Single(results, r => r.Status == BuildingStatus.Replayed);
            Assert.Equal(results[0].StructureId, results[1].StructureId);
        }

        var replay = await Pipeline().ExecuteAsync(actor, accepted, token);
        Assert.Equal(BuildingStatus.Replayed, replay.Status);
        Assert.Equal((30L, 40L, 1L), (await Balance("wood"), await Balance("stone"), await Revision()));
        Assert.Equal(replay.StructureId, Assert.Single(await store.ListClaimStructuresAsync("home", true, token)).StructureId);
        Assert.Equal(accepted.MutationId.ToString("D"), Assert.Single(await store.ListAuditAsync(world.WorldId, 1, 10, token)).MutationId);
    }
}
