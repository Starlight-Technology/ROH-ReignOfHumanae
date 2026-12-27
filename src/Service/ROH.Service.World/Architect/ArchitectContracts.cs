using ROH.StandardModels.World;

namespace ROH.Service.World.Architect;

public enum ArchitectCulture
{
    Demon = 0,
    Elven = 1,
    Dwarven = 2,
    Human = 3
}

public enum ArchitectMode
{
    Development = 0,
    LiveWorld = 1
}

public sealed record ArchitectProfile(
    ArchitectCulture Culture,
    string ProfileId,
    string PrimaryBuildingPrefabId,
    string WallPrefabId,
    string LandmarkPrefabId,
    string AccentPrefabId,
    double SpacingMeters,
    int MaxOperationsPerPlan,
    int ApprovalThreshold,
    float MaxSlopeDegrees)
{
    public static ArchitectProfile DemonDefault() => new(
        ArchitectCulture.Demon,
        "demon-frontier-default",
        PrimaryBuildingPrefabId: "house_basic",
        WallPrefabId: "wall_modular",
        LandmarkPrefabId: "brazier_obsidian",
        AccentPrefabId: "tower_watch",
        SpacingMeters: 16.0,
        MaxOperationsPerPlan: 24,
        ApprovalThreshold: 8,
        MaxSlopeDegrees: 22f);

    public static ArchitectProfile ElvenDefault() => new(
        ArchitectCulture.Elven,
        "elven-grove-default",
        PrimaryBuildingPrefabId: "house_basic",
        WallPrefabId: "wall_modular",
        LandmarkPrefabId: "shrine_stone",
        AccentPrefabId: "shrine_stone",
        SpacingMeters: 20.0,
        MaxOperationsPerPlan: 20,
        ApprovalThreshold: 8,
        MaxSlopeDegrees: 20f);

    public static ArchitectProfile DwarvenDefault() => new(
        ArchitectCulture.Dwarven,
        "dwarven-delve-default",
        PrimaryBuildingPrefabId: "house_basic",
        WallPrefabId: "wall_modular",
        LandmarkPrefabId: "forge_anvil",
        AccentPrefabId: "tower_watch",
        SpacingMeters: 14.0,
        MaxOperationsPerPlan: 28,
        ApprovalThreshold: 10,
        MaxSlopeDegrees: 24f);

    public static ArchitectProfile HumanDefault() => new(
        ArchitectCulture.Human,
        "human-hamlet-default",
        PrimaryBuildingPrefabId: "house_basic",
        WallPrefabId: "wall_modular",
        LandmarkPrefabId: "gate_modular",
        AccentPrefabId: "tower_watch",
        SpacingMeters: 16.0,
        MaxOperationsPerPlan: 24,
        ApprovalThreshold: 8,
        MaxSlopeDegrees: 18f);
}

public sealed record ArchitectObjective(
    string PlanId,
    int Seed,
    string WorldId,
    int ChunkX,
    int ChunkZ,
    double CenterLocalX,
    double CenterLocalZ,
    int TargetBuildingCount,
    bool IncludePerimeterWalls,
    bool IncludeLandmark,
    bool IncludeTerrainWorks = false);

public enum ArchitectTerrainEditKind
{
    GradePad = 0,
    PaintSurface = 1,
    CarveOpening = 2,
    Road = 3
}

// Semantic terrain edit expressed in local chunk meters. The executor maps it
// onto the configured terrain tile grid before validation and persistence.
public sealed record ArchitectTerrainEdit(
    ArchitectTerrainEditKind Kind,
    double LocalX,
    double LocalZ,
    double SizeX,
    double SizeZ,
    float Height = 0f,
    int Layer = 0,
    byte Value = 0);

public sealed record ArchitectPlanStep(
    int StepIndex,
    Guid MutationId,
    BuildingCommandType CommandType,
    string PrefabId,
    int ChunkX,
    int ChunkZ,
    double LocalX,
    double Y,
    double LocalZ,
    float RotationDegrees,
    string Rationale)
{
    public ArchitectTerrainEdit? Terrain { get; init; }
    public bool IsTerrain => Terrain is not null;
}

public sealed record ArchitectPlan(
    string PlanId,
    Guid ArchitectId,
    ArchitectCulture Culture,
    int Seed,
    string Provider,
    IReadOnlyList<ArchitectPlanStep> Steps,
    DateTime GeneratedUtc);

public sealed record ArchitectStepOutcome(
    int StepIndex,
    string PrefabId,
    BuildingStatus Status,
    string? StructureId,
    string Reason);

public sealed record ArchitectPreviewReport(
    string PlanId,
    bool Approved,
    bool KillSwitchActive,
    bool RequiresHumanApproval,
    int AcceptedCount,
    int RejectedCount,
    IReadOnlyList<ArchitectStepOutcome> Steps,
    IReadOnlyList<ResourceAmount> TotalCost);

public sealed record ArchitectApplyReport(
    string PlanId,
    bool KillSwitchActive,
    bool BlockedForApproval,
    int AppliedCount,
    int ReplayedCount,
    int RejectedCount,
    IReadOnlyList<ArchitectStepOutcome> Steps,
    IReadOnlyList<string> CreatedStructureIds);

public sealed record ArchitectRollbackReport(
    int RemovedStructures,
    int RolledBackTerrainSteps,
    int BlockedTerrainSteps);

public interface IArchitectPlanner
{
    string ProviderName { get; }
    Task<ArchitectPlan> PlanAsync(Guid architectId, ArchitectProfile profile, ArchitectObjective objective, CancellationToken token);
}
