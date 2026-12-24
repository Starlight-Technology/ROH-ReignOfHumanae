using ROH.Service.World.State;
using ROH.StandardModels.Gameplay;

namespace ROH.Service.World.Gameplay;

/// <summary>
/// Minimal server-authoritative combat, XP/level, loot, equipment, respawn and
/// quest state machine. Client damage, HP, XP and drop claims are never accepted.
/// </summary>
public sealed class GameplayEngine
{
    public const double DefaultMeleeRangeMeters = 4.5;
    public static readonly TimeSpan DefaultAttackCooldown = TimeSpan.FromMilliseconds(500);

    private readonly IGameplayStore _store;
    private readonly Dictionary<string, ItemDefinition> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, QuestDefinition> _quests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LootEntry[]> _lootTables = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly Func<string, int, double> _lootRoll;

    public GameplayEngine(
        IGameplayStore store,
        IEnumerable<ItemDefinition> items,
        IEnumerable<QuestDefinition> quests,
        IReadOnlyDictionary<string, LootEntry[]> lootTables,
        TimeProvider? clock = null,
        Func<string, int, double>? lootRoll = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        foreach (var item in items) _items[item.ItemId] = item;
        foreach (var quest in quests) _quests[quest.QuestId] = quest;
        foreach (var kv in lootTables) _lootTables[kv.Key] = kv.Value;
        _clock = clock ?? TimeProvider.System;
        _lootRoll = lootRoll ?? DefaultDeterministicRoll;
    }

    public int ComputeEffectiveAttack(CharacterGameplayState character)
    {
        int bonus = 0;
        if (character.EquippedWeaponId is not null && _items.TryGetValue(character.EquippedWeaponId, out var w))
            bonus += w.AttackBonus;
        if (character.EquippedArmorId is not null && _items.TryGetValue(character.EquippedArmorId, out var a))
            bonus += a.AttackBonus;
        return Math.Max(1, character.BaseAttack + bonus);
    }

    public int ComputeEffectiveDefense(CharacterGameplayState character)
    {
        int bonus = 0;
        if (character.EquippedArmorId is not null && _items.TryGetValue(character.EquippedArmorId, out var a))
            bonus += a.DefenseBonus;
        return Math.Max(0, character.BaseDefense + bonus);
    }

    public static int XpRequiredForNextLevel(int currentLevel) => Math.Max(50, currentLevel * 100);

    // Each attempt reads fresh state from its own store. All writes, including
    // the receipt, must use that same store so concurrent actions cannot lose XP.
    private Task<TResult> MutateAsync<TResult>(Func<IGameplayStore, CancellationToken, Task<TResult>> operation,
        CancellationToken token) =>
        _store is ITransactionalStore<IGameplayStore> { UseTransactions: true } transactions
            ? transactions.RunAsync(operation, token)
            : operation(_store, token);

    public Task<CombatResult> AttackCreatureAsync(
        Guid characterId,
        string worldId,
        string creatureId,
        Guid mutationId,
        double actorX,
        double actorY,
        double actorZ,
        CancellationToken token) =>
        MutateAsync((store, ct) => AttackCreatureCoreAsync(store, characterId, worldId, creatureId, mutationId, actorX, actorY, actorZ, ct), token);

