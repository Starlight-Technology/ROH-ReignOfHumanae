using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ROH.Service.World.AssetArchitect;

public static class AssetSemanticNormalizer
{
    public static string Token(string? value, string fallback = "")
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        string lower = value.Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);
        bool lastDash = false;
        foreach (char c in lower)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
            if (ok)
            {
                sb.Append(c);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        string result = sb.ToString().Trim('-');
        return result.Length == 0 ? fallback : result;
    }

    public static string[] Tokens(string? value)
    {
        string token = Token(value);
        return token.Length == 0 ? Array.Empty<string>() : token.Split('-', StringSplitOptions.RemoveEmptyEntries);
    }

    public static string[] TokenizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var tokens = new List<string>();
        var sb = new StringBuilder();
        foreach (char ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0)
            {
                tokens.Add(sb.ToString());
                sb.Clear();
            }
        }
        if (sb.Length > 0) tokens.Add(sb.ToString());
        return tokens.Distinct(StringComparer.Ordinal).ToArray();
    }
}

public static class AssetSemanticSynonyms
{
    private static readonly Dictionary<string, string[]> Map = new(StringComparer.Ordinal)
    {
        ["volcanic"] = ["volcano", "magma", "lava", "basalt", "obsidian", "ash", "charred"],
        ["obsidian"] = ["volcanic", "basalt", "magma", "dark"],
        ["basalt"] = ["volcanic", "obsidian", "magma", "rock"],
        ["magma"] = ["lava", "volcanic", "emissive", "obsidian"],
        ["lava"] = ["magma", "emissive", "volcanic"],
        ["demon"] = ["obsidian", "basalt", "magma", "volcanic", "dark"],
        ["rock"] = ["boulder", "stone", "basalt", "obsidian"],
        ["boulder"] = ["rock", "stone"],
        ["stone"] = ["rock", "boulder"],
        ["vegetation"] = ["tree", "bush", "shrub", "plant", "roots", "flora"],
        ["shrub"] = ["bush", "plant", "vegetation"],
        ["ground"] = ["terrain", "texture", "material", "pbr"],
        ["material"] = ["texture", "pbr", "surface"],
        ["texture"] = ["material", "pbr", "albedo"],
        ["elven"] = ["elf", "lush", "organic", "wood", "forest"],
        ["elf"] = ["elven", "lush", "organic", "wood", "forest"],
        ["dwarven"] = ["dwarf", "stone", "metal", "mine", "forge"],
        ["dwarf"] = ["dwarven", "stone", "metal", "mine", "forge"],
        ["human"] = ["medieval", "farm", "village", "castle", "wood", "stone"],
        ["structure"] = ["architecture", "building", "modular"],
        ["building"] = ["house", "architecture", "modular"],
        ["bridge"] = ["infrastructure", "road", "path"],
        ["road"] = ["infrastructure", "path", "bridge"],
        ["cave"] = ["tunnel", "underground", "terrain"],
        ["tunnel"] = ["cave", "underground", "terrain"]
    };

    public static IReadOnlySet<string> Expand(IEnumerable<string> tokens)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in tokens)
        {
            string token = AssetSemanticNormalizer.Token(raw);
            if (token.Length == 0) continue;
            set.Add(token);
            foreach (string part in token.Split('-', StringSplitOptions.RemoveEmptyEntries))
            {
                set.Add(part);
                if (Map.TryGetValue(part, out string[]? syns))
                    foreach (string s in syns) set.Add(s);
            }
            if (Map.TryGetValue(token, out string[]? direct))
                foreach (string s in direct) set.Add(s);
        }
        return set;
    }
}

public sealed class AssetCatalog
{
    private readonly Dictionary<string, AssetDescriptor> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;
    public IReadOnlyCollection<AssetDescriptor> All => _entries.Values;
    public IEnumerable<AssetDescriptor> ApprovedAssets =>
        _entries.Values.Where(a => a.ValidationStatus == AssetValidationStatus.Passed &&
                                   (a.PublicationStatus == AssetPublicationStatus.Approved ||
                                    a.PublicationStatus == AssetPublicationStatus.Published));

