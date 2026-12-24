using MongoDB.Driver;
using ROH.Service.World.State;
using ROH.StandardModels.Gameplay;

namespace ROH.Service.World.Gameplay;

public sealed record InventoryStack(string ItemId, int Quantity);

public sealed record QuestProgress(string QuestId, QuestStatus Status, int Kills);

public sealed record CharacterGameplayState(
    Guid CharacterId,
    string WorldId,
    int Level,
    int Xp,
    int Hp,
    int MaxHp,
    int BaseAttack,
    int BaseDefense,
    string? EquippedWeaponId,
    string? EquippedArmorId,
    InventoryStack[] Inventory,
    QuestProgress[] Quests,
    DateTime LastAttackUtc,
    long Revision);

public sealed record CreatureState(
    string CreatureId,
    string WorldId,
    string TypeId,
    double PositionX,
    double PositionY,
    double PositionZ,
    int Hp,
    int MaxHp,
    int Defense,
    int XpReward,
    double RespawnSeconds,
    bool IsAlive,
    DateTime? RespawnAtUtc,
    long Revision);

public sealed record GameplayReceipt(string MutationId, Guid CharacterId, CombatResultStatus Status, int DamageDealt, int RemainingHp, int XpAwarded, bool LeveledUp, int NewLevel, DateTime CreatedUtc,
    string? WorldId = null, string? CreatureId = null, InventoryStack[]? Loot = null);

public interface IGameplayStore
{
    Task SaveCharacterAsync(CharacterGameplayState state, CancellationToken token);
    Task<CharacterGameplayState?> GetCharacterAsync(Guid characterId, string worldId, CancellationToken token);

    Task SaveCreatureAsync(CreatureState creature, CancellationToken token);
    Task<CreatureState?> GetCreatureAsync(string creatureId, CancellationToken token);
    Task<IReadOnlyList<CreatureState>> ListCreaturesAsync(string worldId, CancellationToken token);

    Task<GameplayReceipt?> FindReceiptAsync(string mutationId, CancellationToken token);
    Task SaveReceiptAsync(GameplayReceipt receipt, CancellationToken token);
}

public sealed class MongoGameplayStore : IGameplayStore, ITransactionalStore<IGameplayStore>
{
    private sealed record CharacterDoc(
        string Id, string CharacterId, string WorldId, int Level, int Xp, int Hp, int MaxHp,
        int BaseAttack, int BaseDefense, string? EquippedWeaponId, string? EquippedArmorId,
        InventoryStack[] Inventory, QuestProgress[] Quests, DateTime LastAttackUtc, long Revision);

    private sealed record CreatureDoc(
        string Id, string WorldId, string TypeId, double PositionX, double PositionY, double PositionZ,
        int Hp, int MaxHp, int Defense, int XpReward, double RespawnSeconds, bool IsAlive,
        DateTime? RespawnAtUtc, long Revision);

    private sealed record ReceiptDoc(
        string Id, string CharacterId, CombatResultStatus Status, int DamageDealt, int RemainingHp,
        int XpAwarded, bool LeveledUp, int NewLevel, DateTime CreatedUtc)
    {
        // Existing receipts predate target binding and must remain readable.
        public string? WorldId { get; init; }
        public string? CreatureId { get; init; }
        public InventoryStack[]? Loot { get; init; }
    }

    private readonly MongoWorldCollection<CharacterDoc> _characters;
    private readonly MongoWorldCollection<CreatureDoc> _creatures;
    private readonly MongoWorldCollection<ReceiptDoc> _receipts;

    private readonly IMongoDatabase _database;
    private readonly bool _inTransaction;
    public bool UseTransactions { get; }

    public MongoGameplayStore(IMongoDatabase database) : this(database, useTransactions: false) { }

    public MongoGameplayStore(IMongoDatabase database, bool useTransactions)
        : this(database, null) => UseTransactions = useTransactions;

    private MongoGameplayStore(IMongoDatabase database, IClientSessionHandle? session)
    {
        _database = database;
        _inTransaction = session is not null;
        _characters = new(database.GetCollection<CharacterDoc>("gameplay_characters").WithWriteConcern(WriteConcern.WMajority), session);
        _creatures = new(database.GetCollection<CreatureDoc>("gameplay_creatures").WithWriteConcern(WriteConcern.WMajority), session);
        _receipts = new(database.GetCollection<ReceiptDoc>("gameplay_receipts").WithWriteConcern(WriteConcern.WMajority), session);
    }

