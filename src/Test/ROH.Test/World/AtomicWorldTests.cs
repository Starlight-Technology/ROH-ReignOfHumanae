using MongoDB.Bson;
using MongoDB.Driver;
using ROH.Service.World.Building;
using ROH.Service.World.Gameplay;
using ROH.StandardModels.Gameplay;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public sealed class AtomicWorldTests
{
    internal sealed class ReplicaSetAttribute : FactAttribute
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

    [ReplicaSet]
    public async Task CombatFailureRollsBackKillAndRewardsAndOnlyOneContenderCanWin()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var client = Client();
        var db = client.GetDatabase("roh_atomic_gameplay");
        var store = new MongoGameplayStore(db, useTransactions: true);
        const string world = "hunt";
        const string target = "crawler";
        const string quest = "quest_clear_scouts";
        Guid first = new("b20ef99a-41f7-4ec0-9567-1d215ff968e6");
        Guid second = new("a9d3f987-0113-4c3c-91fa-f7ada022dd07");
        Guid rejected = new("5462ff1a-64fe-4bc2-a6be-9ab0116b0102");
        Guid firstAttack = new("b329e165-6b4d-471d-9cc2-d4fb8232f65d");
        Guid secondAttack = new("376295c9-ec01-41bb-92bc-fc87a445fe89");
        GameplayEngine Engine() => GameplayEngine.CreateDevelopmentDefault(store);
        Task<CombatResult> Attack(Guid player, Guid mutation) =>
            Engine().AttackCreatureAsync(player, world, target, mutation, 0, 0, 0, token);

        async Task AssertUnrewarded(Guid player)
        {
            var state = Assert.IsType<CharacterGameplayState>(await store.GetCharacterAsync(player, world, token));
            Assert.Equal((0, 0L, DateTime.MinValue), (state.Xp, state.Revision, state.LastAttackUtc));
            Assert.Empty(state.Inventory);
            Assert.Equal(new QuestProgress(quest, QuestStatus.Active, 1), Assert.Single(state.Quests));
        }

        if (!Restart)
        {
            await RejectReceiptAsync(db, "gameplay_receipts", "_id", rejected, token);
            foreach (var player in new[] { first, second })
                await store.SaveCharacterAsync(new(player, world, 1, 0, 100, 100, 12, 2, null, null, [],
                    [new(quest, QuestStatus.Active, 1)], DateTime.MinValue, 0), token);
            await store.SaveCreatureAsync(new(target, world, "frontier_crawler", 1, 0, 0, 10, 10,
                2, 50, 60, true, null, 0), token);

            var failure = await Assert.ThrowsAsync<MongoWriteException>(() => Attack(first, rejected));
            Assert.Equal(121, failure.WriteError.Code);
            await AssertUnrewarded(first);
            var live = Assert.IsType<CreatureState>(await store.GetCreatureAsync(target, token));
            Assert.True(live.IsAlive);
            Assert.Equal((10, 0L), (live.Hp, live.Revision));
            Assert.Null(live.RespawnAtUtc);

            var race = await Task.WhenAll(Attack(first, firstAttack), Attack(second, secondAttack));
            Assert.Single(race, result => result.Status == CombatResultStatus.Defeated);
            Assert.Single(race, result => result.Status == CombatResultStatus.TargetDead);
        }

        Assert.Null(await store.FindReceiptAsync(rejected.ToString("D"), token));
        var receipt = Assert.Single(new[]
        {
            await store.FindReceiptAsync(firstAttack.ToString("D"), token),
            await store.FindReceiptAsync(secondAttack.ToString("D"), token)
        }.OfType<GameplayReceipt>());
        var winner = receipt.CharacterId;
        await AssertUnrewarded(winner == first ? second : first);
        var replay = await Attack(winner, Guid.Parse(receipt.MutationId));
        Assert.Equal(CombatResultStatus.Replayed, replay.Status);
        Assert.Equal(50, replay.XpAwarded);
        Assert.Contains(replay.Loot, drop => drop.ItemId == "blade_iron");

        if (!Restart)
        {
            var claims = await Task.WhenAll(Engine().TurnInQuestAsync(winner, world, quest, token),
                Engine().TurnInQuestAsync(winner, world, quest, token));
            Assert.Single(claims, success => success);
        }
        var rewarded = Assert.IsType<CharacterGameplayState>(await store.GetCharacterAsync(winner, world, token));
        Assert.Equal((2, 30, 2L), (rewarded.Level, rewarded.Xp, rewarded.Revision));
        Assert.Equal(new QuestProgress(quest, QuestStatus.Completed, 2), Assert.Single(rewarded.Quests));
        Assert.Contains(new InventoryStack("blade_iron", 1), rewarded.Inventory);
        Assert.Contains(new InventoryStack("token_hunt", 3), rewarded.Inventory);
        var dead = Assert.IsType<CreatureState>(await store.GetCreatureAsync(target, token));
        Assert.False(dead.IsAlive);
        Assert.Equal((0, 1L), (dead.Hp, dead.Revision));
    }
}