    public bool TryGet(string assetId, out AssetDescriptor descriptor) =>
        _entries.TryGetValue(assetId ?? string.Empty, out descriptor!);

    public AssetDescriptor AddOrReplace(AssetDescriptor asset)
    {
        if (asset is null) throw new ArgumentNullException(nameof(asset));
        ValidateDescriptorIdentity(asset);
        _entries[asset.AssetId] = asset;
        return asset;
    }

    public bool ReplaceExpected(AssetDescriptor asset, string expectedVersion)
    {
        if (asset is null) throw new ArgumentNullException(nameof(asset));
        if (!_entries.TryGetValue(asset.AssetId, out AssetDescriptor? current) ||
            current.Version != expectedVersion)
            return false;
        _entries[asset.AssetId] = asset;
        return true;
    }

    public void Clear() => _entries.Clear();

    public IReadOnlyList<AssetSearchHit> Search(AssetSearchQuery query)
    {
        if (query is null) throw new ArgumentNullException(nameof(query));
        int limit = Math.Clamp(query.Limit, 1, 200);
        var allowedStatuses = query.AllowedPublication ??
                              (query.RequireApprovedOrPublished
                                  ? [AssetPublicationStatus.Approved, AssetPublicationStatus.Published]
                                  : Enum.GetValues<AssetPublicationStatus>().ToArray());
        var allowedStatusSet = new HashSet<AssetPublicationStatus>(allowedStatuses);
        var excluded = query.ExcludeAssetIds is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(query.ExcludeAssetIds, StringComparer.Ordinal);

        string? category = EmptyToNull(AssetSemanticNormalizer.Token(query.Category));
        string? subcategory = EmptyToNull(AssetSemanticNormalizer.Token(query.Subcategory));
        string? biome = EmptyToNull(AssetSemanticNormalizer.Token(query.Biome));
        string? race = EmptyToNull(AssetSemanticNormalizer.Token(query.Race));
        string? style = EmptyToNull(AssetSemanticNormalizer.Token(query.Style));
        string[] requiredTags = (query.RequiredTags ?? Array.Empty<string>())
            .Select(t => AssetSemanticNormalizer.Token(t)).Where(t => t.Length > 0).Distinct().ToArray();
        string[] textTokens = AssetSemanticNormalizer.TokenizeText(query.Text);
        IReadOnlySet<string> expandedText = AssetSemanticSynonyms.Expand(textTokens);
        string? requestedId = EmptyToNull(query.RequestedAssetId);

        var hits = new List<AssetSearchHit>();
        foreach (AssetDescriptor asset in _entries.Values)
        {
            if (!allowedStatusSet.Contains(asset.PublicationStatus)) continue;
            if (excluded.Contains(asset.AssetId)) continue;
            if (category is not null && AssetSemanticNormalizer.Token(asset.Category) != category) continue;
            if (subcategory is not null && AssetSemanticNormalizer.Token(asset.Subcategory) != subcategory) continue;
            if (query.RequireColliders == true && !asset.HasColliders) continue;
            if (query.MinLods is int minLods && asset.Lods.Count < minLods) continue;
            if (query.MaxTriangles is int maxTriangles && asset.TriangleCount > maxTriangles) continue;
            if (query.MaxDimensions is AssetDimension maxDim)
            {
                if (!asset.Dimensions.IsValid ||
                    asset.Dimensions.Width > maxDim.Width ||
                    asset.Dimensions.Height > maxDim.Height ||
                    asset.Dimensions.Depth > maxDim.Depth)
                    continue;
            }
            if (!Compatible(asset.CompatibleBiomes, biome)) continue;
            if (!Compatible(asset.CompatibleRaces, race)) continue;
            if (!Compatible(asset.CompatibleStyles, style)) continue;

            var assetTagSet = new HashSet<string>(asset.SemanticTags.Select(t => AssetSemanticNormalizer.Token(t)),
                StringComparer.Ordinal);
            var searchable = new HashSet<string>(assetTagSet, StringComparer.Ordinal);
            foreach (string token in AssetSemanticNormalizer.TokenizeText(asset.Name)) searchable.Add(token);
            foreach (string token in AssetSemanticNormalizer.TokenizeText(asset.Description)) searchable.Add(token);
            foreach (string token in AssetSemanticNormalizer.Tokens(asset.Category)) searchable.Add(token);
            foreach (string token in AssetSemanticNormalizer.Tokens(asset.Subcategory)) searchable.Add(token);
            foreach (string value in asset.CompatibleBiomes) foreach (string t in AssetSemanticNormalizer.Tokens(value)) searchable.Add(t);
            foreach (string value in asset.CompatibleRaces) foreach (string t in AssetSemanticNormalizer.Tokens(value)) searchable.Add(t);
            foreach (string value in asset.CompatibleStyles) foreach (string t in AssetSemanticNormalizer.Tokens(value)) searchable.Add(t);

            if (requiredTags.Any(t => !assetTagSet.Contains(t) && !searchable.Contains(t))) continue;

            var reasons = new List<string>();
            double score = 1.0;
            if (requestedId is not null && asset.AssetId == requestedId)
            {
                score += 100;
                reasons.Add("requested-id");
            }
            if (category is not null)
            {
                score += 20;
                reasons.Add("category");
            }
            if (subcategory is not null)
            {
                score += 15;
                reasons.Add("subcategory");
            }
            if (biome is not null)
            {
                score += 10;
                reasons.Add("biome");
            }
            if (race is not null)
            {
                score += 10;
                reasons.Add("race");
            }
            if (style is not null)
            {
                score += 10;
                reasons.Add("style");
            }
            foreach (string tag in requiredTags)
            {
                score += 8;
                reasons.Add("tag:" + tag);
            }

            if (textTokens.Length > 0)
            {
                int matches = 0;
                var matchedTokens = new HashSet<string>(StringComparer.Ordinal);
                foreach (string token in searchable)
                {
                    if (textTokens.Contains(token) || expandedText.Contains(token))
                    {
                        matches++;
                        if (textTokens.Contains(token)) matchedTokens.Add(token);
                    }
                }
                if (matchedTokens.Count == 0 && matches == 0) continue;
                score += matchedTokens.Count * 6 + Math.Min(matches, 12) * 1.5;
                if (assetTagSet.Overlaps(textTokens)) score += 4;
                reasons.Add("text:" + string.Join(",", matchedTokens.OrderBy(t => t, StringComparer.Ordinal)));
            }

            hits.Add(new AssetSearchHit(asset, score, reasons));
        }

        return hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Asset.TriangleCount)
            .ThenBy(h => h.Asset.AssetId, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
    }