    private async Task<CombatResult> AttackCreatureCoreAsync(IGameplayStore store,
        Guid characterId,
        string worldId,
        string creatureId,
        Guid mutationId,
        double actorX,
        double actorY,
        double actorZ,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (characterId == Guid.Empty || mutationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(worldId) || string.IsNullOrWhiteSpace(creatureId))
            return new CombatResult(CombatResultStatus.Invalid, reason: "Invalid attack parameters.");

        string mutationKey = mutationId.ToString("D");
        var previous = await store.FindReceiptAsync(mutationKey, token).ConfigureAwait(false);
        if (previous is not null)
        {
            // A legacy receipt cannot prove the original target. Never reapply it.
            if (previous.CharacterId != characterId || previous.WorldId != worldId || previous.CreatureId != creatureId)
                return new CombatResult(CombatResultStatus.Denied, reason: "MutationId does not match this attack.");

            return new CombatResult(CombatResultStatus.Replayed, previous.DamageDealt, previous.RemainingHp,
                previous.XpAwarded, previous.LeveledUp, previous.NewLevel,
                previous.Loot?.Select(item => new LootDrop(item.ItemId, item.Quantity)).ToArray(), "Replayed attack.");
        }

        var player = await store.GetCharacterAsync(characterId, worldId, token).ConfigureAwait(false);
        if (player is null) return new CombatResult(CombatResultStatus.NotFound, reason: "Character not found.");
        if (player.Hp <= 0) return new CombatResult(CombatResultStatus.ActorDead, reason: "Character is defeated.");

        var creature = await store.GetCreatureAsync(creatureId, token).ConfigureAwait(false);
        if (creature is null || creature.WorldId != worldId) return new CombatResult(CombatResultStatus.NotFound, reason: "Creature not found.");
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        // An unloaded region may have missed its tick. Resolve only this target
        // and persist the respawn together with a successful attack.
        creature = RespawnIfDue(creature, now) ?? creature;
        if (!creature.IsAlive || creature.Hp <= 0) return new CombatResult(CombatResultStatus.TargetDead, reason: "Creature is already defeated.");

        if (player.LastAttackUtc != DateTime.MinValue && now - player.LastAttackUtc < DefaultAttackCooldown)
            return new CombatResult(CombatResultStatus.Cooldown, reason: "Attack is on cooldown.");

        double dist = Distance3D(actorX, actorY, actorZ, creature.PositionX, creature.PositionY, creature.PositionZ);
        if (!double.IsFinite(dist) || dist > DefaultMeleeRangeMeters)
            return new CombatResult(CombatResultStatus.OutOfRange, reason: $"Target is {dist:0.0} m away.");

        int damage = Math.Max(1, ComputeEffectiveAttack(player) - creature.Defense);
        int remainingHp = Math.Max(0, creature.Hp - damage);
        bool defeated = remainingHp == 0;

        int xpAwarded = 0;
        bool leveledUp = false;
        int newLevel = player.Level;
        int newXp = player.Xp;
        int newMaxHp = player.MaxHp;
        int newHp = player.Hp;
        int newBaseAtk = player.BaseAttack;
        var inventory = player.Inventory.ToList();
        var quests = player.Quests.ToList();
        var drops = new List<LootDrop>();

        if (defeated)
        {
            xpAwarded = creature.XpReward;
            newXp += xpAwarded;
            while (newXp >= XpRequiredForNextLevel(newLevel))
            {
                newXp -= XpRequiredForNextLevel(newLevel);
                newLevel++;
                newMaxHp += 20;
                newHp = newMaxHp;
                newBaseAtk += 3;
                leveledUp = true;
            }

            if (_lootTables.TryGetValue(creature.TypeId, out var table))
            {
                for (int i = 0; i < table.Length; i++)
                {
                    double roll = _lootRoll(creature.CreatureId, i);
                    if (roll <= table[i].DropChance)
                    {
                        AddItem(inventory, table[i].ItemId, table[i].Quantity);
                        drops.Add(new LootDrop(table[i].ItemId, table[i].Quantity));
                    }
                }
            }

            for (int i = 0; i < quests.Count; i++)
            {
                var q = quests[i];
                if (q.Status != QuestStatus.Active) continue;
                if (_quests.TryGetValue(q.QuestId, out var def) && def.TargetCreatureType == creature.TypeId)
                {
                    int kills = q.Kills + 1;
                    quests[i] = q with
                    {
                        Kills = kills,
                        Status = kills >= def.RequiredKills ? QuestStatus.ReadyToTurnIn : QuestStatus.Active
                    };
                }
            }

            await store.SaveCreatureAsync(creature with
            {
                Hp = 0,
                IsAlive = false,
                RespawnAtUtc = now.AddSeconds(Math.Max(1, creature.RespawnSeconds)),
                Revision = creature.Revision + 1
            }, token).ConfigureAwait(false);
        }
        else
        {
            await store.SaveCreatureAsync(creature with
            {
                Hp = remainingHp,
                Revision = creature.Revision + 1
            }, token).ConfigureAwait(false);
        }

        await store.SaveCharacterAsync(player with
        {
            Level = newLevel,
            Xp = newXp,
            Hp = newHp,
            MaxHp = newMaxHp,
            BaseAttack = newBaseAtk,
            Inventory = inventory.ToArray(),
            Quests = quests.ToArray(),
            LastAttackUtc = now,
            Revision = player.Revision + 1
        }, token).ConfigureAwait(false);

        var status = defeated ? CombatResultStatus.Defeated : CombatResultStatus.Hit;
        await store.SaveReceiptAsync(new GameplayReceipt(mutationKey, characterId, status, damage, remainingHp,
            xpAwarded, leveledUp, newLevel, now, worldId, creatureId,
            drops.Select(item => new InventoryStack(item.ItemId, item.Quantity)).ToArray()), token).ConfigureAwait(false);
        return new CombatResult(status, damage, remainingHp, xpAwarded, leveledUp, newLevel, drops, defeated ? "Defeated." : "Hit.");
    }

