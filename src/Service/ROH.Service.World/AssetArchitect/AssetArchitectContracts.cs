using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

public enum AssetValidationStatus
{
    Unvalidated = 0,
    Passed = 1,
    Failed = 2,
    NeedsReview = 3
}

public enum AssetPublicationStatus
{
    Draft = 0,
    PendingReview = 1,
    Approved = 2,
    Rejected = 3,
    Published = 4,
    Deprecated = 5
}

public enum AssetSourceKind
{
    ExistingUnityAsset = 0,
    Procedural = 1,
    Adapted = 2,
    ModularComposite = 3,
    Blender = 4,
    ExternalProvider = 5,
    Placeholder = 6
}

public enum AssetResolutionStrategy
{
    CatalogExact = 0,
    CatalogAlternative = 1,
    AdaptExisting = 2,
    CombineModular = 3,
    ProceduralGeneration = 4,
    BlenderGeneration = 5,
    ExternalProvider = 6,
    LicensedExternalSearch = 7,
    PendingPlaceholder = 8
}

public enum AssetRequestStatus
{
    Pending = 0,
    Resolving = 1,
    AwaitingValidation = 2,
    AwaitingReview = 3,
    Approved = 4,
    Rejected = 5,
    Published = 6,
    Failed = 7,
    PlaceholderPending = 8
}

public enum AssetRequestEventType
{
    Created = 0,
    Resolving = 1,
    ResolutionSelected = 2,
    Generated = 3,
    Validated = 4,
    ValidationFailed = 5,
    ApprovalRequested = 6,
    Approved = 7,
    Rejected = 8,
    RegenerationRequested = 9,
    Published = 10,
    PlaceholderPending = 11,
    Failed = 12
}

public enum AssetArchitectRequesterRole
{
    TerritorialArchitect = 0,
    Developer = 1
}

public sealed record AssetDimension(float Width, float Height, float Depth)
{
    public bool IsValid => float.IsFinite(Width) && float.IsFinite(Height) && float.IsFinite(Depth) &&
                           Width > 0 && Height > 0 && Depth > 0;
}

public sealed record AssetMaterialRef(
    string Name,
    string Shader,
    string BaseColorHex,
    float Metallic,
    float Smoothness,
    string EmissionColorHex = "#000000",
    float EmissionIntensity = 0f,
    bool DoubleSided = false,
    string? TextureSetId = null,
    int TextureResolution = 0,
    string Compression = "BC7");

public sealed record AssetTextureRef(
    string Name,
    int Width,
    int Height,
    string Format,
    string Compression,
    string Hash);

public sealed record AssetLodRef(
    int Level,
    string MeshRef,
    int Triangles,
    string ColliderKind = "");

public sealed record AssetIntegrity(
    string Algorithm,
    string Hash,
    long ByteSize)
{
    public bool IsValidShape =>
        Algorithm == "SHA-256" && Hash.Length == 64 && Hash.All(Uri.IsHexDigit) && ByteSize >= 0;
}

public sealed record AssetLicense(
    string Origin,
    string LicenseId,
    string Attribution,
    bool RedistributionAllowed,
    string? SourceUrl = null);

public sealed record AssetDescriptor(
    string AssetId,
    string Name,
    string Description,
    string Category,
    string Subcategory,
    IReadOnlyList<string> SemanticTags,
    IReadOnlyList<string> CompatibleBiomes,
    IReadOnlyList<string> CompatibleRaces,
    IReadOnlyList<string> CompatibleStyles,
    AssetDimension Dimensions,
    int TriangleCount,
    IReadOnlyList<AssetMaterialRef> Materials,
    IReadOnlyList<AssetTextureRef> Textures,
    IReadOnlyList<AssetLodRef> Lods,
    bool HasColliders,
    IReadOnlyList<string> Dependencies,
    AssetLicense License,
    string Version,
    AssetIntegrity Integrity,
    AssetValidationStatus ValidationStatus,
    AssetPublicationStatus PublicationStatus,
    string? AddressableAddress,
    string? UnityPath,
    AssetSourceKind SourceKind,
    string? SourceAssetId = null,
    string? PreviewPath = null,
    bool HasValidNormals = true,
    bool HasValidUvs = true,
    IReadOnlyList<string>? ContentFiles = null,
    bool HasEmbeddedScripts = false,
    string? CompositionPlanJson = null,
    DateTime? CreatedUtc = null,
    DateTime? UpdatedUtc = null,
    string? PreviewSvg = null);

