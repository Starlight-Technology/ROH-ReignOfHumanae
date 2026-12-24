#nullable enable
using MessagePack;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ROH.StandardModels.World
{
    public enum BuildingActorRole
    {
        Player = 0,
        NpcArchitect = 1,
        Admin = 2
    }

    public enum BuildingCommandType
    {
        Place = 0,
        Remove = 1,
        Repair = 2,
        Upgrade = 3
    }

    public enum BuildingStatus
    {
        Applied = 0,
        Replayed = 1,
        PreviewApproved = 2,
        Denied = 3,
        Invalid = 4,
        NotOwner = 5,
        ProtectedZone = 6,
        InsufficientResources = 7,
        OutOfRange = 8,
        SlopeTooSteep = 9,
        Occupied = 10,
        OutOfBounds = 11,
        Conflict = 12,
        MutationIdReused = 13,
        NotFound = 14,
        Throttled = 15,
        Incompatible = 16,
        LimitReached = 17
    }

    [MessagePackObject]
    public sealed class ResourceAmount
    {
        [Key(0)] public string ResourceId { get; }
        [Key(1)] public long Amount { get; }

        public ResourceAmount(string resourceId, long amount)
        {
            if (string.IsNullOrWhiteSpace(resourceId) || resourceId.Length > 32)
                throw new ArgumentException("Invalid resource ID.", nameof(resourceId));
            if (amount < 0)
                throw new ArgumentOutOfRangeException(nameof(amount));
            ResourceId = resourceId;
            Amount = amount;
        }
    }

    public sealed class BuildingBlueprint
    {
        public string PrefabId { get; }
        public string Category { get; }
        public int MaxHealth { get; }
        public float MaxSlopeDegrees { get; }
        public float MaxInteractDistanceMeters { get; }
        public bool IsModular { get; }
        public IReadOnlyList<ResourceAmount> BuildCost { get; }
        public string? UpgradeToPrefabId { get; }
        public IReadOnlyList<ResourceAmount> UpgradeCost { get; }
        public IReadOnlyList<ResourceAmount> RepairCost { get; }
        public float RefundRatioOnRemove { get; }

        public BuildingBlueprint(
            string prefabId,
            string category,
            int maxHealth,
            float maxSlopeDegrees,
            float maxInteractDistanceMeters,
            bool isModular,
            IReadOnlyList<ResourceAmount>? buildCost = null,
            string? upgradeToPrefabId = null,
            IReadOnlyList<ResourceAmount>? upgradeCost = null,
            IReadOnlyList<ResourceAmount>? repairCost = null,
            float refundRatioOnRemove = 0.5f)
        {
            if (string.IsNullOrWhiteSpace(prefabId))
                throw new ArgumentException("Prefab ID is required.", nameof(prefabId));
            if (maxHealth <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxHealth));
            if (maxSlopeDegrees <= 0f || maxSlopeDegrees > 89f)
                throw new ArgumentOutOfRangeException(nameof(maxSlopeDegrees));
            if (maxInteractDistanceMeters <= 0f)
                throw new ArgumentOutOfRangeException(nameof(maxInteractDistanceMeters));

            PrefabId = prefabId;
            Category = string.IsNullOrWhiteSpace(category) ? "structure" : category;
            MaxHealth = maxHealth;
            MaxSlopeDegrees = maxSlopeDegrees;
            MaxInteractDistanceMeters = maxInteractDistanceMeters;
            IsModular = isModular;
            BuildCost = new ReadOnlyCollection<ResourceAmount>(buildCost != null ? new List<ResourceAmount>(buildCost) : new List<ResourceAmount>());
            UpgradeToPrefabId = upgradeToPrefabId;
            UpgradeCost = new ReadOnlyCollection<ResourceAmount>(upgradeCost != null ? new List<ResourceAmount>(upgradeCost) : new List<ResourceAmount>());
            RepairCost = new ReadOnlyCollection<ResourceAmount>(repairCost != null ? new List<ResourceAmount>(repairCost) : new List<ResourceAmount>());
            RefundRatioOnRemove = refundRatioOnRemove < 0f ? 0f : (refundRatioOnRemove > 1f ? 1f : refundRatioOnRemove);
        }
    }

    [MessagePackObject]
    public sealed class BuildingCommand
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public BuildingCommandType Type { get; }
        [Key(2)] public long ExpectedRevision { get; }
        [Key(3)] public string? PrefabId { get; }
        [Key(4)] public string? TargetStructureId { get; }
        [Key(5)] public int ChunkX { get; }
        [Key(6)] public int ChunkZ { get; }
        [Key(7)] public double LocalX { get; }
        [Key(8)] public double Y { get; }
        [Key(9)] public double LocalZ { get; }
        [Key(10)] public float RotationDegrees { get; }

        public BuildingCommand(
            Guid mutationId,
            BuildingCommandType type,
            long expectedRevision,
            string? prefabId,
            string? targetStructureId,
            int chunkX,
            int chunkZ,
            double localX,
            double y,
            double localZ,
            float rotationDegrees)
        {
            MutationId = mutationId;
            Type = type;
            ExpectedRevision = expectedRevision;
            PrefabId = prefabId;
            TargetStructureId = targetStructureId;
            ChunkX = chunkX;
            ChunkZ = chunkZ;
            LocalX = localX;
            Y = y;
            LocalZ = localZ;
            RotationDegrees = rotationDegrees;
        }
    }

    [MessagePackObject]
    public sealed class BuildingReceipt
    {
        [Key(0)] public BuildingStatus Status { get; }
        [Key(1)] public long? Revision { get; }
        [Key(2)] public string? StructureId { get; }
        [Key(3)] public string Reason { get; }
        [Key(4)] public IReadOnlyList<ResourceAmount> ChargedResources { get; }

        public BuildingReceipt(
            BuildingStatus status,
            long? revision = null,
            string? structureId = null,
            string reason = "",
            IReadOnlyList<ResourceAmount>? chargedResources = null)
        {
            Status = status;
            Revision = revision;
            StructureId = structureId;
            Reason = reason ?? string.Empty;
            ChargedResources = new ReadOnlyCollection<ResourceAmount>(
                chargedResources != null ? new List<ResourceAmount>(chargedResources) : new List<ResourceAmount>());
        }
    }

    public sealed class BuildingPreviewResult
    {
        public bool Approved { get; }
        public BuildingStatus Status { get; }
        public string Reason { get; }
        public float EstimatedSlopeDegrees { get; }
        public IReadOnlyList<ResourceAmount> RequiredResources { get; }

        public BuildingPreviewResult(
            bool approved,
            BuildingStatus status,
            string reason,
            float estimatedSlopeDegrees,
            IReadOnlyList<ResourceAmount>? requiredResources = null)
        {
            Approved = approved;
            Status = status;
            Reason = reason;
            EstimatedSlopeDegrees = estimatedSlopeDegrees;
            RequiredResources = new ReadOnlyCollection<ResourceAmount>(
                requiredResources != null ? new List<ResourceAmount>(requiredResources) : new List<ResourceAmount>());
        }
    }
}
