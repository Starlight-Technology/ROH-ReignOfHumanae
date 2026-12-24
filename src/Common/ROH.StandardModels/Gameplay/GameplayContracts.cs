#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ROH.StandardModels.Gameplay
{
    public enum ItemSlot
    {
        None = 0,
        Weapon = 1,
        Armor = 2
    }

    public enum QuestStatus
    {
        NotStarted = 0,
        Active = 1,
        ReadyToTurnIn = 2,
        Completed = 3
    }

    public enum CombatResultStatus
    {
        Hit = 0,
        Defeated = 1,
        Replayed = 2,
        Denied = 3,
        Invalid = 4,
        OutOfRange = 5,
        Cooldown = 6,
        TargetDead = 7,
        ActorDead = 8,
        NotFound = 9
    }

    public sealed class ItemDefinition
    {
        public string ItemId { get; }
        public string Name { get; }
        public ItemSlot Slot { get; }
        public int AttackBonus { get; }
        public int DefenseBonus { get; }
        public int HealAmount { get; }
        public int MaxStack { get; }

        public ItemDefinition(string itemId, string name, ItemSlot slot, int attackBonus = 0, int defenseBonus = 0, int healAmount = 0, int maxStack = 1)
        {
            if (string.IsNullOrWhiteSpace(itemId)) throw new ArgumentException("Item ID is required.", nameof(itemId));
            ItemId = itemId;
            Name = name;
            Slot = slot;
            AttackBonus = attackBonus;
            DefenseBonus = defenseBonus;
            HealAmount = healAmount;
            MaxStack = Math.Max(1, maxStack);
        }
    }

    public sealed class LootEntry
    {
        public string ItemId { get; }
        public int Quantity { get; }
        public float DropChance { get; }

        public LootEntry(string itemId, int quantity, float dropChance)
        {
            if (string.IsNullOrWhiteSpace(itemId)) throw new ArgumentException("Item ID is required.", nameof(itemId));
            ItemId = itemId;
            Quantity = Math.Max(1, quantity);
            DropChance = dropChance < 0f ? 0f : (dropChance > 1f ? 1f : dropChance);
        }
    }

    public sealed class QuestDefinition
    {
        public string QuestId { get; }
        public string Title { get; }
        public string TargetCreatureType { get; }
        public int RequiredKills { get; }
        public int RewardXp { get; }
        public string? RewardItemId { get; }
        public int RewardItemQuantity { get; }

        public QuestDefinition(
            string questId,
            string title,
            string targetCreatureType,
            int requiredKills,
            int rewardXp,
            string? rewardItemId = null,
            int rewardItemQuantity = 0)
        {
            if (string.IsNullOrWhiteSpace(questId)) throw new ArgumentException("Quest ID is required.", nameof(questId));
            if (requiredKills < 1) throw new ArgumentOutOfRangeException(nameof(requiredKills));
            QuestId = questId;
            Title = title;
            TargetCreatureType = targetCreatureType;
            RequiredKills = requiredKills;
            RewardXp = Math.Max(0, rewardXp);
            RewardItemId = rewardItemId;
            RewardItemQuantity = Math.Max(0, rewardItemQuantity);
        }
    }

    public sealed class LootDrop
    {
        public string ItemId { get; }
        public int Quantity { get; }

        public LootDrop(string itemId, int quantity)
        {
            ItemId = itemId;
            Quantity = quantity;
        }
    }

    public sealed class CombatResult
    {
        public CombatResultStatus Status { get; }
        public int DamageDealt { get; }
        public int RemainingTargetHp { get; }
        public int XpAwarded { get; }
        public bool LeveledUp { get; }
        public int NewLevel { get; }
        public IReadOnlyList<LootDrop> Loot { get; }
        public string Reason { get; }

        public CombatResult(
            CombatResultStatus status,
            int damageDealt = 0,
            int remainingTargetHp = 0,
            int xpAwarded = 0,
            bool leveledUp = false,
            int newLevel = 1,
            IReadOnlyList<LootDrop>? loot = null,
            string reason = "")
        {
            Status = status;
            DamageDealt = damageDealt;
            RemainingTargetHp = remainingTargetHp;
            XpAwarded = xpAwarded;
            LeveledUp = leveledUp;
            NewLevel = newLevel;
            Loot = new ReadOnlyCollection<LootDrop>(loot != null ? new List<LootDrop>(loot) : new List<LootDrop>());
            Reason = reason;
        }
    }
}
