using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

public sealed record AssetArchitectOptions(
    bool AllowBlenderGeneration = true,
    bool AllowExternalProviders = false,
    bool AllowPaidExternalProviders = false,
    bool AllowLicensedExternalSearch = false,
    int MaxRequestEvents = 64);

/// <summary>
/// Deterministic Asset Resolver. Resolution order follows the ROH Asset
/// Architect contract and never invents produced files: existing catalog or
/// adaptation/composition descriptors still require validation and approval,
/// while procedural/Blender/external steps produce explicit generation plans.
/// </summary>
public sealed class AssetResolver
{
    private readonly AssetCatalog _catalog;
    private readonly ModularAssetComposer _composer;
    private readonly IBlenderAssetProvider _blender;
    private readonly ExternalProviderRegistry _externalProviders;
    private readonly ILicensedExternalSearch _licensedSearch;
    private readonly AssetArchitectOptions _options;
    private readonly TimeProvider _clock;

    public AssetResolver(
        AssetCatalog catalog,
        ModularAssetComposer? composer = null,
        IBlenderAssetProvider? blender = null,
        ExternalProviderRegistry? externalProviders = null,
        ILicensedExternalSearch? licensedSearch = null,
        AssetArchitectOptions? options = null,
        TimeProvider? clock = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _composer = composer ?? new ModularAssetComposer();
        _blender = blender ?? new BlenderCliAssetProvider();
        _externalProviders = externalProviders ?? new ExternalProviderRegistry();
        _licensedSearch = licensedSearch ?? new DisabledLicensedExternalSearch();
        _options = options ?? new AssetArchitectOptions();
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<AssetResolutionResult> ResolveAsync(AssetRequirement requirement, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateRequirement(requirement);
        var attempts = new List<AssetResolutionAttempt>();
        DateTime now = _clock.GetUtcNow().UtcDateTime;

        // 1. Compatible approved catalog asset (prefer requested asset identity).
        var exactQuery = new AssetSearchQuery(
            Category: requirement.Category,
            Subcategory: requirement.Subcategory,
            RequiredTags: requirement.Tags.Count > 0 ? requirement.Tags : null,
            Biome: requirement.Biome,
            Race: requirement.Race,
            Style: requirement.Style,
            RequireColliders: requirement.RequireColliders ? true : null,
            MinLods: requirement.MinLods > 0 ? requirement.MinLods : null,
            MaxTriangles: requirement.MaxTriangles,
            MaxDimensions: requirement.MaxDimensions,
            RequestedAssetId: requirement.PreferredAssetId,
            Limit: 5);
        IReadOnlyList<AssetSearchHit> exactHits = _catalog.Search(exactQuery);
        if (exactHits.Count > 0)
        {
            AssetSearchHit best = exactHits[0];
            if (string.IsNullOrWhiteSpace(requirement.PreferredAssetId) || best.Asset.AssetId == requirement.PreferredAssetId ||
                exactHits.All(h => h.Asset.AssetId != requirement.PreferredAssetId))
            {
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CatalogExact, "selected",
                    "Approved catalog match.", best.Asset.AssetId));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.CatalogExact, best.Asset, null,
                    RequiresHumanApproval: false, PendingPlaceholder: false, attempts,
                    $"Matched approved asset '{best.Asset.AssetId}' ({best.Asset.Version}).");
            }
        }
        attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CatalogExact, "miss",
            "No approved catalog asset satisfies category, compatibility and budget constraints."));

        // 2. Visual/functional alternative from the approved catalog.
        if (requirement.AllowAlternative)
        {
            AssetDescriptor? alternative = TryAlternative(requirement);
            if (alternative is not null)
            {
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CatalogAlternative, "selected",
                    "Approved compatible alternative.", alternative.AssetId));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.CatalogAlternative, alternative, null,
                    RequiresHumanApproval: false, PendingPlaceholder: false, attempts,
                    $"Selected approved alternative '{alternative.AssetId}' ({alternative.Version}).");
            }
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CatalogAlternative, "miss",
                "No approved visual/functional alternative."));
        }
        else
        {
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CatalogAlternative, "skipped",
                "Alternative search disabled by requirement."));
        }

        // 3. Adapt an existing approved asset.
        if (requirement.AllowAdaptation)
        {
            AssetDescriptor? source = FindAdaptationSource(requirement);
            if (source is not null)
            {
                AssetDescriptor adapted = AssetAdapter.Adapt(requirement, source, now);
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.AdaptExisting, "candidate",
                    "Adapted existing asset metadata; requires validation and approval.", source.AssetId));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.AdaptExisting, adapted, null,
                    RequiresHumanApproval: true, PendingPlaceholder: false, attempts,
                    $"Prepared adaptation from '{source.AssetId}' as '{adapted.AssetId}'.");
            }
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.AdaptExisting, "miss",
                "No approved source asset available to adapt."));
        }
        else
        {
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.AdaptExisting, "skipped",
                "Adaptation disabled by requirement."));
        }

        // 4. Combine approved modular pieces.
        if (requirement.AllowModularComposition)
        {
            if (_composer.TryCompose(requirement, _catalog, now, out AssetDescriptor? composite, out string composeReason) &&
                composite is not null)
            {
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CombineModular, "candidate",
                    composeReason));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.CombineModular, composite, null,
                    RequiresHumanApproval: true, PendingPlaceholder: false, attempts,
                    composeReason);
            }
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CombineModular, "miss", composeReason));
        }
        else
        {
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.CombineModular, "skipped",
                "Modular composition disabled by requirement."));
        }

        // 5. Deterministic procedural Unity generation (through ROH.WorldBuilder).
        if (requirement.AllowProceduralGeneration)
        {
            AssetGenerationPlan proceduralPlan = BuildProceduralPlan(requirement);
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.ProceduralGeneration, "selected",
                "Deterministic ROH.WorldBuilder procedural generation plan prepared."));
            return new AssetResolutionResult(requirement, AssetResolutionStrategy.ProceduralGeneration, null,
                proceduralPlan, RequiresHumanApproval: true, PendingPlaceholder: false, attempts,
                "No approved asset or adaptation available; queued deterministic procedural generation.");
        }
        attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.ProceduralGeneration, "skipped",
            "Procedural generation disabled by requirement."));

        // 6. Optional headless Blender generation.
        if (requirement.AllowBlender && _options.AllowBlenderGeneration)
        {
            BlenderAvailability availability = await _blender.DetectAsync(token).ConfigureAwait(false);
            if (availability.Available)
            {
                AssetGenerationPlan blenderPlan = BuildBlenderPlan(requirement);
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.BlenderGeneration, "selected",
                    availability.Reason));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.BlenderGeneration, null,
                    blenderPlan, RequiresHumanApproval: true, PendingPlaceholder: false, attempts,
                    "Queued optional Blender generation.");
            }
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.BlenderGeneration, "unavailable",
                availability.Reason));
        }
        else
        {
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.BlenderGeneration, "skipped",
                "Blender generation not enabled for this requirement or host."));
        }

        // 7. Generic authorized external AI provider (disabled unless explicitly configured).
        if (requirement.AllowExternalProvider && _options.AllowExternalProviders)
        {
            IExternalAssetProvider? provider = _externalProviders.FindAuthorized(
                requirement.Category, _options.AllowPaidExternalProviders);
            if (provider is not null)
            {
                AssetGenerationPlan externalPlan = BuildExternalPlan(requirement, provider.ProviderId);
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.ExternalProvider, "selected",
                    "Authorized external provider '" + provider.ProviderId + "'."));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.ExternalProvider, null,
                    externalPlan, RequiresHumanApproval: true, PendingPlaceholder: false, attempts,
                    "Queued authorized external provider generation.");
            }
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.ExternalProvider, "unavailable",
                "No authorized external provider supports the request (paid services require explicit authorization)."));
        }
        else
        {
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.ExternalProvider, "skipped",
                "External providers disabled by requirement or host configuration."));
        }

        // 8. Licensed external search (read-only discovery; disabled by default).
        if (_options.AllowLicensedExternalSearch && _licensedSearch.IsEnabled)
        {
            IReadOnlyList<AssetDescriptor> found = await _licensedSearch.SearchAsync(requirement, token).ConfigureAwait(false);
            AssetDescriptor? candidate = found.FirstOrDefault(a => a.License.RedistributionAllowed);
            if (candidate is not null)
            {
                attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.LicensedExternalSearch, "candidate",
                    "Discovered redistributable external asset; requires license, validation and approval.", candidate.AssetId));
                return new AssetResolutionResult(requirement, AssetResolutionStrategy.LicensedExternalSearch, candidate, null,
                    RequiresHumanApproval: true, PendingPlaceholder: false, attempts,
                    $"Licensed external search returned '{candidate.AssetId}'; pending validation/approval.");
            }
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.LicensedExternalSearch, "miss",
                "Licensed external search returned no compatible redistributable asset."));
        }
        else
        {
            attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.LicensedExternalSearch, "skipped",
                "Licensed external search disabled."));
        }

        // 9. Approved placeholder or pending request.
        AssetDescriptor? placeholder = null;
        if (requirement.AllowPlaceholder)
        {
            IReadOnlyList<AssetSearchHit> placeholderHits = _catalog.Search(new AssetSearchQuery(
                Category: "placeholder",
                Biome: requirement.Biome,
                Race: requirement.Race,
                Style: requirement.Style,
                Limit: 1));
            if (placeholderHits.Count == 0)
            {
                placeholderHits = _catalog.Search(new AssetSearchQuery(
                    RequiredTags: ["placeholder"], Text: requirement.Category, Limit: 1));
            }
            placeholder = placeholderHits.Count > 0 ? placeholderHits[0].Asset : null;
        }
        attempts.Add(new AssetResolutionAttempt(AssetResolutionStrategy.PendingPlaceholder,
            placeholder is null ? "pending" : "placeholder",
            placeholder is null
                ? "No resolution available; request remains pending for a human artist/developer."
                : "Approved placeholder '" + placeholder.AssetId + "' selected while the real asset is pending."));
        return new AssetResolutionResult(requirement, AssetResolutionStrategy.PendingPlaceholder, placeholder, null,
            RequiresHumanApproval: true, PendingPlaceholder: true, attempts,
            placeholder is null
                ? "Asset remains pending; no approved placeholder exists."
                : "Using approved placeholder while request is pending.");
    }

    private AssetDescriptor? TryAlternative(AssetRequirement requirement)
    {
        AssetSearchQuery[] variants =
        [
            new(Category: requirement.Category, Biome: requirement.Biome, Race: requirement.Race, Style: requirement.Style,
                RequireColliders: requirement.RequireColliders ? true : null, MinLods: requirement.MinLods > 0 ? requirement.MinLods : null,
                MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5),
            new(Category: requirement.Category, Biome: requirement.Biome, Race: requirement.Race,
                RequireColliders: requirement.RequireColliders ? true : null, MinLods: requirement.MinLods > 0 ? requirement.MinLods : null,
                MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5),
            new(Category: requirement.Category, Biome: requirement.Biome,
                MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5),
            new(Category: requirement.Category,
                MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5)
        ];
        foreach (AssetSearchQuery variant in variants)
        {
            IReadOnlyList<AssetSearchHit> hits = _catalog.Search(variant);
            if (hits.Count > 0) return hits[0].Asset;
        }
        return null;
    }

    private AssetDescriptor? FindAdaptationSource(AssetRequirement requirement)
    {
        AssetSearchQuery[] variants =
        [
            new(Category: requirement.Category, Text: string.Join(" ", requirement.Tags), Biome: requirement.Biome,
                Race: requirement.Race, MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5),
            new(Category: requirement.Category, Text: requirement.Subcategory,
                MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5),
            new(Category: requirement.Category,
                MaxTriangles: requirement.MaxTriangles, MaxDimensions: requirement.MaxDimensions, Limit: 5)
        ];
        foreach (AssetSearchQuery variant in variants)
        {
            IReadOnlyList<AssetSearchHit> hits = _catalog.Search(variant);
            if (hits.Count > 0) return hits[0].Asset;
        }
        return null;
    }

    public AssetGenerationPlan BuildProceduralPlan(AssetRequirement requirement)
    {
        ProceduralAssetKind kind = ResolveKind(requirement);
        (float width, float height, float depth) = DefaultDimensions(kind);
        if (requirement.MaxDimensions is AssetDimension max)
        {
            width = Math.Min(width, max.Width);
            height = Math.Min(height, max.Height);
            depth = Math.Min(depth, max.Depth);
        }
        int seed = StableSeed(requirement);
        return new AssetGenerationPlan(
            AssetResolutionStrategy.ProceduralGeneration,
            "ROH.WorldBuilder.Procedural." + ProceduralAssetFactory.KindToken(kind) + ".v1",
            kind,
            requirement.Category,
            requirement.Subcategory,
            requirement.Biome,
            requirement.Race,
            requirement.Style,
            seed,
            width,
            height,
            depth,
            Complexity: 0.5f,
            LodCount: Math.Clamp(Math.Max(2, requirement.MinLods), 1, 4),
            TextureResolution: 64);
    }

    private AssetGenerationPlan BuildBlenderPlan(AssetRequirement requirement)
    {
        AssetGenerationPlan procedural = BuildProceduralPlan(requirement);
        return procedural with
        {
            Strategy = AssetResolutionStrategy.BlenderGeneration,
            GeneratorId = "Blender." + BlenderCliAssetProvider.AllowedScriptName,
            Parameters = new Dictionary<string, string> { ["script"] = BlenderCliAssetProvider.AllowedScriptName }
        };
    }

    private AssetGenerationPlan BuildExternalPlan(AssetRequirement requirement, string providerId)
    {
        AssetGenerationPlan procedural = BuildProceduralPlan(requirement);
        return procedural with
        {
            Strategy = AssetResolutionStrategy.ExternalProvider,
            GeneratorId = providerId,
            Parameters = new Dictionary<string, string> { ["provider"] = providerId }
        };
    }

    public static ProceduralAssetKind ResolveKind(AssetRequirement requirement)
    {
        ProceduralAssetKind? fromSub = ProceduralAssetFactory.ParseKind(requirement.Subcategory);
        if (fromSub.HasValue) return fromSub.Value;
        ProceduralAssetKind? fromCategory = ProceduralAssetFactory.ParseKind(requirement.Category);
        if (fromCategory.HasValue) return fromCategory.Value;
        switch (AssetSemanticNormalizer.Token(requirement.Category))
        {
            case "rock": return ProceduralAssetKind.Rock;
            case "vegetation": return ProceduralAssetKind.Bush;
            case "terrain-feature": return ProceduralAssetKind.Volcano;
            case "lava": return ProceduralAssetKind.LavaRiver;
            case "infrastructure": return ProceduralAssetKind.Road;
            case "architecture": return ProceduralAssetKind.House;
            case "material": return ProceduralAssetKind.GroundMaterial;
            default: return ProceduralAssetKind.Rock;
        }
    }

    public static (float Width, float Height, float Depth) DefaultDimensions(ProceduralAssetKind kind) =>
        kind switch
        {
            ProceduralAssetKind.Rock => (2.4f, 1.8f, 2.2f),
            ProceduralAssetKind.Mineral => (1.6f, 2.4f, 1.6f),
            ProceduralAssetKind.Tree => (4.5f, 7f, 4.5f),
            ProceduralAssetKind.Bush => (2f, 1.4f, 2f),
            ProceduralAssetKind.Roots => (3f, 1.4f, 3f),
            ProceduralAssetKind.Plant => (1.2f, 1.5f, 1.2f),
            ProceduralAssetKind.Volcano => (40f, 18f, 40f),
            ProceduralAssetKind.Crater => (24f, 6f, 24f),
            ProceduralAssetKind.LavaRiver => (24f, 0.6f, 6f),
            ProceduralAssetKind.LavaLake => (18f, 0.5f, 18f),
            ProceduralAssetKind.Road => (24f, 0.2f, 5f),
            ProceduralAssetKind.Bridge => (18f, 4f, 5f),
            ProceduralAssetKind.Cave => (14f, 5f, 5f),
            ProceduralAssetKind.Tunnel => (14f, 4f, 4f),
            ProceduralAssetKind.Wall => (4f, 3f, 1f),
            ProceduralAssetKind.Floor => (4f, 0.3f, 4f),
            ProceduralAssetKind.Roof => (4f, 1.8f, 4f),
            ProceduralAssetKind.Tower => (5f, 10f, 5f),
            ProceduralAssetKind.Rampart => (8f, 4f, 1.2f),
            ProceduralAssetKind.House => (8f, 5.5f, 8f),
            ProceduralAssetKind.GroundMaterial => (16f, 0.05f, 16f),
            ProceduralAssetKind.Texture => (4f, 0.05f, 4f),
            _ => (2f, 2f, 2f)
        };

    public static int StableSeed(AssetRequirement requirement)
    {
        string key = string.Join("|", requirement.RequirementId, requirement.Category, requirement.Subcategory,
            requirement.Biome, requirement.Race, requirement.Style, string.Join(",", requirement.Tags));
        uint hash = 2166136261u;
        foreach (char c in key)
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return (int)(hash & 0x7FFFFFFF);
    }

    private static void ValidateRequirement(AssetRequirement requirement)
    {
        if (requirement is null) throw new ArgumentNullException(nameof(requirement));
        if (string.IsNullOrWhiteSpace(requirement.RequirementId) || requirement.RequirementId.Length > 96)
            throw new ArgumentException("RequirementId is required (max 96 chars).", nameof(requirement));
        if (string.IsNullOrWhiteSpace(requirement.Category) || requirement.Category.Length > 64)
            throw new ArgumentException("Category is required.", nameof(requirement));
        if (string.IsNullOrWhiteSpace(requirement.Subcategory) || requirement.Subcategory.Length > 64)
            throw new ArgumentException("Subcategory is required.", nameof(requirement));
        if (requirement.Tags is null)
            throw new ArgumentException("Tags collection is required.", nameof(requirement));
        if (requirement.MaxTriangles is <= 0)
            throw new ArgumentOutOfRangeException(nameof(requirement), "MaxTriangles must be positive.");
        if (requirement.MinLods is < 0 or > 4)
            throw new ArgumentOutOfRangeException(nameof(requirement), "MinLods must be within 0..4.");
        if (requirement.MaxDimensions is not null && !requirement.MaxDimensions.IsValid)
            throw new ArgumentException("MaxDimensions must be finite and positive.", nameof(requirement));
    }
}