    private static bool Compatible(IReadOnlyList<string> assetValues, string? required)
    {
        if (required is null) return true;
        if (assetValues is null || assetValues.Count == 0) return false;
        foreach (string value in assetValues)
        {
            string token = AssetSemanticNormalizer.Token(value);
            if (token == required) return true;
            foreach (string part in token.Split('-', StringSplitOptions.RemoveEmptyEntries))
                if (part == required) return true;
        }
        return false;
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static void ValidateDescriptorIdentity(AssetDescriptor asset)
    {
        if (string.IsNullOrWhiteSpace(asset.AssetId) || asset.AssetId.Length > 96)
            throw new ArgumentException("AssetId must be a non-empty stable identifier up to 96 chars.", nameof(asset));
        foreach (char c in asset.AssetId)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == ':';
            if (!ok) throw new ArgumentException("AssetId contains unsupported characters.", nameof(asset));
        }
        if (string.IsNullOrWhiteSpace(asset.Name)) throw new ArgumentException("Asset name is required.", nameof(asset));
        if (string.IsNullOrWhiteSpace(asset.Category)) throw new ArgumentException("Asset category is required.", nameof(asset));
        if (string.IsNullOrWhiteSpace(asset.Version)) throw new ArgumentException("Asset version is required.", nameof(asset));
        if (asset.Dimensions is null || !asset.Dimensions.IsValid)
            throw new ArgumentException("Asset dimensions must be finite and positive.", nameof(asset));
        if (asset.SemanticTags is null || asset.CompatibleBiomes is null || asset.CompatibleRaces is null ||
            asset.CompatibleStyles is null || asset.Materials is null || asset.Textures is null ||
            asset.Lods is null || asset.Dependencies is null)
            throw new ArgumentException("Asset descriptor collections must not be null.", nameof(asset));
        if (asset.License is null) throw new ArgumentException("Asset license metadata is required.", nameof(asset));
        if (asset.Integrity is null) throw new ArgumentException("Asset integrity metadata is required.", nameof(asset));
    }
}

