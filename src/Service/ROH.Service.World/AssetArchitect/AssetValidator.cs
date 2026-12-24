using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

public sealed record AssetCategoryLimit(
    int MaxTriangles,
    float MaxDimensionMeters,
    int MaxMaterials,
    int MaxTextureResolution,
    double MaxEstimatedVramMb,
    int MinLods = 1,
    bool RequireColliders = false);

/// <summary>
/// Configurable validation policy for asset approval. Defaults target the
/// project's RTX 3050 4 GB VRAM development workstation with generous safety
/// headroom so no single approved asset consumes a large share of GPU memory.
/// </summary>
public sealed class AssetValidationPolicy
{
    public string Version { get; init; } = "roh-asset-validation-v1";
    public int MaxTextureResolution { get; init; } = 2048;
    public int MaxMaterials { get; init; } = 4;
    public int MaxLods { get; init; } = 4;
    public float MaxDimensionMeters { get; init; } = 64f;
    public double DeviceVramBudgetMb { get; init; } = 4096;
    public double MaxAssetVramBudgetMb { get; init; } = 256;
    public bool RequireNormals { get; init; } = true;
    public bool RequireUvs { get; init; } = true;
    public bool RequireHdrpShaders { get; init; } = true;
    public bool RequireRedistributionRight { get; init; } = true;
    public bool RejectEmbeddedScripts { get; init; } = true;
    public IReadOnlySet<string> AllowedShaders { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "HDRP/Lit", "HDRP/Unlit", "HDRP/Hair", "HDRP/Decal", "HDRP/LayeredLit"
    };
    public IReadOnlySet<string> AllowedTextureCompressions { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "BC7", "BC6H", "BC5", "BC4", "DXT5", "DXT1", "ASTC", "ETC2"
    };
    public IReadOnlySet<string> AllowedLicenses { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ROH-Original", "ROH-Approved", "CC0", "CC-BY-4.0", "CC-BY-SA-4.0", "MIT", "Apache-2.0"
    };
    public IReadOnlySet<string> ForbiddenExtensions { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".so", ".dylib", ".bat", ".cmd", ".sh", ".ps1", ".py", ".js", ".cs",
        ".jar", ".msi", ".com", ".scr", ".vbs", ".php", ".rb", ".pl", ".app", ".apk"
    };
    public IReadOnlyDictionary<string, AssetCategoryLimit> CategoryLimits { get; init; } =
        new Dictionary<string, AssetCategoryLimit>(StringComparer.OrdinalIgnoreCase)
        {
            ["rock"] = new(12000, 32f, 3, 1024, 64, MinLods: 1, RequireColliders: true),
            ["vegetation"] = new(18000, 32f, 3, 1024, 64, MinLods: 2, RequireColliders: true),
            ["terrain_feature"] = new(30000, 64f, 4, 2048, 128, MinLods: 2, RequireColliders: true),
            ["lava"] = new(10000, 64f, 2, 1024, 64, MinLods: 1, RequireColliders: false),
            ["infrastructure"] = new(15000, 64f, 3, 1024, 64, MinLods: 2, RequireColliders: true),
            ["architecture"] = new(20000, 32f, 4, 2048, 128, MinLods: 2, RequireColliders: true),
            ["material"] = new(2000, 64f, 2, 2048, 96, MinLods: 1, RequireColliders: false),
            ["placeholder"] = new(4000, 32f, 2, 512, 32, MinLods: 1, RequireColliders: true),
            ["*"] = new(20000, 64f, 4, 2048, 128, MinLods: 1, RequireColliders: false)
        };

    public AssetCategoryLimit LimitFor(string category) =>
        CategoryLimits.TryGetValue(category ?? string.Empty, out AssetCategoryLimit? limit)
            ? limit
            : CategoryLimits["*"];

    public static AssetValidationPolicy Default() => new();
}

public sealed class AssetValidator
{
    private readonly TimeProvider _clock;
    private readonly AssetValidationPolicy _policy;

    public AssetValidationPolicy Policy => _policy;

    public AssetValidator(AssetValidationPolicy? policy = null, TimeProvider? clock = null)
    {
        _policy = policy ?? AssetValidationPolicy.Default();
        _clock = clock ?? TimeProvider.System;
    }

    public AssetValidationReport Validate(AssetValidationInput input)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        AssetDescriptor asset = input.Asset ?? throw new ArgumentException("Asset is required.", nameof(input));
        var issues = new List<AssetValidationIssue>();
        var checks = new List<string>();
        AssetCategoryLimit limit = _policy.LimitFor(asset.Category);

