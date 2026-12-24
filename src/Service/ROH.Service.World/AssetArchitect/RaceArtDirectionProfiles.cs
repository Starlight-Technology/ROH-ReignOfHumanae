using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

/// <summary>
/// Configurable race art-direction references. These are deterministic
/// defaults intended to be overridden by Rodrigo/art direction; they do not
/// declare new canonical lore.
/// </summary>
public sealed record RaceArtDirectionProfile(
    string Race,
    string DisplayName,
    IReadOnlyList<string> PreferredBiomes,
    IReadOnlyList<string> StyleIds,
    IReadOnlyList<string> SemanticKeywords,
    IReadOnlyList<string> BaseMaterials,
    IReadOnlyList<string> AccentMaterials,
    IReadOnlyDictionary<string, float> ProceduralPaletteBias)
{
    public static RaceArtDirectionProfile DemonDefault() => new(
        "demon",
        "Demon",
        ["volcanic", "ashland", "badlands"],
        ["obsidian-fortress", "magma-forge"],
        ["obsidian", "basalt", "magma", "lava", "volcanic", "charred"],
        ["obsidian", "basalt"],
        ["magma", "ember"],
        new Dictionary<string, float> { ["emission"] = 0.8f, ["roughness"] = 0.55f });

    public static RaceArtDirectionProfile ElvenDefault() => new(
        "elven",
        "Elven",
        ["forest", "grove", "temperate"],
        ["organic-grove", "living-wood"],
        ["lush", "organic", "wood", "leaf", "forest", "nature"],
        ["wood", "living-bark"],
        ["moss", "leaf"],
        new Dictionary<string, float> { ["emission"] = 0.05f, ["roughness"] = 0.65f });

    public static RaceArtDirectionProfile DwarvenDefault() => new(
        "dwarven",
        "Dwarven",
        ["mountain", "subterranean", "cavern"],
        ["stone-forge", "dwarven-delving"],
        ["stone", "metal", "ore", "mine", "forge", "granite"],
        ["granite", "iron"],
        ["hammered-steel", "gold-vein"],
        new Dictionary<string, float> { ["emission"] = 0.1f, ["roughness"] = 0.4f });

    public static RaceArtDirectionProfile HumanDefault() => new(
        "human",
        "Human",
        ["temperate", "plains", "farmland"],
        ["medieval-village", "stone-wood"],
        ["medieval", "wood", "stone", "farm", "village", "castle"],
        ["oak", "limestone"],
        ["terracotta", "iron"],
        new Dictionary<string, float> { ["emission"] = 0.0f, ["roughness"] = 0.6f });
}

public static class RaceArtDirectionCatalog
{
    private static readonly IReadOnlyDictionary<string, RaceArtDirectionProfile> Profiles =
        new Dictionary<string, RaceArtDirectionProfile>(StringComparer.OrdinalIgnoreCase)
        {
            ["demon"] = RaceArtDirectionProfile.DemonDefault(),
            ["elven"] = RaceArtDirectionProfile.ElvenDefault(),
            ["elf"] = RaceArtDirectionProfile.ElvenDefault(),
            ["dwarven"] = RaceArtDirectionProfile.DwarvenDefault(),
            ["dwarf"] = RaceArtDirectionProfile.DwarvenDefault(),
            ["human"] = RaceArtDirectionProfile.HumanDefault()
        };

    public static IReadOnlyList<RaceArtDirectionProfile> All =>
        Profiles.Values.GroupBy(p => p.Race, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();

    public static RaceArtDirectionProfile Resolve(string? race)
    {
        string key = AssetSemanticNormalizer.Token(race);
        return Profiles.TryGetValue(key, out RaceArtDirectionProfile? profile)
            ? profile
            : new RaceArtDirectionProfile(
                key.Length > 0 ? key : "generic",
                key.Length > 0 ? key : "Generic",
                [],
                ["default"],
                [],
                ["neutral"],
                [],
                new Dictionary<string, float>());
    }
}

public sealed record ProceduralGenerationOutcome(ProceduralAssetOutput Output, AssetDescriptor Descriptor);

public sealed class WorldBuilderProceduralAssetProvider : IProceduralAssetProvider
{
    public ProceduralAssetOutput Generate(AssetGenerationPlan plan)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (plan.Strategy != AssetResolutionStrategy.ProceduralGeneration)
            throw new InvalidOperationException("Provider only accepts procedural generation plans.");
        ProceduralAssetKind kind = plan.ProceduralKind ??
            ProceduralAssetFactory.ParseKind(plan.Subcategory) ??
            ProceduralAssetFactory.ParseKind(plan.Category) ??
            throw new InvalidOperationException($"No deterministic generator for category '{plan.Category}' / subcategory '{plan.Subcategory}'.");