// ------------------------- Unity editor manifest import -------------------------

public sealed record UnityAssetManifest(
    int SchemaVersion,
    string UnityVersion,
    DateTime GeneratedUtc,
    IReadOnlyList<UnityAssetManifestEntry> Entries);

public sealed record UnityAssetManifestMaterial(
    string Name,
    string Shader,
    string BaseColorHex = "#808080",
    float Metallic = 0f,
    float Smoothness = 0.35f,
    string EmissionColorHex = "#000000",
    float EmissionIntensity = 0f,
    bool DoubleSided = false,
    int TextureResolution = 0,
    string Compression = "BC7");

public sealed record UnityAssetManifestTexture(
    string Name,
    int Width,
    int Height,
    string Format,
    string Compression,
    string? Hash = null);

public sealed record UnityAssetManifestEntry(
    string AssetId,
    string Name,
    string Description,
    string Path,
    string Category,
    string Subcategory,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Biomes,
    IReadOnlyList<string> Races,
    IReadOnlyList<string> Styles,
    float Width,
    float Height,
    float Depth,
    int Triangles,
    IReadOnlyList<UnityAssetManifestMaterial> Materials,
    IReadOnlyList<UnityAssetManifestTexture> Textures,
    IReadOnlyList<int> LodTriangles,
    bool HasColliders,
    IReadOnlyList<string> Dependencies,
    string Origin,
    string LicenseId,
    string Attribution,
    bool RedistributionAllowed,
    string Version = "1.0.0",
    string? AddressableAddress = null,
    bool HasValidNormals = true,
    bool HasValidUvs = true,
    string? Sha256 = null,
    long FileSize = 0,
    IReadOnlyList<string>? ContentFiles = null,
    bool HasEmbeddedScripts = false);

