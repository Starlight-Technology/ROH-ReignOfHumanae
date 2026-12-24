using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ROH.Service.World.AssetArchitect;

/// <summary>
/// Produces deterministic composite descriptors from approved modular catalog
/// pieces (walls/floors/roofs/towers). It never creates binary asset files:
/// the composition recipe is recorded for the Unity editor importer and the
/// resulting descriptor must still pass validation and human approval.
/// </summary>
public sealed class ModularAssetComposer
{
    public bool TryCompose(
        AssetRequirement requirement,
        AssetCatalog catalog,
        DateTime nowUtc,
        out AssetDescriptor? composite,
        out string reason)
    {
        composite = null;
        reason = string.Empty;
        if (requirement is null) throw new ArgumentNullException(nameof(requirement));
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));

        string category = AssetSemanticNormalizer.Token(requirement.Category);
        string subcategory = AssetSemanticNormalizer.Token(requirement.Subcategory);
        string[] requiredParts = RecipeFor(category, subcategory);
        if (requiredParts.Length == 0)
        {
            reason = "No modular recipe for requested category/subcategory.";
            return false;
        }

        var selected = new List<AssetDescriptor>();
        var partQueries = new List<object>();
        foreach (string part in requiredParts)
        {
            IReadOnlyList<AssetSearchHit> hits = catalog.Search(new AssetSearchQuery(
                Category: "architecture",
                Subcategory: part,
                RequiredTags: ["modular"],
                Biome: requirement.Biome,
                Race: requirement.Race,
                Style: requirement.Style,
                MaxTriangles: requirement.MaxTriangles,
                RequireColliders: requirement.RequireColliders ? true : null,
                Limit: 3));
            if (hits.Count == 0)
            {
                reason = $"Missing approved modular part '{part}' for {requirement.Race}/{requirement.Biome}/{requirement.Style}.";
                return false;
            }
            AssetDescriptor chosen = hits[0].Asset;
            selected.Add(chosen);
            partQueries.Add(new { part, assetId = chosen.AssetId, version = chosen.Version });
        }

        float width = selected.Max(p => p.Dimensions.Width);
        float height = selected.Sum(p => p.Dimensions.Height);
        float depth = selected.Max(p => p.Dimensions.Depth);
        List<AssetMaterialRef> materials = selected.SelectMany(p => p.Materials)
            .GroupBy(m => m.Name + "|" + m.Shader, StringComparer.Ordinal)
            .Select(g => g.First()).Take(4).ToList();
        List<AssetTextureRef> textures = selected.SelectMany(p => p.Textures)
            .GroupBy(t => t.Name, StringComparer.Ordinal)
            .Select(g => g.First()).Take(8).ToList();
        int triangles = selected.Sum(p => p.TriangleCount);
        int lodCount = selected.Min(p => Math.Max(1, p.Lods.Count));
        List<AssetLodRef> lods = new();
        for (int level = 0; level < lodCount; level++)
        {
            int levelTriangles = 0;
            foreach (AssetDescriptor part in selected)
            {
                AssetLodRef? lod = part.Lods.FirstOrDefault(l => l.Level == level) ?? part.Lods[^1];
                levelTriangles += lod.Triangles;
            }
            lods.Add(new AssetLodRef(level, $"modular://{requirement.RequirementId}/lod{level}", levelTriangles,
                level == 0 ? "Convex" : string.Empty));
        }

        string planJson = JsonSerializer.Serialize(new
        {
            recipe = subcategory,
            biome = AssetSemanticNormalizer.Token(requirement.Biome),
            race = AssetSemanticNormalizer.Token(requirement.Race),
            style = AssetSemanticNormalizer.Token(requirement.Style),
            parts = partQueries,
            combinedDimensions = new { width, height, depth },
            triangleCount = triangles
        });
        string planHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(planJson))).ToLowerInvariant();
        string assetId = "roh-modular-" + AssetSemanticNormalizer.Token(subcategory) + "-" +
                         AssetSemanticNormalizer.Token(requirement.Biome, "any") + "-" +
                         AssetSemanticNormalizer.Token(requirement.Race, "any") + "-" + planHash.Substring(0, 10);
        if (assetId.Length > 96) assetId = assetId.Substring(0, 96);

        bool allOriginal = selected.All(p => string.Equals(p.License.LicenseId, "ROH-Original", StringComparison.OrdinalIgnoreCase) &&
                                             p.License.RedistributionAllowed);
        string licenseId = allOriginal ? "ROH-Original" : "ROH-Approved";
        bool redistributionAllowed = selected.All(p => p.License.RedistributionAllowed);
        string attribution = string.Join("; ", selected.Select(p => p.License.Attribution).Distinct());

        var tags = new HashSet<string>(StringComparer.Ordinal) { "modular", "composite", "architecture" };
        foreach (string tag in selected.SelectMany(p => p.SemanticTags)) tags.Add(tag);

        composite = new AssetDescriptor(
            assetId,
            "Assembled " + subcategory,
            $"Modular composition of {selected.Count} approved kit pieces for {requirement.Race}/{requirement.Biome}.",
            "architecture",
            subcategory,
            tags.OrderBy(t => t, StringComparer.Ordinal).ToArray(),
            [AssetSemanticNormalizer.Token(requirement.Biome)],
            [AssetSemanticNormalizer.Token(requirement.Race)],
            [AssetSemanticNormalizer.Token(requirement.Style)],
            new AssetDimension(width, height, depth),
            triangles,
            materials,
            textures,
            lods,
            HasColliders: true,
            selected.Select(p => p.AssetId).ToArray(),
            new AssetLicense("ROH.ModularComposition", licenseId, attribution, redistributionAllowed),
            "1.0.0",
            new AssetIntegrity("SHA-256", planHash, Encoding.UTF8.GetByteCount(planJson)),
            AssetValidationStatus.Unvalidated,
            AssetPublicationStatus.Draft,
            $"assets/modular/{assetId}",
            null,
            AssetSourceKind.ModularComposite,
            HasValidNormals: true,
            HasValidUvs: true,
            ContentFiles: Array.Empty<string>(),
            HasEmbeddedScripts: false,
            CompositionPlanJson: planJson,
            CreatedUtc: nowUtc,
            UpdatedUtc: nowUtc);

        reason = $"Composed {selected.Count} modular pieces ({string.Join(", ", selected.Select(p => p.AssetId))}).";
        return true;
    }

    private static string[] RecipeFor(string category, string subcategory)
    {
        if (category == "architecture")
        {
            if (subcategory is "house" or "building" or "house-basic") return ["floor", "wall", "roof"];
            if (subcategory is "tower" or "tower-watch") return ["floor", "wall", "tower"];
            if (subcategory is "rampart" or "wall") return ["wall"];
        }
        if (category == "infrastructure")
        {
            if (subcategory == "bridge") return ["floor", "wall"];
            if (subcategory == "road") return ["floor"];
        }
        return [];
    }
}