public sealed record AssetSearchQuery(
    string? Text = null,
    string? Category = null,
    string? Subcategory = null,
    IReadOnlyList<string>? RequiredTags = null,
    string? Biome = null,
    string? Race = null,
    string? Style = null,
    bool? RequireColliders = null,
    int? MinLods = null,
    int? MaxTriangles = null,
    AssetDimension? MaxDimensions = null,
    IReadOnlyList<string>? ExcludeAssetIds = null,
    IReadOnlyList<AssetPublicationStatus>? AllowedPublication = null,
    bool RequireApprovedOrPublished = true,
    string? RequestedAssetId = null,
    int Limit = 20);

public sealed record AssetSearchHit(AssetDescriptor Asset, double Score, IReadOnlyList<string> MatchReasons);

public sealed record AssetRequirement(
    string RequirementId,
    string Category,
    string Subcategory,
    IReadOnlyList<string> Tags,
    string Biome,
    string Race,
    string Style,
    int? MaxTriangles = null,
    AssetDimension? MaxDimensions = null,
    bool RequireColliders = false,
    int MinLods = 0,
    string? PreferredAssetId = null,
    bool AllowAlternative = true,
    bool AllowAdaptation = true,
    bool AllowModularComposition = true,
    bool AllowProceduralGeneration = true,
    bool AllowBlender = false,
    bool AllowExternalProvider = false,
    bool AllowPlaceholder = true);

public sealed record AssetGenerationPlan(
    AssetResolutionStrategy Strategy,
    string GeneratorId,
    ProceduralAssetKind? ProceduralKind,
    string Category,
    string Subcategory,
    string Biome,
    string Race,
    string Style,
    int Seed,
    float Width,
    float Height,
    float Depth,
    float Complexity,
    int LodCount,
    int TextureResolution,
    string? SourceAssetId = null,
    IReadOnlyDictionary<string, string>? Parameters = null);

public sealed record AssetResolutionAttempt(
    AssetResolutionStrategy Strategy,
    string Outcome,
    string Reason,
    string? AssetId = null);

public sealed record AssetResolutionResult(
    AssetRequirement Requirement,
    AssetResolutionStrategy Strategy,
    AssetDescriptor? Asset,
    AssetGenerationPlan? GenerationPlan,
    bool RequiresHumanApproval,
    bool PendingPlaceholder,
    IReadOnlyList<AssetResolutionAttempt> Attempts,
    string Reason);

public sealed record AssetRequestEvent(
    AssetRequestEventType Type,
    string Message,
    DateTime TimestampUtc);

public sealed record AssetRequest(
    string RequestId,
    string IdempotencyKey,
    Guid RequesterId,
    AssetArchitectRequesterRole RequesterRole,
    string? WorldId,
    AssetRequirement Requirement,
    int Priority,
    AssetRequestStatus Status,
    AssetResolutionStrategy? Strategy,
    string? ResultAssetId,
    string? ResultAssetVersion,
    string? ValidationReportId,
    int Attempts,
    string? FailureReason,
    bool RequiresHumanApproval,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    IReadOnlyList<AssetRequestEvent> Events);

public sealed record AssetValidationIssue(string Code, string Severity, string Message);

public sealed record AssetValidationReport(
    string ReportId,
    string AssetId,
    string AssetVersion,
    bool Passed,
    IReadOnlyList<AssetValidationIssue> Issues,
    IReadOnlyList<string> ChecksRun,
    double EstimatedVramMb,
    int TriangleCount,
    int MaterialCount,
    DateTime GeneratedUtc,
    string PolicyVersion);

public sealed record AssetValidationInput(
    AssetDescriptor Asset,
    IReadOnlyList<ProceduralMeshData>? GeneratedMeshes = null,
    IReadOnlyList<ProceduralTextureData>? GeneratedTextures = null,
    IReadOnlyList<string>? ContentFileNames = null,
    IReadOnlySet<string>? KnownAssetIds = null);

