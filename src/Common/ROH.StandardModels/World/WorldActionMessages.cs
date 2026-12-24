#nullable enable
using MessagePack;

using ROH.StandardModels.Gameplay;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ROH.StandardModels.World
{
    // Opt-in development world-action wire protocol. The Gateway only handles
    // these events when the development world-action transport is explicitly enabled.
    public static class WorldActionEventTypes
    {
        public const string BuildingPreview = "World.BuildingPreview";
        public const string BuildingExecute = "World.BuildingExecute";
        public const string BuildingPreviewResult = "World.BuildingPreviewResult";
        public const string BuildingReceipt = "World.BuildingReceipt";

        public const string CombatAttack = "World.CombatAttack";
        public const string CombatResult = "World.CombatResult";
        public const string EquipItem = "World.EquipItem";
        public const string UseItem = "World.UseItem";
        public const string AcceptQuest = "World.AcceptQuest";
        public const string TurnInQuest = "World.TurnInQuest";
        public const string ActionStatus = "World.ActionStatus";
        public const string CharacterState = "World.CharacterState";
        public const string CharacterStateResult = "World.CharacterStateResult";

        public const string TerrainApply = "World.TerrainApply";
        public const string TerrainRollback = "World.TerrainRollback";
        public const string TerrainReceipt = "World.TerrainReceipt";

        public const string ArchitectPreview = "World.ArchitectPreview";
        public const string ArchitectApply = "World.ArchitectApply";
        public const string ArchitectRollback = "World.ArchitectRollback";
        public const string ArchitectPreviewResult = "World.ArchitectPreviewResult";
        public const string ArchitectApplyResult = "World.ArchitectApplyResult";
        public const string ArchitectRollbackResult = "World.ArchitectRollbackResult";
    }

    [MessagePackObject]
    public sealed class WorldBuildingPreview
    {
        [Key(0)] public bool Approved { get; }
        [Key(1)] public BuildingStatus Status { get; }
        [Key(2)] public string Reason { get; }
        [Key(3)] public float EstimatedSlopeDegrees { get; }
        [Key(4)] public IReadOnlyList<ResourceAmount> RequiredResources { get; }

        public WorldBuildingPreview(bool approved, BuildingStatus status, string reason = "",
            float estimatedSlopeDegrees = 0f, IReadOnlyList<ResourceAmount>? requiredResources = null)
        {
            Approved = approved;
            Status = status;
            Reason = reason ?? string.Empty;
            EstimatedSlopeDegrees = estimatedSlopeDegrees;
            RequiredResources = new ReadOnlyCollection<ResourceAmount>(
                requiredResources != null ? new List<ResourceAmount>(requiredResources) : new List<ResourceAmount>());
        }
    }

    [MessagePackObject]
    public sealed class WorldBuildingReceipt
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public BuildingStatus Status { get; }
        [Key(2)] public long? Revision { get; }
        [Key(3)] public string? StructureId { get; }
        [Key(4)] public string Reason { get; }
        [Key(5)] public IReadOnlyList<ResourceAmount> ChargedResources { get; }

        public WorldBuildingReceipt(Guid mutationId, BuildingStatus status, long? revision = null,
            string? structureId = null, string reason = "", IReadOnlyList<ResourceAmount>? chargedResources = null)
        {
            MutationId = mutationId;
            Status = status;
            Revision = revision;
            StructureId = structureId;
            Reason = reason ?? string.Empty;
            ChargedResources = new ReadOnlyCollection<ResourceAmount>(
                chargedResources != null ? new List<ResourceAmount>(chargedResources) : new List<ResourceAmount>());
        }
    }

    [MessagePackObject]
    public sealed class WorldAttackRequest
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public string CreatureId { get; }

        public WorldAttackRequest(Guid mutationId, string creatureId)
        {
            MutationId = mutationId;
            CreatureId = creatureId ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldItemRequest
    {
        [Key(0)] public string ItemId { get; }

        public WorldItemRequest(string itemId)
        {
            ItemId = itemId ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldQuestRequest
    {
        [Key(0)] public string QuestId { get; }

        public WorldQuestRequest(string questId)
        {
            QuestId = questId ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldLootDrop
    {
        [Key(0)] public string ItemId { get; }
        [Key(1)] public int Quantity { get; }

        public WorldLootDrop(string itemId, int quantity)
        {
            ItemId = itemId ?? string.Empty;
            Quantity = quantity;
        }
    }

    [MessagePackObject]
    public sealed class WorldCombatResult
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public CombatResultStatus Status { get; }
        [Key(2)] public int DamageDealt { get; }
        [Key(3)] public int RemainingTargetHp { get; }
        [Key(4)] public int XpAwarded { get; }
        [Key(5)] public bool LeveledUp { get; }
        [Key(6)] public int NewLevel { get; }
        [Key(7)] public IReadOnlyList<WorldLootDrop> Loot { get; }
        [Key(8)] public string Reason { get; }

        public WorldCombatResult(Guid mutationId, CombatResultStatus status, int damageDealt = 0,
            int remainingTargetHp = 0, int xpAwarded = 0, bool leveledUp = false, int newLevel = 0,
            IReadOnlyList<WorldLootDrop>? loot = null, string reason = "")
        {
            MutationId = mutationId;
            Status = status;
            DamageDealt = damageDealt;
            RemainingTargetHp = remainingTargetHp;
            XpAwarded = xpAwarded;
            LeveledUp = leveledUp;
            NewLevel = newLevel;
            Loot = new ReadOnlyCollection<WorldLootDrop>(
                loot != null ? new List<WorldLootDrop>(loot) : new List<WorldLootDrop>());
            Reason = reason ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldActionStatus
    {
        [Key(0)] public string Action { get; }
        [Key(1)] public bool Success { get; }
        [Key(2)] public string Reason { get; }

        public WorldActionStatus(string action, bool success, string reason = "")
        {
            Action = action ?? string.Empty;
            Success = success;
            Reason = reason ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldInventoryStack
    {
        [Key(0)] public string ItemId { get; }
        [Key(1)] public int Quantity { get; }

        public WorldInventoryStack(string itemId, int quantity)
        {
            ItemId = itemId ?? string.Empty;
            Quantity = quantity;
        }
    }

    [MessagePackObject]
    public sealed class WorldQuestProgress
    {
        [Key(0)] public string QuestId { get; }
        [Key(1)] public QuestStatus Status { get; }
        [Key(2)] public int Kills { get; }

        public WorldQuestProgress(string questId, QuestStatus status, int kills)
        {
            QuestId = questId ?? string.Empty;
            Status = status;
            Kills = kills;
        }
    }

    [MessagePackObject]
    public sealed class WorldCharacterState
    {
        [Key(0)] public Guid CharacterId { get; }
        [Key(1)] public string WorldId { get; }
        [Key(2)] public int Level { get; }
        [Key(3)] public int Xp { get; }
        [Key(4)] public int Hp { get; }
        [Key(5)] public int MaxHp { get; }
        [Key(6)] public int BaseAttack { get; }
        [Key(7)] public int BaseDefense { get; }
        [Key(8)] public int EffectiveAttack { get; }
        [Key(9)] public int EffectiveDefense { get; }
        [Key(10)] public string? EquippedWeaponId { get; }
        [Key(11)] public string? EquippedArmorId { get; }
        [Key(12)] public IReadOnlyList<WorldInventoryStack> Inventory { get; }
        [Key(13)] public IReadOnlyList<WorldQuestProgress> Quests { get; }

        public WorldCharacterState(Guid characterId, string worldId, int level, int xp, int hp, int maxHp,
            int baseAttack, int baseDefense, int effectiveAttack, int effectiveDefense,
            string? equippedWeaponId, string? equippedArmorId,
            IReadOnlyList<WorldInventoryStack>? inventory = null,
            IReadOnlyList<WorldQuestProgress>? quests = null)
        {
            CharacterId = characterId;
            WorldId = worldId ?? string.Empty;
            Level = level;
            Xp = xp;
            Hp = hp;
            MaxHp = maxHp;
            BaseAttack = baseAttack;
            BaseDefense = baseDefense;
            EffectiveAttack = effectiveAttack;
            EffectiveDefense = effectiveDefense;
            EquippedWeaponId = equippedWeaponId;
            EquippedArmorId = equippedArmorId;
            Inventory = new ReadOnlyCollection<WorldInventoryStack>(
                inventory != null ? new List<WorldInventoryStack>(inventory) : new List<WorldInventoryStack>());
            Quests = new ReadOnlyCollection<WorldQuestProgress>(
                quests != null ? new List<WorldQuestProgress>(quests) : new List<WorldQuestProgress>());
        }
    }

    [MessagePackObject]
    public sealed class WorldCharacterStateResult
    {
        [Key(0)] public bool Success { get; }
        [Key(1)] public string Reason { get; }
        [Key(2)] public WorldCharacterState? State { get; }

        public WorldCharacterStateResult(bool success, string reason = "", WorldCharacterState? state = null)
        {
            Success = success;
            Reason = reason ?? string.Empty;
            State = state;
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainHeightArea
    {
        [Key(0)] public int XOrigin { get; }
        [Key(1)] public int ZOrigin { get; }
        [Key(2)] public int Width { get; }
        [Key(3)] public int Height { get; }
        [Key(4)] public float[] Values { get; }

        public WorldTerrainHeightArea(int xOrigin, int zOrigin, int width, int height, float[] values)
        {
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = values ?? Array.Empty<float>();
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainPaintArea
    {
        [Key(0)] public int Layer { get; }
        [Key(1)] public int XOrigin { get; }
        [Key(2)] public int ZOrigin { get; }
        [Key(3)] public int Width { get; }
        [Key(4)] public int Height { get; }
        [Key(5)] public byte[] Values { get; }

        public WorldTerrainPaintArea(int layer, int xOrigin, int zOrigin, int width, int height, byte[] values)
        {
            Layer = layer;
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = values ?? Array.Empty<byte>();
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainHoleArea
    {
        [Key(0)] public int XOrigin { get; }
        [Key(1)] public int ZOrigin { get; }
        [Key(2)] public int Width { get; }
        [Key(3)] public int Height { get; }
        [Key(4)] public byte[] Values { get; }

        public WorldTerrainHoleArea(int xOrigin, int zOrigin, int width, int height, byte[] values)
        {
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = values ?? Array.Empty<byte>();
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainDetailArea
    {
        [Key(0)] public int Layer { get; }
        [Key(1)] public int XOrigin { get; }
        [Key(2)] public int ZOrigin { get; }
        [Key(3)] public int Width { get; }
        [Key(4)] public int Height { get; }
        [Key(5)] public byte[] Values { get; }

        public WorldTerrainDetailArea(int layer, int xOrigin, int zOrigin, int width, int height, byte[] values)
        {
            Layer = layer;
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = values ?? Array.Empty<byte>();
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainPatchRequest
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public long ExpectedRevision { get; }
        [Key(2)] public WorldTerrainHeightArea[] Heights { get; }
        [Key(3)] public WorldTerrainPaintArea[] Paint { get; }
        [Key(4)] public WorldTerrainHoleArea[] Holes { get; }
        [Key(5)] public WorldTerrainDetailArea[] Details { get; }

        public WorldTerrainPatchRequest(Guid mutationId, long expectedRevision,
            WorldTerrainHeightArea[]? heights, WorldTerrainPaintArea[]? paint,
            WorldTerrainHoleArea[]? holes, WorldTerrainDetailArea[]? details)
        {
            MutationId = mutationId;
            ExpectedRevision = expectedRevision;
            Heights = heights ?? Array.Empty<WorldTerrainHeightArea>();
            Paint = paint ?? Array.Empty<WorldTerrainPaintArea>();
            Holes = holes ?? Array.Empty<WorldTerrainHoleArea>();
            Details = details ?? Array.Empty<WorldTerrainDetailArea>();
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainRollbackRequest
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public long ExpectedRevision { get; }
        [Key(2)] public long TargetRevision { get; }

        public WorldTerrainRollbackRequest(Guid mutationId, long expectedRevision, long targetRevision)
        {
            MutationId = mutationId;
            ExpectedRevision = expectedRevision;
            TargetRevision = targetRevision;
        }
    }

    [MessagePackObject]
    public sealed class WorldTerrainReceipt
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public TerrainPatchStatus Status { get; }
        [Key(2)] public long Revision { get; }

        public WorldTerrainReceipt(Guid mutationId, TerrainPatchStatus status, long revision)
        {
            MutationId = mutationId;
            Status = status;
            Revision = revision;
        }
    }

    [MessagePackObject]
    public sealed class WorldArchitectRequest
    {
        [Key(0)] public string PlanId { get; }
        [Key(1)] public int Culture { get; }
        [Key(2)] public int Seed { get; }
        [Key(3)] public int ChunkX { get; }
        [Key(4)] public int ChunkZ { get; }
        [Key(5)] public double CenterLocalX { get; }
        [Key(6)] public double CenterLocalZ { get; }
        [Key(7)] public int TargetBuildingCount { get; }
        [Key(8)] public bool IncludePerimeterWalls { get; }
        [Key(9)] public bool IncludeLandmark { get; }
        [Key(10)] public int Mode { get; }
        [Key(11)] public bool HumanApprovalGranted { get; }

        public WorldArchitectRequest(string planId, int culture, int seed, int chunkX, int chunkZ,
            double centerLocalX, double centerLocalZ, int targetBuildingCount,
            bool includePerimeterWalls, bool includeLandmark, int mode, bool humanApprovalGranted)
        {
            PlanId = planId ?? string.Empty;
            Culture = culture;
            Seed = seed;
            ChunkX = chunkX;
            ChunkZ = chunkZ;
            CenterLocalX = centerLocalX;
            CenterLocalZ = centerLocalZ;
            TargetBuildingCount = targetBuildingCount;
            IncludePerimeterWalls = includePerimeterWalls;
            IncludeLandmark = includeLandmark;
            Mode = mode;
            HumanApprovalGranted = humanApprovalGranted;
        }
    }

    [MessagePackObject]
    public sealed class WorldArchitectRollbackRequest
    {
        [Key(0)] public string PlanId { get; }

        public WorldArchitectRollbackRequest(string planId)
        {
            PlanId = planId ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldArchitectStepOutcome
    {
        [Key(0)] public int StepIndex { get; }
        [Key(1)] public string PrefabId { get; }
        [Key(2)] public BuildingStatus Status { get; }
        [Key(3)] public string? StructureId { get; }
        [Key(4)] public string Reason { get; }

        public WorldArchitectStepOutcome(int stepIndex, string prefabId, BuildingStatus status,
            string? structureId, string reason)
        {
            StepIndex = stepIndex;
            PrefabId = prefabId ?? string.Empty;
            Status = status;
            StructureId = structureId;
            Reason = reason ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldArchitectPreviewResult
    {
        [Key(0)] public string PlanId { get; }
        [Key(1)] public bool Approved { get; }
        [Key(2)] public bool KillSwitchActive { get; }
        [Key(3)] public bool RequiresHumanApproval { get; }
        [Key(4)] public int AcceptedCount { get; }
        [Key(5)] public int RejectedCount { get; }
        [Key(6)] public IReadOnlyList<WorldArchitectStepOutcome> Steps { get; }
        [Key(7)] public IReadOnlyList<ResourceAmount> TotalCost { get; }
        [Key(8)] public string Reason { get; }

        public WorldArchitectPreviewResult(string planId, bool approved, bool killSwitchActive,
            bool requiresHumanApproval, int acceptedCount, int rejectedCount,
            IReadOnlyList<WorldArchitectStepOutcome>? steps = null,
            IReadOnlyList<ResourceAmount>? totalCost = null, string reason = "")
        {
            PlanId = planId ?? string.Empty;
            Approved = approved;
            KillSwitchActive = killSwitchActive;
            RequiresHumanApproval = requiresHumanApproval;
            AcceptedCount = acceptedCount;
            RejectedCount = rejectedCount;
            Steps = new ReadOnlyCollection<WorldArchitectStepOutcome>(
                steps != null ? new List<WorldArchitectStepOutcome>(steps) : new List<WorldArchitectStepOutcome>());
            TotalCost = new ReadOnlyCollection<ResourceAmount>(
                totalCost != null ? new List<ResourceAmount>(totalCost) : new List<ResourceAmount>());
            Reason = reason ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldArchitectApplyResult
    {
        [Key(0)] public string PlanId { get; }
        [Key(1)] public bool KillSwitchActive { get; }
        [Key(2)] public bool BlockedForApproval { get; }
        [Key(3)] public int AppliedCount { get; }
        [Key(4)] public int ReplayedCount { get; }
        [Key(5)] public int RejectedCount { get; }
        [Key(6)] public IReadOnlyList<WorldArchitectStepOutcome> Steps { get; }
        [Key(7)] public IReadOnlyList<string> CreatedStructureIds { get; }
        [Key(8)] public string Reason { get; }

        public WorldArchitectApplyResult(string planId, bool killSwitchActive, bool blockedForApproval,
            int appliedCount, int replayedCount, int rejectedCount,
            IReadOnlyList<WorldArchitectStepOutcome>? steps = null,
            IReadOnlyList<string>? createdStructureIds = null, string reason = "")
        {
            PlanId = planId ?? string.Empty;
            KillSwitchActive = killSwitchActive;
            BlockedForApproval = blockedForApproval;
            AppliedCount = appliedCount;
            ReplayedCount = replayedCount;
            RejectedCount = rejectedCount;
            Steps = new ReadOnlyCollection<WorldArchitectStepOutcome>(
                steps != null ? new List<WorldArchitectStepOutcome>(steps) : new List<WorldArchitectStepOutcome>());
            CreatedStructureIds = new ReadOnlyCollection<string>(
                createdStructureIds != null ? new List<string>(createdStructureIds) : new List<string>());
            Reason = reason ?? string.Empty;
        }
    }

    [MessagePackObject]
    public sealed class WorldArchitectRollbackResult
    {
        [Key(0)] public string PlanId { get; }
        [Key(1)] public int RemovedCount { get; }
        [Key(2)] public string Reason { get; }

        public WorldArchitectRollbackResult(string planId, int removedCount, string reason = "")
        {
            PlanId = planId ?? string.Empty;
            RemovedCount = removedCount;
            Reason = reason ?? string.Empty;
        }
    }
}