/// <summary>
/// Adapts an existing approved asset into a derived, deterministic descriptor
/// (scale, palette style, tags) without touching original files. The derived
/// descriptor requires its own validation and approval before use.
/// </summary>
public sealed class AssetAdapter
{
    public static AssetDescriptor Adapt(AssetRequirement requirement, AssetDescriptor source, DateTime nowUtc)
    {
        if (requirement is null) throw new ArgumentNullException(nameof(requirement));
        if (source is null) throw new ArgumentNullException(nameof(source));
        string biome = AssetSemanticNormalizer.Token(requirement.Biome);
        string race = AssetSemanticNormalizer.Token(requirement.Race);
        string style = AssetSemanticNormalizer.Token(requirement.Style);
        float width = source.Dimensions.Width;
        float height = source.Dimensions.Height;
        float depth = source.Dimensions.Depth;
        if (requirement.MaxDimensions is AssetDimension max)
        {
            if (width > max.Width) width = max.Width;
            if (height > max.Height) height = max.Height;
            if (depth > max.Depth) depth = max.Depth;
        }
        var tags = new HashSet<string>(source.SemanticTags.Select(t => AssetSemanticNormalizer.Token(t)), StringComparer.Ordinal);
        tags.Add("adapted");
        foreach (string tag in requirement.Tags) tags.Add(AssetSemanticNormalizer.Token(tag));
        if (biome.Length > 0) tags.Add(biome);
        if (race.Length > 0) tags.Add(race);
        foreach (string token in AssetSemanticSynonyms.Expand([biome, race, style])) tags.Add(token);

        string adaptationKey = string.Join("|", source.AssetId, source.Version, biome, race, style,
            width.ToString("0.###"), height.ToString("0.###"), depth.ToString("0.###"),
            string.Join(",", tags.OrderBy(t => t, StringComparer.Ordinal)));
        string adaptationHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(adaptationKey))).ToLowerInvariant();
        string assetId = "roh-adapt-" + AssetSemanticNormalizer.Token(requirement.Subcategory, "asset") + "-" +
                         AssetSemanticNormalizer.Token(biome, "any") + "-" +
                         AssetSemanticNormalizer.Token(race, "any") + "-" + adaptationHash.Substring(0, 10);
        if (assetId.Length > 96) assetId = assetId.Substring(0, 96);

        string paletteHex = race switch
        {
            "demon" => "#2A211E",
            "elven" or "elf" => "#4F7240",
            "dwarven" or "dwarf" => "#6E7378",
            _ => "#806A4E"
        };
        List<AssetMaterialRef> materials = source.Materials.Select(m => m with
        {
            BaseColorHex = biome == "volcanic" || race == "demon" ? paletteHex : m.BaseColorHex,
            EmissionColorHex = race == "demon" && (requirement.Category is "lava" or "rock") ? "#A63A12" : m.EmissionColorHex,
            EmissionIntensity = race == "demon" && requirement.Category == "lava" ? Math.Max(2.5f, m.EmissionIntensity) : m.EmissionIntensity
        }).ToList();
        if (materials.Count == 0)
            materials.Add(new AssetMaterialRef("adapted_mat", "HDRP/Lit", paletteHex, 0.1f, 0.4f));

        int triangles = source.TriangleCount;
        List<AssetLodRef> lods = source.Lods.Select((l, i) => l with { MeshRef = $"adapted://{assetId}/lod{i}" }).ToList();
        if (lods.Count == 0)
            lods.Add(new AssetLodRef(0, $"adapted://{assetId}/lod0", triangles,
                requirement.RequireColliders || source.HasColliders ? "Convex" : string.Empty));

        var descriptor = new AssetDescriptor(
            assetId,
            source.Name + " (" + (style.Length > 0 ? style : race) + " adaptation)",
            "Adapted from " + source.AssetId + " v" + source.Version + " for " + biome + "/" + race + ".",
            requirement.Category,
            requirement.Subcategory,
            tags.OrderBy(t => t, StringComparer.Ordinal).ToArray(),
            [biome],
            [race],
            [style],
            new AssetDimension(width, height, depth),
            triangles,
            materials,
            source.Textures.Select(t => t with { Name = assetId + "_" + t.Name }).ToArray(),
            lods,
            HasColliders: source.HasColliders || requirement.RequireColliders,
            Dependencies: [source.AssetId],
            new AssetLicense(source.License.Origin, source.License.LicenseId,
                source.License.Attribution + " adapted by ROH Asset Architect", source.License.RedistributionAllowed),
            "1.0.0",
            new AssetIntegrity("SHA-256", adaptationHash, Encoding.UTF8.GetByteCount(adaptationKey)),
            AssetValidationStatus.Unvalidated,
            AssetPublicationStatus.Draft,
            $"assets/adapted/{assetId}",
            null,
            AssetSourceKind.Adapted,
            SourceAssetId: source.AssetId,
            HasValidNormals: source.HasValidNormals,
            HasValidUvs: source.HasValidUvs,
            ContentFiles: Array.Empty<string>(),
            HasEmbeddedScripts: false,
            CreatedUtc: nowUtc,
            UpdatedUtc: nowUtc);
        return descriptor;
    }
}
