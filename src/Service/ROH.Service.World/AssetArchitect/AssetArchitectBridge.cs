using System.Globalization;
using ROH.Service.World.AssetArchitect;
using ROH.WorldBuilder.Core;

namespace ROH.Service.World.Bridge;

/// <summary>
/// Typed Asset Architect tools exposed through the existing validated bridge.
/// Territorial architects (RuntimeNpc scope) can only search/inspect approved
/// assets, preview approved assets, request resources and resolve/check their
/// own requests. Generation, validation, processing, approval and publication
/// remain Developer-only. No filesystem paths, shell, Blender or Git commands
/// are accepted by these tool schemas.
/// </summary>
public static class AssetArchitectBridgeExtensions
{
    public static EditorBridgeDispatcher RegisterAssetArchitectTools(
        this EditorBridgeDispatcher bridge,
        AssetArchitectSystem system,
        bool includeAdminTools = true)
    {
        if (bridge is null) throw new ArgumentNullException(nameof(bridge));
        if (system is null) throw new ArgumentNullException(nameof(system));

        bridge.Register(new BridgeToolDescriptor("SearchAssets",
            "Search approved semantic asset catalog entries.",
            DeveloperOnly: false, MutatesState: false,
            [
                new("text", BridgeParameterType.String, MaxLength: 120),
                new("category", BridgeParameterType.String, MaxLength: 64, IsRelativeSafeId: true),
                new("subcategory", BridgeParameterType.String, MaxLength: 64, IsRelativeSafeId: true),
                new("tags", BridgeParameterType.String, MaxLength: 256),
                new("biome", BridgeParameterType.String, MaxLength: 48, IsRelativeSafeId: true),
                new("race", BridgeParameterType.String, MaxLength: 48, IsRelativeSafeId: true),
                new("style", BridgeParameterType.String, MaxLength: 64, IsRelativeSafeId: true),
                new("maxTriangles", BridgeParameterType.Integer, Min: 1, Max: 1_000_000),
                new("minLods", BridgeParameterType.Integer, Min: 0, Max: 4),
                new("limit", BridgeParameterType.Integer, Min: 1, Max: 50),
                new("includeUnapproved", BridgeParameterType.Boolean),
                new("publicationStatus", BridgeParameterType.String, MaxLength: 32, IsRelativeSafeId: true)
            ]),
            async (request, args, token) =>
            {
                await Task.CompletedTask.ConfigureAwait(false);
                bool developer = request.Scope == BridgeCallerScope.Developer;
                bool includeUnapproved = developer && TryBool(args, "includeUnapproved");
                if (!developer && TryBool(args, "includeUnapproved"))
                    return Denied(request, "includeUnapproved is restricted to Developer scope.");
                if (!developer && args.ContainsKey("publicationStatus"))
                    return Denied(request, "publicationStatus filtering is restricted to Developer scope.");

                AssetPublicationStatus? publicationStatus = null;
                if (args.TryGetValue("publicationStatus", out object? pubValue) &&
                    Enum.TryParse(pubValue.ToString(), ignoreCase: true, out AssetPublicationStatus parsedPub))
                {
                    publicationStatus = parsedPub;
                }
                else if (args.ContainsKey("publicationStatus"))
                {
                    return Invalid(request, "Unknown publicationStatus value.");
                }

                var query = new AssetSearchQuery(
                    Text: GetString(args, "text"),
                    Category: GetString(args, "category"),
                    Subcategory: GetString(args, "subcategory"),
                    RequiredTags: SplitTags(GetString(args, "tags")),
                    Biome: GetString(args, "biome"),
                    Race: GetString(args, "race"),
                    Style: GetString(args, "style"),
                    MinLods: GetInt(args, "minLods"),
                    MaxTriangles: GetInt(args, "maxTriangles"),
                    AllowedPublication: publicationStatus.HasValue
                        ? [publicationStatus.Value]
                        : includeUnapproved
                            ? Enum.GetValues<AssetPublicationStatus>()
                            : [AssetPublicationStatus.Approved, AssetPublicationStatus.Published],
                    RequireApprovedOrPublished: !includeUnapproved && !publicationStatus.HasValue,
                    Limit: GetInt(args, "limit") ?? 20);
                IReadOnlyList<AssetSearchHit> hits = system.SearchAssets(query);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Found {hits.Count} asset(s).", request.DryRun,
                    hits.Select(h => new
                    {
                        h.Asset.AssetId,
                        h.Asset.Name,
                        h.Asset.Category,
                        h.Asset.Subcategory,
                        h.Asset.Version,
                        h.Score,
                        h.MatchReasons,
                        h.Asset.Dimensions.Width,
                        h.Asset.Dimensions.Height,
                        h.Asset.Dimensions.Depth,
                        h.Asset.TriangleCount,
                        h.Asset.ValidationStatus,
                        h.Asset.PublicationStatus
                    }).ToArray());
            });