public static class UnityAssetManifestImporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static UnityAssetManifest Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Asset manifest JSON is empty.");
        UnityAssetManifest? manifest = JsonSerializer.Deserialize<UnityAssetManifest>(json, JsonOptions);
        if (manifest is null) throw new InvalidDataException("Asset manifest could not be parsed.");
        if (manifest.SchemaVersion != 1) throw new InvalidDataException($"Unsupported asset manifest schema {manifest.SchemaVersion}.");
        if (manifest.Entries is null) throw new InvalidDataException("Asset manifest entries are missing.");
        return manifest;
    }

    public static IReadOnlyList<AssetDescriptor> Import(
        UnityAssetManifest manifest,
        string unityProjectRoot,
        DateTime? nowUtc = null)
    {
        if (manifest is null) throw new ArgumentNullException(nameof(manifest));
        if (string.IsNullOrWhiteSpace(unityProjectRoot)) throw new ArgumentException("Unity project root is required.", nameof(unityProjectRoot));
        DateTime now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        string root = Path.GetFullPath(unityProjectRoot);
        var result = new List<AssetDescriptor>();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (UnityAssetManifestEntry entry in manifest.Entries)
        {
            if (entry is null) throw new InvalidDataException("Null manifest entry.");
            if (string.IsNullOrWhiteSpace(entry.AssetId) || !ids.Add(entry.AssetId))
                throw new InvalidDataException($"Missing or duplicate asset id '{entry.AssetId}'.");
            if (string.IsNullOrWhiteSpace(entry.Path) || !entry.Path.StartsWith("Assets/", StringComparison.Ordinal) ||
                entry.Path.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException($"Invalid Unity asset path '{entry.Path}' for '{entry.AssetId}'.");

            string fullPath = Path.GetFullPath(Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Manifest path escaped the Unity project root.");

            string hash = entry.Sha256?.Trim().ToLowerInvariant() ?? string.Empty;
            long size = entry.FileSize;
            if (File.Exists(fullPath))
            {
                using FileStream stream = File.OpenRead(fullPath);
                hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                size = stream.Length;
            }
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Asset '{entry.AssetId}' has no file hash and no matching file at '{entry.Path}'.");

            List<AssetMaterialRef> materials = (entry.Materials ?? Array.Empty<UnityAssetManifestMaterial>())
                .Select(m => new AssetMaterialRef(m.Name, m.Shader, m.BaseColorHex, m.Metallic, m.Smoothness,
                    m.EmissionColorHex, m.EmissionIntensity, m.DoubleSided, null, m.TextureResolution, m.Compression))
                .ToList();
            List<AssetTextureRef> textures = (entry.Textures ?? Array.Empty<UnityAssetManifestTexture>())
                .Select(t => new AssetTextureRef(t.Name, t.Width, t.Height, t.Format, t.Compression,
                    !string.IsNullOrWhiteSpace(t.Hash) ? t.Hash : hash))
                .ToList();
            List<AssetLodRef> lods = new();
            IReadOnlyList<int> lodTriangles = entry.LodTriangles ?? Array.Empty<int>();
            for (int i = 0; i < lodTriangles.Count; i++)
                lods.Add(new AssetLodRef(i, entry.Path + "#lod" + i, lodTriangles[i],
                    i == 0 && entry.HasColliders ? "Collider" : string.Empty));
            if (lods.Count == 0 && entry.Triangles > 0)
                lods.Add(new AssetLodRef(0, entry.Path, entry.Triangles, entry.HasColliders ? "Collider" : string.Empty));

            AssetDescriptor descriptor = new AssetDescriptor(
                entry.AssetId,
                entry.Name,
                entry.Description ?? string.Empty,
                entry.Category,
                entry.Subcategory,
                (entry.Tags ?? Array.Empty<string>()).Select(t => AssetSemanticNormalizer.Token(t)).Where(t => t.Length > 0).Distinct().ToArray(),
                (entry.Biomes ?? Array.Empty<string>()).Select(t => AssetSemanticNormalizer.Token(t)).Where(t => t.Length > 0).Distinct().ToArray(),
                (entry.Races ?? Array.Empty<string>()).Select(t => AssetSemanticNormalizer.Token(t)).Where(t => t.Length > 0).Distinct().ToArray(),
                (entry.Styles ?? Array.Empty<string>()).Select(t => AssetSemanticNormalizer.Token(t)).Where(t => t.Length > 0).Distinct().ToArray(),
                new AssetDimension(entry.Width, entry.Height, entry.Depth),
                Math.Max(0, entry.Triangles),
                materials,
                textures,
                lods,
                entry.HasColliders,
                entry.Dependencies ?? Array.Empty<string>(),
                new AssetLicense(entry.Origin, entry.LicenseId, entry.Attribution, entry.RedistributionAllowed),
                string.IsNullOrWhiteSpace(entry.Version) ? "1.0.0" : entry.Version,
                new AssetIntegrity("SHA-256", hash, Math.Max(0, size)),
                AssetValidationStatus.Unvalidated,
                AssetPublicationStatus.Draft,
                entry.AddressableAddress,
                entry.Path,
                AssetSourceKind.ExistingUnityAsset,
                ContentFiles: entry.ContentFiles ?? Array.Empty<string>(),
                HasEmbeddedScripts: entry.HasEmbeddedScripts,
                HasValidNormals: entry.HasValidNormals,
                HasValidUvs: entry.HasValidUvs,
                CreatedUtc: manifest.GeneratedUtc == default ? now : manifest.GeneratedUtc,
                UpdatedUtc: now);
            result.Add(descriptor);
        }
        return result;
    }
}