public sealed record AssetAuditRecord(
    string Id,
    string Action,
    string ActorId,
    string AssetId,
    string? AssetVersion,
    string? RequestId,
    string Message,
    DateTime TimestampUtc);

public sealed record ExternalGenerationResult(
    bool Succeeded,
    AssetDescriptor? Asset,
    IReadOnlyList<ProceduralMeshData>? Meshes,
    IReadOnlyList<ProceduralTextureData>? Textures,
    string Message,
    string? OutputDirectory = null);

public sealed record BlenderAvailability(
    bool Available,
    string? ExecutablePath,
    string? Version,
    string Reason);

public sealed record AssetDistributionBundle(
    string BundleId,
    string AssetId,
    string AssetVersion,
    string Platform,
    string Category,
    string BundleHash,
    long ByteSize,
    IReadOnlyList<string> Dependencies,
    string? RemoteUrl,
    bool IsPlaceholder = false);

public sealed record AssetDistributionCatalog(
    string CatalogId,
    int CatalogVersion,
    int MinimumClientVersion,
    int MaximumClientVersion,
    DateTime PublishedUtc,
    IReadOnlyList<AssetDistributionBundle> Bundles);

public sealed record AssetDistributionCacheEntry(
    string BundleId,
    string BundleHash,
    string AssetVersion,
    string LocalPath,
    bool Verified);

public sealed record AssetDistributionStep(
    string BundleId,
    string AssetId,
    string AssetVersion,
    string Action,
    string Reason,
    long ByteSize,
    IReadOnlyList<string> Dependencies);

public sealed record AssetDistributionPlan(
    bool CanInstall,
    string CatalogId,
    int CatalogVersion,
    IReadOnlyList<AssetDistributionStep> Steps,
    IReadOnlyList<string> Messages,
    IReadOnlyDictionary<string, string> RollbackBundleVersions);

public interface IProceduralAssetProvider
{
    ProceduralAssetOutput Generate(AssetGenerationPlan plan);
}

public interface IBlenderAssetProvider
{
    Task<BlenderAvailability> DetectAsync(CancellationToken token);
    Task<ExternalGenerationResult> GenerateAsync(AssetGenerationPlan plan, CancellationToken token);
}

public interface IExternalAssetProvider
{
    string ProviderId { get; }
    bool IsAuthorized { get; }
    bool RequiresPaidService { get; }
    IReadOnlyList<string> Capabilities { get; }
    Task<ExternalGenerationResult> GenerateAsync(AssetGenerationPlan plan, CancellationToken token);
}

public interface ILicensedExternalSearch
{
    bool IsEnabled { get; }
    Task<IReadOnlyList<AssetDescriptor>> SearchAsync(AssetRequirement requirement, CancellationToken token);
}

public interface IAssetArchitectStore
{
    Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token);
    Task<IReadOnlyList<AssetDescriptor>> ListLatestAssetsAsync(CancellationToken token);
    Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token);
    Task<AssetDescriptor?> GetAssetAsync(string assetId, string? version, CancellationToken token);
    Task SaveValidationReportAsync(AssetValidationReport report, CancellationToken token);
    Task<AssetValidationReport?> GetValidationReportAsync(string reportId, CancellationToken token);
    /// <summary>Atomically inserts a new request. Returns false if the ID already exists.</summary>
    Task<bool> TryCreateRequestAsync(AssetRequest request, CancellationToken token);
    Task<bool> TryTransitionRequestAsync(AssetRequest request, AssetRequestStatus expectedStatus, CancellationToken token);
    /// <summary>Read a maintenance page in ascending ID order, excluding the cursor itself.</summary>
    Task<IReadOnlyList<AssetRequest>> ReadRequestPageAsync(
        AssetRequestStatus status, string? afterId, int limit, CancellationToken token);
    Task SaveRequestAsync(AssetRequest request, CancellationToken token);
    Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token);
    Task<AssetRequest?> FindRequestByIdempotencyKeyAsync(Guid requesterId, string key, CancellationToken token);
    Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit, CancellationToken token);
    Task SaveAuditAsync(AssetAuditRecord record, CancellationToken token);
    Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token);
}
