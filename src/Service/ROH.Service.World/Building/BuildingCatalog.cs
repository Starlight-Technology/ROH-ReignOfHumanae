using ROH.StandardModels.World;

namespace ROH.Service.World.Building;

public sealed record BuildingActor(
    Guid ActorId,
    string WorldId,
    BuildingActorRole Role,
    double PositionX,
    double PositionY,
    double PositionZ);

public sealed record LandClaim(
    string ClaimId,
    string WorldId,
    int BaseVersion,
    Guid OwnerId,
    BuildingActorRole OwnerRole,
    double MinX,
    double MinZ,
    double MaxX,
    double MaxZ,
    bool IsProtected,
    int MaxStructures,
    string[] AllowedBuilders)
{
    public bool Contains(double worldX, double worldZ) =>
        worldX >= MinX && worldX <= MaxX && worldZ >= MinZ && worldZ <= MaxZ;

    public bool CanBuild(BuildingActor actor)
    {
        if (actor.ActorId == Guid.Empty || actor.WorldId != WorldId)
            return false;
        if (actor.Role == BuildingActorRole.Admin)
            return true;
        // NPC territory authority must never silently override player property.
        if (actor.Role == BuildingActorRole.NpcArchitect && OwnerRole == BuildingActorRole.Player)
            return false;
        if (IsProtected && actor.ActorId != OwnerId)
            return false;
        return actor.ActorId == OwnerId || AllowedBuilders.Contains(actor.ActorId.ToString("D"), StringComparer.Ordinal);
    }
}

public sealed record ArchitectPlacement(string PlanId, int StepIndex);

public sealed record PlacedStructure(
    string StructureId,
    string WorldId,
    int BaseVersion,
    string ClaimId,
    string PrefabId,
    Guid OwnerId,
    BuildingActorRole OwnerRole,
    int ChunkX,
    int ChunkZ,
    double LocalX,
    double Y,
    double LocalZ,
    float RotationDegrees,
    int Health,
    int MaxHealth,
    int Tier,
    long Revision,
    bool IsRemoved,
    DateTime UpdatedUtc)
{
    public ArchitectPlacement? ArchitectPlacement { get; init; }
}

public sealed class BuildingCatalog
{
    private readonly Dictionary<string, BuildingBlueprint> _blueprints = new(StringComparer.Ordinal);

    public PrefabCatalog Prefabs { get; }

    public BuildingCatalog(PrefabCatalog prefabs, IEnumerable<BuildingBlueprint> blueprints)
    {
        Prefabs = prefabs ?? throw new ArgumentNullException(nameof(prefabs));
        foreach (var bp in blueprints)
        {
            if (bp is null)
                throw new ArgumentException("Null blueprint.", nameof(blueprints));
            if (!prefabs.Entries.Any(e => e.Id == bp.PrefabId))
                throw new ArgumentException($"Blueprint '{bp.PrefabId}' is not present in the approved PrefabCatalog.", nameof(blueprints));
            if (!_blueprints.TryAdd(bp.PrefabId, bp))
                throw new ArgumentException($"Duplicate blueprint '{bp.PrefabId}'.", nameof(blueprints));
        }

        // Validate upgrade references
        foreach (var bp in _blueprints.Values)
        {
            if (bp.UpgradeToPrefabId is not null && !_blueprints.ContainsKey(bp.UpgradeToPrefabId))
                throw new ArgumentException($"Upgrade target '{bp.UpgradeToPrefabId}' for '{bp.PrefabId}' is not in the catalog.");
        }
    }

    public bool TryGetBlueprint(string prefabId, out BuildingBlueprint blueprint) =>
        _blueprints.TryGetValue(prefabId, out blueprint!);

    public IReadOnlyCollection<BuildingBlueprint> All => _blueprints.Values;

    public static BuildingCatalog CreateDevelopmentDefault(int version = 1)
    {
        var prefabs = new PrefabCatalog(version,
        [
            new PrefabDefinition("house_basic", 8f, 5f, 8f),
            new PrefabDefinition("house_tier2", 8f, 7f, 8f),
            new PrefabDefinition("wall_modular", 4f, 3f, 1f),
            new PrefabDefinition("gate_modular", 4f, 4f, 1f),
            new PrefabDefinition("tower_watch", 5f, 10f, 5f),
            new PrefabDefinition("brazier_obsidian", 2f, 2.5f, 2f),
            new PrefabDefinition("shrine_stone", 4f, 4f, 4f),
            new PrefabDefinition("forge_anvil", 4f, 3f, 3f)
        ]);

        BuildingBlueprint[] blueprints =
        [
            new("house_basic", "house", maxHealth: 200, maxSlopeDegrees: 18f, maxInteractDistanceMeters: 24f, isModular: false,
                buildCost: [new("wood", 20), new("stone", 10)],
                upgradeToPrefabId: "house_tier2",
                upgradeCost: [new("wood", 15), new("stone", 25)],
                repairCost: [new("wood", 5)]),
            new("house_tier2", "house", maxHealth: 400, maxSlopeDegrees: 18f, maxInteractDistanceMeters: 24f, isModular: false,
                buildCost: [new("wood", 35), new("stone", 35)],
                repairCost: [new("stone", 8)]),
            new("wall_modular", "wall", maxHealth: 150, maxSlopeDegrees: 24f, maxInteractDistanceMeters: 20f, isModular: true,
                buildCost: [new("wood", 4), new("stone", 6)],
                repairCost: [new("stone", 2)]),
            new("gate_modular", "gate", maxHealth: 180, maxSlopeDegrees: 20f, maxInteractDistanceMeters: 20f, isModular: true,
                buildCost: [new("wood", 8), new("stone", 6)],
                repairCost: [new("wood", 3)]),
            new("tower_watch", "tower", maxHealth: 350, maxSlopeDegrees: 16f, maxInteractDistanceMeters: 24f, isModular: false,
                buildCost: [new("wood", 12), new("stone", 30)],
                repairCost: [new("stone", 6)]),
            new("brazier_obsidian", "prop", maxHealth: 80, maxSlopeDegrees: 25f, maxInteractDistanceMeters: 20f, isModular: true,
                buildCost: [new("stone", 5)],
                repairCost: [new("stone", 1)]),
            new("shrine_stone", "shrine", maxHealth: 250, maxSlopeDegrees: 15f, maxInteractDistanceMeters: 24f, isModular: false,
                buildCost: [new("stone", 20)],
                repairCost: [new("stone", 4)]),
            new("forge_anvil", "crafting", maxHealth: 220, maxSlopeDegrees: 15f, maxInteractDistanceMeters: 24f, isModular: false,
                buildCost: [new("stone", 18), new("wood", 6)],
                repairCost: [new("stone", 4)])
        ];

        return new BuildingCatalog(prefabs, blueprints);
    }
}