        CheckIdentityAndMetadata(asset, issues, checks);
        CheckGeometryAndBudgets(asset, input, limit, issues, checks);
        CheckCollidersAndLods(asset, limit, issues, checks);
        CheckMaterialsAndTextures(asset, limit, issues, checks);
        CheckGeneratedTextures(input, limit, issues, checks);
        CheckIntegrityAndLicense(asset, issues, checks);
        CheckDependenciesAndContent(asset, input, issues, checks);

        double vram = EstimateVramMb(asset, input);
        checks.Add("vram_budget");
        if (vram > Math.Min(_policy.MaxAssetVramBudgetMb, limit.MaxEstimatedVramMb))
        {
            issues.Add(new AssetValidationIssue("VRAM_BUDGET", "Error",
                $"Estimated VRAM {vram:0.00} MB exceeds per-asset budget {Math.Min(_policy.MaxAssetVramBudgetMb, limit.MaxEstimatedVramMb):0.00} MB."));
        }
        if (_policy.MaxAssetVramBudgetMb > _policy.DeviceVramBudgetMb)
        {
            issues.Add(new AssetValidationIssue("DEVICE_BUDGET_CONFIG", "Error",
                $"Per-asset VRAM budget {_policy.MaxAssetVramBudgetMb:0.##} MB exceeds device budget {_policy.DeviceVramBudgetMb:0.##} MB."));
        }
        else if (_policy.DeviceVramBudgetMb < 4096)
        {
            issues.Add(new AssetValidationIssue("DEVICE_BUDGET_CONFIG", "Warning",
                "Configured device VRAM budget is below the 4 GB development GPU baseline."));
        }