    Task<TResult> ITransactionalStore<IGameplayStore>.RunAsync<TResult>(
        Func<IGameplayStore, CancellationToken, Task<TResult>> operation, CancellationToken token) =>
        MongoWorldTransaction.RunAsync(_database.Client,
            (session, ct) => operation(new MongoGameplayStore(_database, session), ct), token);

    private static string CharKey(string worldId, Guid characterId) => $"{worldId}:{characterId:D}";

    public async Task SaveCharacterAsync(CharacterGameplayState s, CancellationToken token)
    {
        var doc = new CharacterDoc(CharKey(s.WorldId, s.CharacterId), s.CharacterId.ToString("D"), s.WorldId,
            s.Level, s.Xp, s.Hp, s.MaxHp, s.BaseAttack, s.BaseDefense, s.EquippedWeaponId, s.EquippedArmorId,
            s.Inventory, s.Quests, s.LastAttackUtc, s.Revision);
        await _characters.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<CharacterGameplayState?> GetCharacterAsync(Guid characterId, string worldId, CancellationToken token)
    {
        string id = CharKey(worldId, characterId);
        var d = await _characters.Find(x => x.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return d is null ? null : new CharacterGameplayState(
            Guid.Parse(d.CharacterId), d.WorldId, d.Level, d.Xp, d.Hp, d.MaxHp,
            d.BaseAttack, d.BaseDefense, d.EquippedWeaponId, d.EquippedArmorId,
            d.Inventory ?? [], d.Quests ?? [], d.LastAttackUtc, d.Revision);
    }

    public async Task SaveCreatureAsync(CreatureState c, CancellationToken token)
    {
        var doc = new CreatureDoc(c.CreatureId, c.WorldId, c.TypeId, c.PositionX, c.PositionY, c.PositionZ,
            c.Hp, c.MaxHp, c.Defense, c.XpReward, c.RespawnSeconds, c.IsAlive, c.RespawnAtUtc, c.Revision);
        await _creatures.ReplaceOneAsync(x => x.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<CreatureState?> GetCreatureAsync(string creatureId, CancellationToken token)
    {
        var d = await _creatures.Find(c => c.Id == creatureId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return d is null ? null : MapCreature(d);
    }

    public async Task<IReadOnlyList<CreatureState>> ListCreaturesAsync(string worldId, CancellationToken token)
    {
        var docs = await _creatures.Find(c => c.WorldId == worldId).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(MapCreature).ToArray();
    }

    public async Task<GameplayReceipt?> FindReceiptAsync(string mutationId, CancellationToken token)
    {
        var d = await _receipts.Find(r => r.Id == mutationId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return d is null ? null : new GameplayReceipt(d.Id, Guid.Parse(d.CharacterId), d.Status, d.DamageDealt, d.RemainingHp, d.XpAwarded, d.LeveledUp, d.NewLevel,
            d.CreatedUtc, d.WorldId, d.CreatureId, d.Loot);
    }

    public async Task SaveReceiptAsync(GameplayReceipt r, CancellationToken token)
    {
        var doc = new ReceiptDoc(r.MutationId, r.CharacterId.ToString("D"), r.Status, r.DamageDealt, r.RemainingHp, r.XpAwarded, r.LeveledUp, r.NewLevel, r.CreatedUtc)
        {
            WorldId = r.WorldId,
            CreatureId = r.CreatureId,
            Loot = r.Loot
        };
        try
        {
            await _receipts.InsertOneAsync(doc, cancellationToken: token).ConfigureAwait(false);
        }
        catch (MongoWriteException ex) when (!_inTransaction && ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Idempotent receipt already stored.
        }
    }

    private static CreatureState MapCreature(CreatureDoc d) => new(
        d.Id, d.WorldId, d.TypeId, d.PositionX, d.PositionY, d.PositionZ,
        d.Hp, d.MaxHp, d.Defense, d.XpReward, d.RespawnSeconds, d.IsAlive, d.RespawnAtUtc, d.Revision);
}
