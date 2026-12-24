using MongoDB.Driver;
using ROH.Service.World.Gameplay;
using ROH.StandardModels.Gameplay;
using Xunit;

namespace ROH.Test.World;

public sealed class GameplayLoopTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 3, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class InMemoryGameplayStore : IGameplayStore
    {
        private readonly Dictionary<string, CharacterGameplayState> _chars = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CreatureState> _creatures = new(StringComparer.Ordinal);
        private readonly Dictionary<string, GameplayReceipt> _receipts = new(StringComparer.Ordinal);

        public Task SaveCharacterAsync(CharacterGameplayState state, CancellationToken token) { _chars[$"{state.WorldId}:{state.CharacterId:D}"] = state; return Task.CompletedTask; }
        public Task<CharacterGameplayState?> GetCharacterAsync(Guid id, string worldId, CancellationToken token) => Task.FromResult(_chars.GetValueOrDefault($"{worldId}:{id:D}"));
        public Task SaveCreatureAsync(CreatureState creature, CancellationToken token) { _creatures[creature.CreatureId] = creature; return Task.CompletedTask; }
        public Task<CreatureState?> GetCreatureAsync(string creatureId, CancellationToken token) => Task.FromResult(_creatures.GetValueOrDefault(creatureId));
        public Task<IReadOnlyList<CreatureState>> ListCreaturesAsync(string worldId, CancellationToken token) => Task.FromResult<IReadOnlyList<CreatureState>>(_creatures.Values.Where(c => c.WorldId == worldId).ToArray());
        public Task<GameplayReceipt?> FindReceiptAsync(string mutationId, CancellationToken token) => Task.FromResult(_receipts.GetValueOrDefault(mutationId));
        public Task SaveReceiptAsync(GameplayReceipt receipt, CancellationToken token) { _receipts[receipt.MutationId] = receipt; return Task.CompletedTask; }
    }

    [Fact]
    public async Task FullLoop_AcceptQuestCombatLootEquipLevelUpRespawnAndTurnIn()
    {
        var clock = new ManualClock();
        var store = new InMemoryGameplayStore();
        var engine = GameplayEngine.CreateDevelopmentDefault(store, clock);

        Guid playerId = Guid.NewGuid();
        const string world = "roh-alpha";
        await store.SaveCharacterAsync(new CharacterGameplayState(
            playerId, world, Level: 1, Xp: 0, Hp: 60, MaxHp: 100, BaseAttack: 12, BaseDefense: 2,
            null, null, [], [], DateTime.MinValue, 0), CancellationToken.None);

        await store.SaveCreatureAsync(new CreatureState("c1", world, "frontier_crawler", 2, 0, 0, 20, 20, 2, 50, 10, true, null, 0), CancellationToken.None);
        await store.SaveCreatureAsync(new CreatureState("c2", world, "frontier_crawler", 2, 0, 0, 20, 20, 2, 60, 10, true, null, 0), CancellationToken.None);

        // Accept quest.
        Assert.True(await engine.AcceptQuestAsync(playerId, world, "quest_clear_scouts", CancellationToken.None));

        // Out of range rejected.
        var far = await engine.AttackCreatureAsync(playerId, world, "c1", Guid.NewGuid(), 50, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.OutOfRange, far.Status);

        // First hit deals 10 dmg (12 - 2).
        var hitId = Guid.NewGuid();
        var hit1 = await engine.AttackCreatureAsync(playerId, world, "c1", hitId, 0, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Hit, hit1.Status);
        Assert.Equal(10, hit1.DamageDealt);

        // Replay returns Replayed without dealing extra damage.
        var replay = await engine.AttackCreatureAsync(playerId, world, "c1", hitId, 0, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Replayed, replay.Status);

        // Cooldown enforced.
        var tooFast = await engine.AttackCreatureAsync(playerId, world, "c1", Guid.NewGuid(), 0, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Cooldown, tooFast.Status);

        // Advance clock and defeat creature 1 -> loot drops!
        clock.Now = clock.Now.AddSeconds(1);
        var kill1 = await engine.AttackCreatureAsync(playerId, world, "c1", Guid.NewGuid(), 0, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Defeated, kill1.Status);
        Assert.Equal(50, kill1.XpAwarded);
        Assert.Contains(kill1.Loot, l => l.ItemId == "blade_iron");

        // Equip looted weapon (attack increases by +8) and use healing herb (+30 HP).
        Assert.True(await engine.EquipItemAsync(playerId, world, "blade_iron", CancellationToken.None));
        Assert.True(await engine.UseConsumableAsync(playerId, world, "herb_red", CancellationToken.None));
        var afterEquip = await store.GetCharacterAsync(playerId, world, CancellationToken.None);
        Assert.Equal(20, engine.ComputeEffectiveAttack(afterEquip!));
        Assert.Equal(90, afterEquip!.Hp);

        // Defeat creature 2 in one blow (20 - 2 = 18 dmg... wait: 18 leaves 2 HP, then second blow kills!).
        clock.Now = clock.Now.AddSeconds(1);
        var hit2 = await engine.AttackCreatureAsync(playerId, world, "c2", Guid.NewGuid(), 0, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Hit, hit2.Status);
        clock.Now = clock.Now.AddSeconds(1);
        var kill2 = await engine.AttackCreatureAsync(playerId, world, "c2", Guid.NewGuid(), 0, 0, 0, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Defeated, kill2.Status);
        Assert.True(kill2.LeveledUp);
        Assert.Equal(2, kill2.NewLevel);

        // Quest is ready to turn in -> awards reward items & XP.
        Assert.True(await engine.TurnInQuestAsync(playerId, world, "quest_clear_scouts", CancellationToken.None));
        var completed = await store.GetCharacterAsync(playerId, world, CancellationToken.None);
        Assert.Contains(completed!.Quests, q => q.QuestId == "quest_clear_scouts" && q.Status == QuestStatus.Completed);
        Assert.Contains(completed.Inventory, i => i.ItemId == "token_hunt" && i.Quantity == 3);

        // Respawn tick revives both creatures after respawn timer.
        Assert.Equal(0, await engine.TickRespawnsAsync(world, CancellationToken.None));
        clock.Now = clock.Now.AddSeconds(12);
        Assert.Equal(2, await engine.TickRespawnsAsync(world, CancellationToken.None));
        Assert.True((await store.GetCreatureAsync("c1", CancellationToken.None))!.IsAlive);
    }

    [Fact]
    public async Task AttackResolvesOverdueRespawnOnlyForAnAcceptedHit()
    {
        var clock = new ManualClock();
        var store = new InMemoryGameplayStore();
        var engine = GameplayEngine.CreateDevelopmentDefault(store, clock);
        var token = CancellationToken.None;
        var id = Guid.NewGuid();
        var mutation = Guid.NewGuid();
        await store.SaveCharacterAsync(new(id, "world", 1, 0, 100, 100, 12, 2,
            null, null, [], [], DateTime.MinValue, 0), token);
        var dead = new CreatureState("crawler", "world", "frontier_crawler", 1, 0, 0,
            0, 20, 2, 50, 10, false, clock.Now.UtcDateTime.AddSeconds(1), 1);
        await store.SaveCreatureAsync(dead, token);
        Task<CombatResult> Attack(double x) =>
            engine.AttackCreatureAsync(id, "world", "crawler", mutation, x, 0, 0, token);

        Assert.Equal(CombatResultStatus.TargetDead, (await Attack(0)).Status);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(CombatResultStatus.OutOfRange, (await Attack(100)).Status);
        Assert.Equal(dead, await store.GetCreatureAsync("crawler", token));
        var hit = await Attack(0);
        Assert.Equal((CombatResultStatus.Hit, 10), (hit.Status, hit.RemainingTargetHp));
        Assert.Equal(CombatResultStatus.Replayed, (await Attack(0)).Status);
        Assert.Equal(0, await engine.TickRespawnsAsync("world", token));
        Assert.Equal(dead with { IsAlive = true, Hp = 10, RespawnAtUtc = null, Revision = 3 },
            await store.GetCreatureAsync("crawler", token));
    }

    [Fact]
    public async Task ReplayRequiresOriginalCharacterWorldAndTargetIncludingLegacyReceipts()
    {
        var store = new InMemoryGameplayStore();
        var engine = GameplayEngine.CreateDevelopmentDefault(store);
        var actor = Guid.NewGuid();
        var mutation = Guid.NewGuid();
        var receipt = new GameplayReceipt(mutation.ToString("D"), actor, CombatResultStatus.Defeated,
            10, 0, 50, false, 1, DateTime.UtcNow);
        Task<CombatResult> Attack(Guid id, string world, string target) =>
            engine.AttackCreatureAsync(id, world, target, mutation, 0, 0, 0, CancellationToken.None);

        await store.SaveReceiptAsync(receipt, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Denied, (await Attack(actor, "world", "c1")).Status);

        await store.SaveReceiptAsync(receipt with { WorldId = "world", CreatureId = "c1" }, CancellationToken.None);
        Assert.Equal(CombatResultStatus.Denied, (await Attack(actor, "world", "c2")).Status);
        Assert.Equal(CombatResultStatus.Denied, (await Attack(actor, "other", "c1")).Status);
        Assert.Equal(CombatResultStatus.Denied, (await Attack(Guid.NewGuid(), "world", "c1")).Status);
        Assert.Equal(CombatResultStatus.Replayed, (await Attack(actor, "world", "c1")).Status);
    }

    [Fact]
    public async Task MongoGameplayStore_PersistsProgressAcrossRestart()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT"), out int port))
            return;

        var client = new MongoClient($"mongodb://127.0.0.1:{port}/?directConnection=true");
        var db = client.GetDatabase("roh_gameplay_restart_test");
        var store = new MongoGameplayStore(db);
        var engine = GameplayEngine.CreateDevelopmentDefault(store);
        Guid playerId = Guid.Parse("22222222-3333-4444-5555-666666666666");
        const string world = "roh-alpha";

        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            await db.Client.DropDatabaseAsync("roh_gameplay_restart_test", CancellationToken.None);
            await store.SaveCharacterAsync(new CharacterGameplayState(
                playerId, world, 1, 0, 100, 100, 25, 2, null, null, [], [], DateTime.MinValue, 0), CancellationToken.None);
            await store.SaveCreatureAsync(new CreatureState("rc1", world, "frontier_crawler", 1, 0, 0, 10, 10, 0, 40, 60, true, null, 0), CancellationToken.None);
            Assert.True(await engine.AcceptQuestAsync(playerId, world, "quest_clear_scouts", CancellationToken.None));
            var res = await engine.AttackCreatureAsync(playerId, world, "rc1", Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff"), 0, 0, 0, CancellationToken.None);
            Assert.Equal(CombatResultStatus.Defeated, res.Status);
        }
        else
        {
            var replay = await engine.AttackCreatureAsync(playerId, world, "rc1",
                Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff"), 0, 0, 0, CancellationToken.None);
            Assert.Equal(CombatResultStatus.Replayed, replay.Status);
            Assert.Equal(40, replay.XpAwarded);
            Assert.Contains(replay.Loot, item => item.ItemId == "blade_iron" && item.Quantity == 1);
            var p = await store.GetCharacterAsync(playerId, world, CancellationToken.None);
            Assert.NotNull(p);
            Assert.Equal(40, p!.Xp);
            Assert.Contains(p.Inventory, i => i.ItemId == "blade_iron");
            Assert.Contains(p.Quests, q => q.QuestId == "quest_clear_scouts" && q.Kills == 1);
            var c = await store.GetCreatureAsync("rc1", CancellationToken.None);
            Assert.False(c!.IsAlive);
        }
    }
}