        bridge.Register(new BridgeToolDescriptor("InspectAsset",
            "Inspect metadata, technical and license information for an approved asset.",
            DeveloperOnly: false, MutatesState: false,
            [
                new("assetId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("version", BridgeParameterType.String, MaxLength: 32, IsRelativeSafeId: true)
            ]),
            async (request, args, token) =>
            {
                string assetId = (string)args["assetId"];
                string? version = GetString(args, "version");
                AssetDescriptor? asset = await system.InspectAssetAsync(assetId, version, token).ConfigureAwait(false);
                if (asset is null)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.UnknownAsset,
                        $"Asset '{assetId}' was not found.", request.DryRun);
                if (request.Scope != BridgeCallerScope.Developer && !IsApproved(asset))
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.UnknownAsset,
                        $"Asset '{assetId}' is not approved for runtime use.", request.DryRun);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Inspected asset '{asset.AssetId}'@{asset.Version}.", request.DryRun, ToAssetSummary(asset, request.Scope == BridgeCallerScope.Developer));
            });

        RegisterRequirementTool(bridge, system, "RequestAsset",
            "Queue a persistent resource request for the Asset Architect (Territorial Architect safe).",
            MutatesState: true,
            async (request, requirement, args, token) =>
            {
                if (request.CallerId == Guid.Empty)
                    return Invalid(request, "CallerId is required for RequestAsset.");
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run request for {requirement.Category}/{requirement.Subcategory} ({requirement.Biome}/{requirement.Race}).",
                        true, new { requirement });
                string? suppliedKey = GetString(args, "idempotencyKey");
                string key = suppliedKey ?? "bridge-" + request.CallerId.ToString("N") + "-" +
                    AssetSemanticNormalizer.Token(requirement.RequirementId, "request");
                if (key.Length > 128) key = key.Substring(0, 128);
                AssetArchitectRequesterRole role = request.Scope == BridgeCallerScope.Developer
                    ? AssetArchitectRequesterRole.Developer
                    : AssetArchitectRequesterRole.TerritorialArchitect;
                AssetRequest created = await system.SubmitRequestAsync(
                    request.CallerId, role, GetString(args, "worldId"), requirement, key,
                    GetInt(args, "priority") ?? 0, token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Request '{created.RequestId}' queued with status {created.Status}.", false,
                    ToRequestSummary(created));
            });

        RegisterRequirementTool(bridge, system, "ResolveAsset",
            "Resolve a requirement using the Asset Architect resolution order without generating files.",
            MutatesState: false,
            async (request, requirement, _, token) =>
            {
                AssetResolutionResult result = await system.ResolveAsync(requirement, token).ConfigureAwait(false);
                bool developer = request.Scope == BridgeCallerScope.Developer;
                bool assetApproved = result.Asset is not null && IsApproved(result.Asset);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    result.Reason, request.DryRun,
                    new
                    {
                        result.Strategy,
                        result.Reason,
                        result.RequiresHumanApproval,
                        result.PendingPlaceholder,
                        result.GenerationPlan,
                        AssetId = developer || assetApproved ? result.Asset?.AssetId : null,
                        AssetVersion = developer || assetApproved ? result.Asset?.Version : null,
                        AssetApproved = assetApproved,
                        Attempts = result.Attempts
                    });
            });

        bridge.Register(new BridgeToolDescriptor("GenerateProceduralAsset",
            "Generate a deterministic ROH.WorldBuilder procedural asset (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [
                new("kind", BridgeParameterType.String, Required: true, MaxLength: 32, IsRelativeSafeId: true),
                new("biome", BridgeParameterType.String, Required: true, MaxLength: 48, IsRelativeSafeId: true),
                new("race", BridgeParameterType.String, Required: true, MaxLength: 48, IsRelativeSafeId: true),
                new("style", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true),
                new("seed", BridgeParameterType.Integer, Min: -1_000_000_000, Max: 1_000_000_000),
                new("width", BridgeParameterType.Number, Min: 0.05, Max: 500),
                new("height", BridgeParameterType.Number, Min: 0.05, Max: 500),
                new("depth", BridgeParameterType.Number, Min: 0.05, Max: 500),
                new("complexity", BridgeParameterType.Number, Min: 0, Max: 1),
                new("lodCount", BridgeParameterType.Integer, Min: 1, Max: 4),
                new("textureResolution", BridgeParameterType.Integer, Min: 8, Max: 512)
            ]),
            async (request, args, token) =>
            {
                if (!TryParseProceduralKind((string)args["kind"], out ProceduralAssetKind kind, out string kindError))
                    return Invalid(request, kindError);
                (float w, float h, float d) = AssetResolver.DefaultDimensions(kind);
                float width = (float)(GetDouble(args, "width") ?? w);
                float height = (float)(GetDouble(args, "height") ?? h);
                float depth = (float)(GetDouble(args, "depth") ?? d);
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run procedural generation of {kind} ({width:0.##}x{height:0.##}x{depth:0.##} m).",
                        true, new { kind = kind.ToString(), width, height, depth });
                AssetGenerationResult generated = await system.GenerateProceduralAssetAsync(
                    kind, (string)args["biome"], (string)args["race"], (string)args["style"],
                    GetInt(args, "seed") ?? 1, width, height, depth,
                    (float)(GetDouble(args, "complexity") ?? 0.5),
                    GetInt(args, "lodCount") ?? 2,
                    GetInt(args, "textureResolution") ?? 64, token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    generated.Validation.Passed
                        ? $"Generated and validated '{generated.Descriptor.AssetId}' (awaiting human approval)."
                        : $"Generated '{generated.Descriptor.AssetId}' but validation failed.",
                    false,
                    new
                    {
                        Asset = ToAssetSummary(generated.Descriptor, developer: true),
                        generated.Validation,
                        PreviewAvailable = !string.IsNullOrWhiteSpace(generated.Descriptor.PreviewSvg)
                    });
            });

        bridge.Register(new BridgeToolDescriptor("ValidateAsset",
            "Run the automatic asset validation policy on an asset (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [
                new("assetId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("version", BridgeParameterType.String, MaxLength: 32, IsRelativeSafeId: true)
            ]),
            async (request, args, token) =>
            {
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run validation of '{args["assetId"]}'.", true);
                AssetValidationReport report = await system.ValidateAssetAsync(
                    (string)args["assetId"], GetString(args, "version"), token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    report.Passed ? "Validation passed." : "Validation failed.", false, report);
            });

        bridge.Register(new BridgeToolDescriptor("PreviewAsset",
            "Return a deterministic preview image (SVG) and metadata for an asset.",
            DeveloperOnly: false, MutatesState: false,
            [
                new("assetId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("version", BridgeParameterType.String, MaxLength: 32, IsRelativeSafeId: true)
            ]),
            async (request, args, token) =>
            {
                AssetDescriptor? asset = await system.InspectAssetAsync(
                    (string)args["assetId"], GetString(args, "version"), token).ConfigureAwait(false);
                if (asset is null)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.UnknownAsset,
                        $"Asset '{args["assetId"]}' was not found.", request.DryRun);
                bool developer = request.Scope == BridgeCallerScope.Developer;
                if (!developer && !IsApproved(asset))
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.UnknownAsset,
                        $"Asset '{asset.AssetId}' is not approved for runtime preview.", request.DryRun);
                string svg = !string.IsNullOrWhiteSpace(asset.PreviewSvg)
                    ? asset.PreviewSvg!
                    : AssetPreviewRenderer.RenderDescriptorSvg(asset);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Preview generated for '{asset.AssetId}'@{asset.Version}.", request.DryRun,
                    new
                    {
                        asset.AssetId,
                        asset.Version,
                        asset.Name,
                        asset.PreviewPath,
                        PreviewSvg = svg,
                        asset.Dimensions,
                        asset.TriangleCount,
                        asset.ValidationStatus,
                        asset.PublicationStatus
                    });
            });

        bridge.Register(new BridgeToolDescriptor("GetAssetRequestStatus",
            "Check the status of an asset request owned by the calling architect.",
            DeveloperOnly: false, MutatesState: false,
            [new("requestId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true)]),
            async (request, args, token) =>
            {
                AssetRequest? assetRequest = await system.GetRequestAsync((string)args["requestId"], token).ConfigureAwait(false);
                if (assetRequest is null)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.UnknownAsset,
                        $"Asset request '{args["requestId"]}' was not found.", request.DryRun);
                if (request.Scope != BridgeCallerScope.Developer &&
                    (request.CallerId == Guid.Empty || assetRequest.RequesterId != request.CallerId))
                {
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Denied,
                        "Asset request status is restricted to its requester.", request.DryRun);
                }
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Request '{assetRequest.RequestId}' is {assetRequest.Status}.", request.DryRun,
                    ToRequestSummary(assetRequest));
            });

        if (!includeAdminTools) return bridge;

        bridge.Register(new BridgeToolDescriptor("ProcessAssetRequest",
            "Process one queued asset request through resolution, generation and validation (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [new("requestId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true)]),
            async (request, args, token) =>
            {
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run processing of request '{args["requestId"]}'.", true);
                AssetRequest processed = await system.ProcessRequestAsync((string)args["requestId"], token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Request '{processed.RequestId}' is now {processed.Status}.", false, ToRequestSummary(processed));
            });

        bridge.Register(new BridgeToolDescriptor("ListAssetRequests",
            "List asset requests for the administrative workflow (Developer only).",
            DeveloperOnly: true, MutatesState: false,
            [
                new("status", BridgeParameterType.String, MaxLength: 32, IsRelativeSafeId: true),
                new("limit", BridgeParameterType.Integer, Min: 1, Max: 200)
            ]),
            async (request, args, token) =>
            {
                AssetRequestStatus? status = null;
                if (args.TryGetValue("status", out object? statusValue))
                {
                    if (!Enum.TryParse(statusValue.ToString(), ignoreCase: true, out AssetRequestStatus parsed))
                        return Invalid(request, "Unknown request status.");
                    status = parsed;
                }
                IReadOnlyList<AssetRequest> items = await system.ListRequestsAsync(
                    status, GetInt(args, "limit") ?? 100, token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Found {items.Count} asset request(s).", request.DryRun,
                    items.Select(ToRequestSummary).ToArray());
            });

        bridge.Register(new BridgeToolDescriptor("InspectAssetValidation",
            "Inspect a stored validation report (Developer only).",
            DeveloperOnly: true, MutatesState: false,
            [
                new("reportId", BridgeParameterType.String, MaxLength: 128, IsRelativeSafeId: true),
                new("assetId", BridgeParameterType.String, MaxLength: 96, IsRelativeSafeId: true),
                new("version", BridgeParameterType.String, MaxLength: 32, IsRelativeSafeId: true)
            ]),
            async (request, args, token) =>
            {
                AssetValidationReport? report = await system.GetValidationReportAsync(
                    GetString(args, "reportId"), GetString(args, "assetId"), GetString(args, "version"), token)
                    .ConfigureAwait(false);
                if (report is null)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.UnknownAsset,
                        "Validation report was not found.", request.DryRun);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Validation report '{report.ReportId}' passed={report.Passed}.", request.DryRun, report);
            });

        bridge.Register(new BridgeToolDescriptor("ApproveAssetRequest",
            "Approve a validated asset request (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [
                new("requestId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("notes", BridgeParameterType.String, MaxLength: 400)
            ]),
            async (request, args, token) =>
            {
                if (request.CallerId == Guid.Empty) return Invalid(request, "CallerId is required for approval.");
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run approval of request '{args["requestId"]}'.", true);
                AssetRequest approved = await system.ApproveRequestAsync(
                    (string)args["requestId"], request.CallerId, GetString(args, "notes") ?? string.Empty, token)
                    .ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Request '{approved.RequestId}' approved.", false, ToRequestSummary(approved));
            });

        bridge.Register(new BridgeToolDescriptor("RejectAssetRequest",
            "Reject an asset request with a reason (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [
                new("requestId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("reason", BridgeParameterType.String, Required: true, MaxLength: 400)
            ]),
            async (request, args, token) =>
            {
                if (request.CallerId == Guid.Empty) return Invalid(request, "CallerId is required for rejection.");
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run rejection of request '{args["requestId"]}'.", true);
                AssetRequest rejected = await system.RejectRequestAsync(
                    (string)args["requestId"], request.CallerId, (string)args["reason"], token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Request '{rejected.RequestId}' rejected.", false, ToRequestSummary(rejected));
            });

        bridge.Register(new BridgeToolDescriptor("RequestAssetRegeneration",
            "Request a new asset generation attempt from an existing request (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [
                new("requestId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("reason", BridgeParameterType.String, Required: true, MaxLength: 400)
            ]),
            async (request, args, token) =>
            {
                if (request.CallerId == Guid.Empty) return Invalid(request, "CallerId is required for regeneration.");
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run regeneration request for '{args["requestId"]}'.", true);
                AssetRequest regenerated = await system.RequestRegenerationAsync(
                    (string)args["requestId"], request.CallerId, (string)args["reason"], token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"New regeneration request '{regenerated.RequestId}' queued.", false, ToRequestSummary(regenerated));
            });

        bridge.Register(new BridgeToolDescriptor("AuthorizeAssetPublication",
            "Authorize remote publication of an approved asset version (Developer only).",
            DeveloperOnly: true, MutatesState: true,
            [
                new("assetId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
                new("version", BridgeParameterType.String, Required: true, MaxLength: 32, IsRelativeSafeId: true)
            ]),
            async (request, args, token) =>
            {
                if (request.CallerId == Guid.Empty) return Invalid(request, "CallerId is required for publication.");
                if (request.DryRun)
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.DryRunPreview,
                        $"Dry-run publication authorization for '{args["assetId"]}@{args["version"]}'.", true);
                AssetDescriptor published = await system.AuthorizePublicationAsync(
                    (string)args["assetId"], (string)args["version"], request.CallerId, token).ConfigureAwait(false);
                return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.Ok,
                    $"Asset '{published.AssetId}'@{published.Version} authorized for publication.", false,
                    ToAssetSummary(published, developer: true));
            });

        return bridge;
    }

    private static void RegisterRequirementTool(
        EditorBridgeDispatcher bridge,
        AssetArchitectSystem system,
        string name,
        string description,
        bool MutatesState,
        Func<BridgeToolRequest, AssetRequirement, IReadOnlyDictionary<string, object>, CancellationToken, Task<BridgeToolResponse>> handler)
    {
        List<BridgeParameterSchema> parameters =
        [
            new("requirementId", BridgeParameterType.String, Required: true, MaxLength: 96, IsRelativeSafeId: true),
            new("category", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true),
            new("subcategory", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true),
            new("biome", BridgeParameterType.String, Required: true, MaxLength: 48, IsRelativeSafeId: true),
            new("race", BridgeParameterType.String, Required: true, MaxLength: 48, IsRelativeSafeId: true),
            new("style", BridgeParameterType.String, Required: true, MaxLength: 64, IsRelativeSafeId: true),
            new("tags", BridgeParameterType.String, MaxLength: 256),
            new("maxTriangles", BridgeParameterType.Integer, Min: 1, Max: 1_000_000),
            new("maxWidth", BridgeParameterType.Number, Min: 0.05, Max: 500),
            new("maxHeight", BridgeParameterType.Number, Min: 0.05, Max: 500),
            new("maxDepth", BridgeParameterType.Number, Min: 0.05, Max: 500),
            new("requireColliders", BridgeParameterType.Boolean),
            new("minLods", BridgeParameterType.Integer, Min: 0, Max: 4),
            new("allowAlternative", BridgeParameterType.Boolean),
            new("allowAdaptation", BridgeParameterType.Boolean),
            new("allowModularComposition", BridgeParameterType.Boolean),
            new("allowProceduralGeneration", BridgeParameterType.Boolean),
            new("allowPlaceholder", BridgeParameterType.Boolean),
            new("worldId", BridgeParameterType.String, MaxLength: 96, IsRelativeSafeId: true),
            new("idempotencyKey", BridgeParameterType.String, MaxLength: 128, IsRelativeSafeId: true),
            new("priority", BridgeParameterType.Integer, Min: 0, Max: 100)
        ];
        if (name == "RequestAsset")
        {
            parameters.Add(new("allowBlender", BridgeParameterType.Boolean));
        }
        bridge.Register(new BridgeToolDescriptor(name, description, DeveloperOnly: false, MutatesState, parameters),
            async (request, args, token) =>
            {
                string requirementId = (string)args["requirementId"];
                string category = AssetSemanticNormalizer.Token((string)args["category"]);
                string subcategory = AssetSemanticNormalizer.Token((string)args["subcategory"]);
                string biome = AssetSemanticNormalizer.Token((string)args["biome"]);
                string race = AssetSemanticNormalizer.Token((string)args["race"]);
                string style = AssetSemanticNormalizer.Token((string)args["style"]);
                if (category.Length == 0 || subcategory.Length == 0 || biome.Length == 0 || race.Length == 0 || style.Length == 0)
                    return Invalid(request, "Category, subcategory, biome, race and style must be non-empty identifiers.");
                double? maxW = GetDouble(args, "maxWidth");
                double? maxH = GetDouble(args, "maxHeight");
                double? maxD = GetDouble(args, "maxDepth");
                AssetDimension? maxDims = maxW.HasValue || maxH.HasValue || maxD.HasValue
                    ? new AssetDimension((float)(maxW ?? 500), (float)(maxH ?? 500), (float)(maxD ?? 500))
                    : null;
                bool developer = request.Scope == BridgeCallerScope.Developer;
                // Territorial architects can never request Blender or external execution.
                bool allowBlender = developer && TryBool(args, "allowBlender");
                AssetRequirement requirement = new(
                    requirementId,
                    category,
                    subcategory,
                    SplitTags(GetString(args, "tags")) ?? Array.Empty<string>(),
                    biome,
                    race,
                    style,
                    GetInt(args, "maxTriangles"),
                    maxDims,
                    TryBool(args, "requireColliders"),
                    GetInt(args, "minLods") ?? 0,
                    PreferredAssetId: null,
                    AllowAlternative: GetBool(args, "allowAlternative") ?? true,
                    AllowAdaptation: GetBool(args, "allowAdaptation") ?? true,
                    AllowModularComposition: GetBool(args, "allowModularComposition") ?? true,
                    AllowProceduralGeneration: GetBool(args, "allowProceduralGeneration") ?? true,
                    AllowBlender: allowBlender,
                    AllowExternalProvider: false,
                    AllowPlaceholder: GetBool(args, "allowPlaceholder") ?? true);
                try
                {
                    BridgeToolResponse response = await handler(request, requirement, args, token).ConfigureAwait(false);
                    return response with { RequestId = request.RequestId, Tool = request.Tool };
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
                {
                    return new BridgeToolResponse(request.RequestId, request.Tool, BridgeStatus.OutOfRange,
                        ex.Message, request.DryRun);
                }
            });
    }

    private static bool TryParseProceduralKind(string value, out ProceduralAssetKind kind, out string error)
    {
        ProceduralAssetKind? parsed = ProceduralAssetFactory.ParseKind(value);
        if (parsed.HasValue)
        {
            kind = parsed.Value;
            error = string.Empty;
            return true;
        }
        kind = default;
        error = $"Unknown procedural asset kind '{value}'.";
        return false;
    }

    private static object ToAssetSummary(AssetDescriptor asset, bool developer) => new
    {
        asset.AssetId,
        asset.Name,
        asset.Description,
        asset.Category,
        asset.Subcategory,
        asset.SemanticTags,
        asset.CompatibleBiomes,
        asset.CompatibleRaces,
        asset.CompatibleStyles,
        asset.Dimensions,
        asset.TriangleCount,
        MaterialCount = asset.Materials.Count,
        TextureCount = asset.Textures.Count,
        LodCount = asset.Lods.Count,
        asset.HasColliders,
        asset.Dependencies,
        asset.License,
        asset.Version,
        asset.Integrity,
        asset.ValidationStatus,
        asset.PublicationStatus,
        asset.AddressableAddress,
        UnityPath = developer ? asset.UnityPath : null,
        asset.SourceKind,
        asset.SourceAssetId,
        asset.PreviewPath,
        HasPreview = !string.IsNullOrWhiteSpace(asset.PreviewSvg),
        asset.CompositionPlanJson
    };

    private static object ToRequestSummary(AssetRequest request) => new
    {
        request.RequestId,
        request.RequesterId,
        request.RequesterRole,
        request.WorldId,
        request.Requirement,
        request.Priority,
        request.Status,
        request.Strategy,
        request.ResultAssetId,
        request.ResultAssetVersion,
        request.ValidationReportId,
        request.Attempts,
        request.FailureReason,
        request.RequiresHumanApproval,
        request.CreatedUtc,
        request.UpdatedUtc,
        request.Events
    };

    private static bool IsApproved(AssetDescriptor asset) =>
        asset.ValidationStatus == AssetValidationStatus.Passed &&
        asset.PublicationStatus is AssetPublicationStatus.Approved or AssetPublicationStatus.Published;

    private static BridgeToolResponse Denied(BridgeToolRequest request, string message) =>
        new(request.RequestId, request.Tool, BridgeStatus.Denied, message, request.DryRun);

    private static BridgeToolResponse Invalid(BridgeToolRequest request, string message) =>
        new(request.RequestId, request.Tool, BridgeStatus.InvalidSchema, message, request.DryRun);

    private static string? GetString(IReadOnlyDictionary<string, object> args, string key) =>
        args.TryGetValue(key, out object? value) ? value as string : null;

    private static int? GetInt(IReadOnlyDictionary<string, object> args, string key) =>
        args.TryGetValue(key, out object? value) ? (int)Convert.ToInt64(value, CultureInfo.InvariantCulture) : null;

    private static double? GetDouble(IReadOnlyDictionary<string, object> args, string key) =>
        args.TryGetValue(key, out object? value) ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null;

    private static bool TryBool(IReadOnlyDictionary<string, object> args, string key) =>
        args.TryGetValue(key, out object? value) && value is bool b && b;

    private static bool? GetBool(IReadOnlyDictionary<string, object> args, string key) =>
        args.TryGetValue(key, out object? value) ? value is bool b ? b : null : null;

    private static string[] SplitTags(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        return value.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => AssetSemanticNormalizer.Token(t))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}