        bool passed = issues.All(i => !string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase));
        string policyFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_policy.Version)))
            .ToLowerInvariant().Substring(0, 8);
        string reportId = "val-" + AssetSemanticNormalizer.Token(asset.AssetId, "asset") + "-" +
                          AssetSemanticNormalizer.Token(asset.Version, "0") + "-" + policyFingerprint;
        return new AssetValidationReport(
            reportId,
            asset.AssetId,
            asset.Version,
            passed,
            issues,
            checks,
            Math.Round(vram, 3),
            asset.TriangleCount,
            asset.Materials.Count,
            _clock.GetUtcNow().UtcDateTime,
            _policy.Version);
    }

    private void CheckIdentityAndMetadata(AssetDescriptor asset, List<AssetValidationIssue> issues, List<string> checks)
    {
        checks.Add("identity");
        if (string.IsNullOrWhiteSpace(asset.AssetId) || asset.AssetId.Length > 96)
            issues.Add(new AssetValidationIssue("ASSET_ID_INVALID", "Error", "AssetId is required and must be at most 96 chars."));
        if (string.IsNullOrWhiteSpace(asset.Version) || !Version.TryParse(asset.Version, out _))
            issues.Add(new AssetValidationIssue("VERSION_INVALID", "Error", $"Asset version '{asset.Version}' is not a valid semantic version."));
        if (string.IsNullOrWhiteSpace(asset.Category) || string.IsNullOrWhiteSpace(asset.Subcategory))
            issues.Add(new AssetValidationIssue("CATEGORY_MISSING", "Error", "Category and subcategory are required."));
        if (string.IsNullOrWhiteSpace(asset.Name))
            issues.Add(new AssetValidationIssue("NAME_MISSING", "Error", "Asset name is required."));
    }

    private void CheckGeometryAndBudgets(
        AssetDescriptor asset,
        AssetValidationInput input,
        AssetCategoryLimit limit,
        List<AssetValidationIssue> issues,
        List<string> checks)
    {
        checks.Add("dimensions");
        if (!asset.Dimensions.IsValid)
        {
            issues.Add(new AssetValidationIssue("DIMENSIONS_INVALID", "Error", "Dimensions must be finite and positive."));
        }
        else
        {
            float maxAxis = Math.Max(asset.Dimensions.Width, Math.Max(asset.Dimensions.Height, asset.Dimensions.Depth));
            if (maxAxis > Math.Min(limit.MaxDimensionMeters, _policy.MaxDimensionMeters))
            {
                issues.Add(new AssetValidationIssue("SCALE_OUT_OF_RANGE", "Error",
                    $"Dimensions {asset.Dimensions.Width:0.##}x{asset.Dimensions.Height:0.##}x{asset.Dimensions.Depth:0.##} m exceed limit {Math.Min(limit.MaxDimensionMeters, _policy.MaxDimensionMeters):0.##} m."));
            }
        }

        checks.Add("triangle_budget");
        if (asset.TriangleCount <= 0)
            issues.Add(new AssetValidationIssue("GEOMETRY_MISSING", "Error", "Asset has no triangles."));
        else if (asset.TriangleCount > limit.MaxTriangles)
            issues.Add(new AssetValidationIssue("TRIANGLE_BUDGET", "Error",
                $"Triangle count {asset.TriangleCount} exceeds category budget {limit.MaxTriangles}."));

        checks.Add("geometry_integrity");
        if (_policy.RequireNormals && !asset.HasValidNormals)
            issues.Add(new AssetValidationIssue("GEOMETRY_NORMALS_MISSING", "Error", "Asset does not report valid normals."));
        if (_policy.RequireUvs && !asset.HasValidUvs)
            issues.Add(new AssetValidationIssue("GEOMETRY_UVS_MISSING", "Error", "Asset does not report valid UVs."));

        if (input.GeneratedMeshes is not null)
        {
            if (input.GeneratedMeshes.Count == 0)
            {
                issues.Add(new AssetValidationIssue("GEOMETRY_MISSING", "Error", "Generated mesh list is empty."));
            }
            for (int i = 0; i < input.GeneratedMeshes.Count; i++)
            {
                ProceduralMeshData mesh = input.GeneratedMeshes[i];
                string prefix = $"mesh[{i}]";
                if (mesh.Vertices.Count == 0 || mesh.TriangleCount == 0)
                    issues.Add(new AssetValidationIssue("GEOMETRY_MISSING", "Error", $"{prefix} has no vertices or triangles."));
                if (!mesh.HasOnlyFiniteData())
                    issues.Add(new AssetValidationIssue("GEOMETRY_NON_FINITE", "Error", $"{prefix} contains NaN or infinity."));
                if (!mesh.HasValidIndices())
                    issues.Add(new AssetValidationIssue("GEOMETRY_INDICES_INVALID", "Error", $"{prefix} has invalid triangle indices."));
                if (!mesh.HasValidNormals())
                    issues.Add(new AssetValidationIssue("GEOMETRY_NORMALS_MISSING", "Error", $"{prefix} has missing or non-unit normals."));
                if (!mesh.HasValidUvs())
                    issues.Add(new AssetValidationIssue("GEOMETRY_UVS_MISSING", "Error", $"{prefix} has missing UVs."));
                if (i == 0 && mesh.TriangleCount != asset.TriangleCount)
                    issues.Add(new AssetValidationIssue("GEOMETRY_TRIANGLE_MISMATCH", "Error",
                        $"LOD0 has {mesh.TriangleCount} triangles but descriptor reports {asset.TriangleCount}."));
            }
        }
    }

    private void CheckCollidersAndLods(
        AssetDescriptor asset,
        AssetCategoryLimit limit,
        List<AssetValidationIssue> issues,
        List<string> checks)
    {
        checks.Add("colliders");
        if ((limit.RequireColliders || asset.HasColliders) && !asset.HasColliders)
            issues.Add(new AssetValidationIssue("COLLIDER_MISSING", "Error", $"Category '{asset.Category}' requires a collider."));
        if (asset.HasColliders && asset.Lods.Count > 0 &&
            string.IsNullOrWhiteSpace(asset.Lods[0].ColliderKind) &&
            asset.ContentFiles is { Count: 0 })
        {
            // Collider flag alone is accepted; geometry source remains auditable through LOD metadata.
        }

        checks.Add("lods");
        if (asset.Lods.Count < Math.Max(1, limit.MinLods))
            issues.Add(new AssetValidationIssue("LOD_MISSING", "Error",
                $"Asset has {asset.Lods.Count} LOD(s); category '{asset.Category}' requires at least {Math.Max(1, limit.MinLods)}."));
        if (asset.Lods.Count > _policy.MaxLods)
            issues.Add(new AssetValidationIssue("LOD_BUDGET", "Error", $"Asset has {asset.Lods.Count} LODs; maximum is {_policy.MaxLods}."));
        int previousTriangles = int.MaxValue;
        for (int i = 0; i < asset.Lods.Count; i++)
        {
            AssetLodRef lod = asset.Lods[i];
            if (lod.Level != i)
                issues.Add(new AssetValidationIssue("LOD_LEVELS_NONCONTIGUOUS", "Error", $"LOD levels must start at 0 and be contiguous; found level {lod.Level} at index {i}."));
            if (lod.Triangles <= 0)
                issues.Add(new AssetValidationIssue("LOD_EMPTY", "Error", $"LOD {lod.Level} has no triangles."));
            if (lod.Triangles > previousTriangles)
                issues.Add(new AssetValidationIssue("LOD_TRIANGLES_INCREASING", "Error", $"LOD {lod.Level} has more triangles than the previous LOD."));
            previousTriangles = lod.Triangles;
        }
    }

    private void CheckMaterialsAndTextures(
        AssetDescriptor asset,
        AssetCategoryLimit limit,
        List<AssetValidationIssue> issues,
        List<string> checks)
    {
        checks.Add("materials");
        int maxMaterials = Math.Min(limit.MaxMaterials, _policy.MaxMaterials);
        if (asset.Materials.Count == 0)
            issues.Add(new AssetValidationIssue("MATERIAL_MISSING", "Error", "Asset has no materials."));
        if (asset.Materials.Count > maxMaterials)
            issues.Add(new AssetValidationIssue("MATERIAL_COUNT", "Error",
                $"Asset uses {asset.Materials.Count} materials; maximum for category '{asset.Category}' is {maxMaterials}."));
        foreach (AssetMaterialRef material in asset.Materials)
        {
            if (string.IsNullOrWhiteSpace(material.Name))
                issues.Add(new AssetValidationIssue("MATERIAL_NAME_MISSING", "Error", "Material name is required."));
            if (!IsHexColor(material.BaseColorHex))
                issues.Add(new AssetValidationIssue("MATERIAL_COLOR_INVALID", "Error", $"Material '{material.Name}' has invalid base color '{material.BaseColorHex}'."));
            if (!IsHexColor(material.EmissionColorHex))
                issues.Add(new AssetValidationIssue("MATERIAL_COLOR_INVALID", "Error", $"Material '{material.Name}' has invalid emission color '{material.EmissionColorHex}'."));
            if (!float.IsFinite(material.Metallic) || material.Metallic < 0f || material.Metallic > 1f ||
                !float.IsFinite(material.Smoothness) || material.Smoothness < 0f || material.Smoothness > 1f ||
                !float.IsFinite(material.EmissionIntensity) || material.EmissionIntensity < 0f)
                issues.Add(new AssetValidationIssue("MATERIAL_VALUES_INVALID", "Error", $"Material '{material.Name}' has out-of-range PBR values."));
            if (_policy.RequireHdrpShaders)
            {
                bool allowed = _policy.AllowedShaders.Contains(material.Shader ?? string.Empty) ||
                               (!string.IsNullOrWhiteSpace(material.Shader) &&
                                material.Shader.StartsWith("HDRP/", StringComparison.OrdinalIgnoreCase));
                if (!allowed)
                    issues.Add(new AssetValidationIssue("MATERIAL_SHADER_NOT_HDRP", "Error",
                        $"Material '{material.Name}' uses non-HDRP shader '{material.Shader}'."));
            }
            int textureRes = material.TextureResolution;
            if (textureRes > Math.Min(limit.MaxTextureResolution, _policy.MaxTextureResolution))
                issues.Add(new AssetValidationIssue("TEXTURE_RESOLUTION", "Error",
                    $"Material '{material.Name}' texture resolution {textureRes} exceeds limit {Math.Min(limit.MaxTextureResolution, _policy.MaxTextureResolution)}."));
        }

        checks.Add("textures");
        foreach (AssetTextureRef texture in asset.Textures)
        {
            if (texture.Width <= 0 || texture.Height <= 0 || texture.Width > Math.Min(limit.MaxTextureResolution, _policy.MaxTextureResolution) ||
                texture.Height > Math.Min(limit.MaxTextureResolution, _policy.MaxTextureResolution))
                issues.Add(new AssetValidationIssue("TEXTURE_RESOLUTION", "Error",
                    $"Texture '{texture.Name}' dimensions {texture.Width}x{texture.Height} exceed limit {Math.Min(limit.MaxTextureResolution, _policy.MaxTextureResolution)}."));
            if (!_policy.AllowedTextureCompressions.Contains(texture.Compression ?? string.Empty))
                issues.Add(new AssetValidationIssue("TEXTURE_COMPRESSION", "Error",
                    $"Texture '{texture.Name}' uses unsupported compression '{texture.Compression}'."));
            if (string.IsNullOrWhiteSpace(texture.Hash) || texture.Hash.Length < 8)
                issues.Add(new AssetValidationIssue("TEXTURE_HASH_MISSING", "Error", $"Texture '{texture.Name}' has no integrity hash."));
        }
        // Generated texture pixel data is checked separately when present.
    }

    private void CheckGeneratedTextures(
        AssetValidationInput input,
        AssetCategoryLimit limit,
        List<AssetValidationIssue> issues,
        List<string> checks)
    {
        if (input.GeneratedTextures is null) return;
        checks.Add("generated_textures");
        int maxRes = Math.Min(limit.MaxTextureResolution, _policy.MaxTextureResolution);
        foreach (ProceduralTextureData tex in input.GeneratedTextures)
        {
            if (tex.Width <= 0 || tex.Height <= 0 || tex.Width > maxRes || tex.Height > maxRes)
                issues.Add(new AssetValidationIssue("TEXTURE_RESOLUTION", "Error", $"Generated texture '{tex.Name}' dimensions {tex.Width}x{tex.Height} exceed limit {maxRes}."));
            if (tex.Rgba is null || tex.Rgba.Length != tex.Width * tex.Height * 4)
                issues.Add(new AssetValidationIssue("TEXTURE_DATA_INVALID", "Error", $"Generated texture '{tex.Name}' pixel data is missing or has wrong length."));
            if (!_policy.AllowedTextureCompressions.Contains(tex.Compression ?? string.Empty))
                issues.Add(new AssetValidationIssue("TEXTURE_COMPRESSION", "Error", $"Generated texture '{tex.Name}' uses unsupported compression '{tex.Compression}'."));
        }
    }

    private void CheckIntegrityAndLicense(AssetDescriptor asset, List<AssetValidationIssue> issues, List<string> checks)
    {
        checks.Add("integrity");
        if (asset.Integrity is null || !asset.Integrity.IsValidShape)
            issues.Add(new AssetValidationIssue("INTEGRITY_MISSING", "Error", "Asset needs a SHA-256 integrity hash and non-negative size."));

        checks.Add("license");
        if (asset.License is null || string.IsNullOrWhiteSpace(asset.License.Origin) ||
            string.IsNullOrWhiteSpace(asset.License.LicenseId) ||
            string.IsNullOrWhiteSpace(asset.License.Attribution))
            issues.Add(new AssetValidationIssue("LICENSE_MISSING", "Error", "Origin, license id and attribution are required."));
        else
        {
            if (!_policy.AllowedLicenses.Contains(asset.License.LicenseId))
                issues.Add(new AssetValidationIssue("LICENSE_NOT_ALLOWED", "Error",
                    $"License '{asset.License.LicenseId}' is not on the approved list."));
            if (_policy.RequireRedistributionRight && !asset.License.RedistributionAllowed)
                issues.Add(new AssetValidationIssue("REDISTRIBUTION_NOT_ALLOWED", "Error",
                    "Asset license does not allow redistribution in ROH builds/content bundles."));
        }
    }

    private void CheckDependenciesAndContent(AssetDescriptor asset, AssetValidationInput input, List<AssetValidationIssue> issues, List<string> checks)
    {
        checks.Add("scripts_content");
        if (_policy.RejectEmbeddedScripts && asset.HasEmbeddedScripts)
            issues.Add(new AssetValidationIssue("EMBEDDED_SCRIPTS", "Error", "Asset contains embedded executable/script content."));

        if (!string.IsNullOrWhiteSpace(asset.AddressableAddress) &&
            (!IsSafeRelativePath(asset.AddressableAddress) ||
             !asset.AddressableAddress.StartsWith("assets/", StringComparison.Ordinal)))
            issues.Add(new AssetValidationIssue("PATH_UNSAFE", "Error",
                $"Addressable address '{asset.AddressableAddress}' must be a safe relative path under 'assets/'."));
        if (!string.IsNullOrWhiteSpace(asset.UnityPath) && !IsSafeRelativePath(asset.UnityPath))
            issues.Add(new AssetValidationIssue("PATH_UNSAFE", "Error",
                $"Unity path '{asset.UnityPath}' is not a safe project-relative path."));

        IEnumerable<string> contentFiles = (input.ContentFileNames ?? Array.Empty<string>())
            .Concat(asset.ContentFiles ?? Array.Empty<string>());
        foreach (string file in contentFiles)
        {
            if (!IsSafeRelativePath(file))
            {
                issues.Add(new AssetValidationIssue("PATH_UNSAFE", "Error", $"Content file path '{file}' is not a safe relative path."));
                continue;
            }
            string ext = Path.GetExtension(file);
            if (_policy.ForbiddenExtensions.Contains(ext))
                issues.Add(new AssetValidationIssue("SCRIPT_OR_EXECUTABLE", "Error",
                    $"Content file '{file}' has forbidden executable/script extension '{ext}'."));
        }

        checks.Add("dependencies");
        if (asset.Dependencies is not null && input.KnownAssetIds is not null)
        {
            foreach (string dep in asset.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep) || !input.KnownAssetIds.Contains(dep))
                    issues.Add(new AssetValidationIssue("DEPENDENCY_MISSING", "Error",
                        $"Dependency '{dep}' is not present in the approved catalog."));
            }
        }
    }

    private static double EstimateVramMb(AssetDescriptor asset, AssetValidationInput input)
    {
        double bytes = 0;
        if (input.GeneratedTextures is { Count: > 0 })
        {
            foreach (ProceduralTextureData tex in input.GeneratedTextures)
            {
                double bpp = BytesPerPixel(tex.Compression);
                bytes += tex.Width * (double)tex.Height * bpp;
            }
        }
        else if (asset.Textures.Count > 0)
        {
            foreach (AssetTextureRef tex in asset.Textures)
            {
                double bpp = BytesPerPixel(tex.Compression);
                bytes += tex.Width * (double)tex.Height * bpp;
            }
        }
        else
        {
            foreach (AssetMaterialRef mat in asset.Materials)
            {
                if (mat.TextureResolution > 0)
                    bytes += mat.TextureResolution * (double)mat.TextureResolution * 1.5 * 3;
            }
        }
        int triangles = 0;
        foreach (AssetLodRef lod in asset.Lods) triangles += Math.Max(0, lod.Triangles);
        if (triangles == 0) triangles = Math.Max(0, asset.TriangleCount);
        bytes += triangles * 64.0;
        return bytes / (1024.0 * 1024.0);
    }

    private static double BytesPerPixel(string? compression)
    {
        if (string.IsNullOrWhiteSpace(compression)) return 4.0;
        return compression.ToUpperInvariant() switch
        {
            "BC4" or "DXT1" or "ETC2" => 0.5,
            "ASTC" => 1.0,
            "BC7" or "BC6H" or "BC5" or "DXT5" => 1.0,
            _ => 4.0
        };
    }

    private static bool IsHexColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!value.StartsWith('#')) return false;
        if (value.Length != 7 && value.Length != 9) return false;
        return value.Skip(1).All(Uri.IsHexDigit);
    }

    private static bool IsSafeRelativePath(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        if (Path.IsPathRooted(file)) return false;
        if (file.Contains("..", StringComparison.Ordinal)) return false;
        if (file.Contains('\\', StringComparison.Ordinal)) return false;
        return true;
    }
}