    public Task<bool> EquipItemAsync(Guid characterId, string worldId, string itemId, CancellationToken token) =>
        MutateAsync((store, ct) => EquipItemCoreAsync(store, characterId, worldId, itemId, ct), token);

    private async Task<bool> EquipItemCoreAsync(IGameplayStore store,
        Guid characterId, string worldId, string itemId, CancellationToken token)
    {
        if (!_items.TryGetValue(itemId, out var item) || item.Slot == ItemSlot.None)
            return false;

        var player = await store.GetCharacterAsync(characterId, worldId, token).ConfigureAwait(false);
        if (player is null) return false;
        if (!player.Inventory.Any(s => s.ItemId == itemId && s.Quantity > 0))
            return false;

        var updated = item.Slot switch
        {
            ItemSlot.Weapon => player with { EquippedWeaponId = itemId, Revision = player.Revision + 1 },
            ItemSlot.Armor => player with { EquippedArmorId = itemId, Revision = player.Revision + 1 },
            _ => player
        };
        await store.SaveCharacterAsync(updated, token).ConfigureAwait(false);
        return true;
    }

    public Task<bool> UseConsumableAsync(Guid characterId, string worldId, string itemId, CancellationToken token) =>
        MutateAsync((store, ct) => UseConsumableCoreAsync(store, characterId, worldId, itemId, ct), token);

    private async Task<bool> UseConsumableCoreAsync(IGameplayStore store,
        Guid characterId, string worldId, string itemId, CancellationToken token)
    {
        if (!_items.TryGetValue(itemId, out var item) || item.HealAmount <= 0)
            return false;

        var player = await store.GetCharacterAsync(characterId, worldId, token).ConfigureAwait(false);
        if (player is null || player.Hp <= 0) return false;

        var inv = player.Inventory.ToList();
        int idx = inv.FindIndex(s => s.ItemId == itemId && s.Quantity > 0);
        if (idx < 0) return false;

        if (inv[idx].Quantity <= 1) inv.RemoveAt(idx);
        else inv[idx] = inv[idx] with { Quantity = inv[idx].Quantity - 1 };

        int healed = Math.Min(player.MaxHp, player.Hp + item.HealAmount);
        await store.SaveCharacterAsync(player with { Hp = healed, Inventory = inv.ToArray(), Revision = player.Revision + 1 }, token).ConfigureAwait(false);
        return true;
    }

    public Task<bool> AcceptQuestAsync(Guid characterId, string worldId, string questId, CancellationToken token) =>
        MutateAsync((store, ct) => AcceptQuestCoreAsync(store, characterId, worldId, questId, ct), token);

    private async Task<bool> AcceptQuestCoreAsync(IGameplayStore store,
        Guid characterId, string worldId, string questId, CancellationToken token)
    {
        if (!_quests.ContainsKey(questId)) return false;
        var player = await store.GetCharacterAsync(characterId, worldId, token).ConfigureAwait(false);
        if (player is null) return false;
        if (player.Quests.Any(q => q.QuestId == questId)) return false;

        var quests = player.Quests.Append(new QuestProgress(questId, QuestStatus.Active, 0)).ToArray();
        await store.SaveCharacterAsync(player with { Quests = quests, Revision = player.Revision + 1 }, token).ConfigureAwait(false);
        return true;
    }

    public Task<bool> TurnInQuestAsync(Guid characterId, string worldId, string questId, CancellationToken token) =>
        MutateAsync((store, ct) => TurnInQuestCoreAsync(store, characterId, worldId, questId, ct), token);