        ProceduralAssetSpec spec = new ProceduralAssetSpec
        {
            Kind = kind,
            Biome = string.IsNullOrWhiteSpace(plan.Biome) ? "temperate" : plan.Biome,
            Race = string.IsNullOrWhiteSpace(plan.Race) ? "human" : plan.Race,
            Style = string.IsNullOrWhiteSpace(plan.Style) ? "default" : plan.Style,
            Seed = plan.Seed,
            Width = plan.Width,
            Height = plan.Height,
            Depth = plan.Depth,
            Complexity = plan.Complexity,
            TextureResolution = plan.TextureResolution,
            LodCount = plan.LodCount
        };
        return ProceduralAssetFactory.Generate(spec);
    }

    public static ProceduralGenerationOutcome BuildOutcome(ProceduralAssetOutput output, DateTime nowUtc)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));
        List<AssetMaterialRef> materials = output.Materials.Select(m => new AssetMaterialRef(
            m.Name, m.Shader, m.BaseColorHex, m.Metallic, m.Smoothness,
            m.EmissionColorHex, m.EmissionIntensity, m.DoubleSided,
            string.IsNullOrWhiteSpace(m.TextureSetId) ? null : m.TextureSetId,
            output.Textures.Count > 0 ? output.Textures.Max(t => t.Width) : 0,
            output.Textures.Count > 0 ? output.Textures[0].Compression : "BC7")).ToList();

        List<AssetTextureRef> textures = output.Textures.Select(t => new AssetTextureRef(
            t.Name, t.Width, t.Height, "RGBA32", t.Compression,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(t.Rgba)).ToLowerInvariant())).ToList();

        List<AssetLodRef> lods = output.Lods.Select((mesh, index) => new AssetLodRef(
            index, $"procedural://{output.AssetId}/lod{index}", mesh.TriangleCount,
            index == 0 ? output.Collider.Kind : string.Empty)).ToList();

        long byteSize = output.Lods.Sum(m => (long)m.Vertices.Count * 12 + (long)m.Triangles.Count * 4) +
                        output.Textures.Sum(t => (long)t.Rgba.Length);

        AssetDescriptor draft = new AssetDescriptor(
            output.AssetId,
            output.Name,
            output.Description,
            output.Category,
            output.Subcategory,
            output.SemanticTags.ToArray(),
            output.CompatibleBiomes.ToArray(),
            output.CompatibleRaces.ToArray(),
            output.CompatibleStyles.ToArray(),
            new AssetDimension(output.Width, output.Height, output.Depth),
            output.TriangleCount,
            materials,
            textures,
            lods,
            output.Collider is not null && !string.Equals(output.Collider.Kind, "None", StringComparison.OrdinalIgnoreCase),
            output.Dependencies.ToArray(),
            new AssetLicense(output.Origin, output.LicenseId, output.Attribution, true),
            output.Version,
            new AssetIntegrity("SHA-256", new string('0', 64), byteSize),
            AssetValidationStatus.Unvalidated,
            AssetPublicationStatus.Draft,
            $"assets/procedural/{output.AssetId}",
            null,
            AssetSourceKind.Procedural,
            HasValidNormals: output.HasValidNormals,
            HasValidUvs: output.HasValidUvs,
            ContentFiles: Array.Empty<string>(),
            HasEmbeddedScripts: false,
            CreatedUtc: nowUtc,
            UpdatedUtc: nowUtc);

        string previewSvg = output.Lods.Count > 0
            ? AssetPreviewRenderer.RenderMeshSvg(output.Lods[0], output.Materials.FirstOrDefault(), output.Name)
            : AssetPreviewRenderer.RenderDescriptorSvg(draft);
        draft = draft with { PreviewSvg = previewSvg };
        string hash = AssetIntegrityCalculator.ComputeGeneratedArtifactHash(draft, output.Lods, output.Textures);
        AssetDescriptor final = draft with { Integrity = new AssetIntegrity("SHA-256", hash, byteSize) };
        return new ProceduralGenerationOutcome(output, final);
    }
}