public static class AssetIntegrityCalculator
{
    public static string ComputeGeneratedArtifactHash(
        AssetDescriptor baseMetadata,
        IReadOnlyList<ProceduralMeshData> meshes,
        IReadOnlyList<ProceduralTextureData> textures)
    {
        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(string.Join("|", baseMetadata.AssetId, baseMetadata.Version, baseMetadata.Category,
                baseMetadata.Subcategory, baseMetadata.TriangleCount.ToString(CultureInfo.InvariantCulture)));
            foreach (ProceduralMeshData mesh in meshes)
            {
                writer.Write(mesh.Name);
                writer.Write(mesh.Vertices.Count);
                foreach (ProceduralVector3 v in mesh.Vertices)
                {
                    writer.Write(v.X);
                    writer.Write(v.Y);
                    writer.Write(v.Z);
                }
                writer.Write(mesh.Triangles.Count);
                foreach (int t in mesh.Triangles) writer.Write(t);
            }
            foreach (ProceduralTextureData tex in textures)
            {
                writer.Write(tex.Name);
                writer.Write(tex.MapType);
                writer.Write(tex.Width);
                writer.Write(tex.Height);
                writer.Write(tex.Rgba.Length);
                writer.Write(tex.Rgba);
            }
            writer.Flush();
        }
        return Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
    }
}