    private async Task<bool> TurnInQuestCoreAsync(IGameplayStore store,
        Guid characterId, string worldId, string questId, CancellationToken token)
    {
        if (!_quests.TryGetValue(questId, out var def)) return false;
        var player = await store.GetCharacterAsync(characterId, worldId, token).ConfigureAwait(false);
        if (player is null) return false;

        var quests = player.Quests.ToList();
        int idx = quests.FindIndex(q => q.QuestId == questId && q.Status == QuestStatus.ReadyToTurnIn);
        if (idx < 0) return false;

        quests[idx] = quests[idx] with { Status = QuestStatus.Completed };
        var inv = player.Inventory.ToList();
        if (!string.IsNullOrEmpty(def.RewardItemId) && def.RewardItemQuantity > 0)
            AddItem(inv, def.RewardItemId, def.RewardItemQuantity);

        int newXp = player.Xp + def.RewardXp;
        int newLevel = player.Level;
        int newMaxHp = player.MaxHp;
        int newHp = player.Hp;
        int newBaseAtk = player.BaseAttack;
        while (newXp >= XpRequiredForNextLevel(newLevel))
        {
            newXp -= XpRequiredForNextLevel(newLevel);
            newLevel++;
            newMaxHp += 20;
            newHp = newMaxHp;
            newBaseAtk += 3;
        }

        await store.SaveCharacterAsync(player with
        {
            Level = newLevel,
            Xp = newXp,
            Hp = newHp,
            MaxHp = newMaxHp,
            BaseAttack = newBaseAtk,
            Inventory = inv.ToArray(),
            Quests = quests.ToArray(),
            Revision = player.Revision + 1
        }, token).ConfigureAwait(false);
        return true;
    }

    private static CreatureState? RespawnIfDue(CreatureState creature, DateTime now) =>
        !creature.IsAlive && creature.RespawnAtUtc is DateTime due && now >= due
            ? creature with { Hp = creature.MaxHp, IsAlive = true, RespawnAtUtc = null, Revision = creature.Revision + 1 }
            : null;

    public Task<int> TickRespawnsAsync(string worldId, CancellationToken token) =>
        MutateAsync((store, ct) => TickRespawnsCoreAsync(store, worldId, ct), token);

    private async Task<int> TickRespawnsCoreAsync(IGameplayStore store,
        string worldId, CancellationToken token)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        var creatures = await store.ListCreaturesAsync(worldId, token).ConfigureAwait(false);
        int respawned = 0;
        foreach (var c in creatures)
        {
            if (RespawnIfDue(c, now) is { } revived)
            {
                await store.SaveCreatureAsync(revived, token).ConfigureAwait(false);
                respawned++;
            }
        }
        return respawned;
    }

    private void AddItem(List<InventoryStack> inventory, string itemId, int quantity)
    {
        int maxStack = _items.TryGetValue(itemId, out var def) ? def.MaxStack : 99;
        int idx = inventory.FindIndex(s => s.ItemId == itemId);
        if (idx >= 0)
            inventory[idx] = inventory[idx] with { Quantity = Math.Min(maxStack, inventory[idx].Quantity + quantity) };
        else
            inventory.Add(new InventoryStack(itemId, Math.Min(maxStack, quantity)));
    }

    private static double Distance3D(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double dz = z2 - z1;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static double DefaultDeterministicRoll(string creatureId, int index)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (char c in creatureId)
            {
                hash ^= c;
                hash *= 16777619u;
            }
            hash ^= (uint)(index * 397);
            return (hash & 0xFFFF) / 65535.0;
        }
    }

    public static GameplayEngine CreateDevelopmentDefault(IGameplayStore store, TimeProvider? clock = null)
    {
        ItemDefinition[] items =
        [
            new("blade_iron", "Iron Blade", ItemSlot.Weapon, attackBonus: 8),
            new("armor_hide", "Hide Armor", ItemSlot.Armor, defenseBonus: 4),
            new("herb_red", "Red Herb", ItemSlot.None, healAmount: 30, maxStack: 20),
            new("token_hunt", "Hunt Token", ItemSlot.None, maxStack: 99)
        ];

        QuestDefinition[] quests =
        [
            new("quest_clear_scouts", "Clear Frontier Creatures", "frontier_crawler", requiredKills: 2, rewardXp: 80, rewardItemId: "token_hunt", rewardItemQuantity: 3)
        ];

        var loot = new Dictionary<string, LootEntry[]>(StringComparer.Ordinal)
        {
            ["frontier_crawler"] =
            [
                new("blade_iron", 1, 1.0f),
                new("herb_red", 1, 1.0f)
            ]
        };

        return new GameplayEngine(store, items, quests, loot, clock);
    }
}
