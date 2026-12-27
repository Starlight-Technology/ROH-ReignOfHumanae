using System.Security.Cryptography;
using System.Text;
using MongoDB.Driver;

namespace ROH.Service.World.AssetArchitect;

public sealed record AssetDistributionClientState(
    int ClientVersion,
    string Platform,
    IReadOnlyDictionary<string, string> InstalledAssetVersions,
    IReadOnlyList<AssetDistributionCacheEntry> CacheEntries);

public static class AssetDistributionCatalogBuilder
{
    public static AssetDistributionCatalog Build(
        IEnumerable<AssetDescriptor> assets,
        string platform,
        string catalogId,
        int catalogVersion,
        int minimumClientVersion,
        int maximumClientVersion,
        DateTime nowUtc,
        string? remoteBaseUrl = null)
    {
        if (assets is null) throw new ArgumentNullException(nameof(assets));
        string normalizedPlatform = AssetSemanticNormalizer.Token(platform, "standalone");
        if (string.IsNullOrWhiteSpace(catalogId) || catalogId.Length > 96)
            throw new ArgumentException("Catalog id is required.", nameof(catalogId));
        if (catalogVersion <= 0) throw new ArgumentOutOfRangeException(nameof(catalogVersion));
        if (minimumClientVersion < 0 || maximumClientVersion < minimumClientVersion)
            throw new ArgumentOutOfRangeException(nameof(minimumClientVersion));
        string baseUrl = string.IsNullOrWhiteSpace(remoteBaseUrl) ? string.Empty : remoteBaseUrl.TrimEnd('/');

        // Distribution only ever includes explicitly published assets. Newly
        // generated or merely approved assets never leak into remote catalogs.
        List<AssetDescriptor> published = assets
            .Where(a => a.PublicationStatus == AssetPublicationStatus.Published)
            .GroupBy(a => a.AssetId, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(a => a.UpdatedUtc ?? DateTime.MinValue)
                .ThenByDescending(a => a.Version, StringComparer.Ordinal).First())
            .OrderBy(a => a.AssetId, StringComparer.Ordinal)
            .ToList();
        var byId = published.ToDictionary(a => a.AssetId, StringComparer.Ordinal);
        foreach (AssetDescriptor asset in published)
        {
            if (!asset.License.RedistributionAllowed)
                throw new InvalidOperationException(
                    $"Published asset '{asset.AssetId}'@{asset.Version} does not allow redistribution and cannot be bundled.");
            if (string.IsNullOrWhiteSpace(asset.AddressableAddress))
                throw new InvalidOperationException(
                    $"Published asset '{asset.AssetId}'@{asset.Version} has no addressable address.");
            foreach (string dependency in asset.Dependencies)
            {
                if (!byId.ContainsKey(dependency))
                    throw new InvalidOperationException(
                        $"Published asset '{asset.AssetId}' depends on unpublished or missing asset '{dependency}'.");
            }
        }

        // Dependency closure sort (dependencies first).
        var ordered = new List<AssetDescriptor>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Visit(AssetDescriptor asset)
        {
            if (visited.Contains(asset.AssetId)) return;
            if (!visiting.Add(asset.AssetId))
                throw new InvalidOperationException($"Dependency cycle detected at asset '{asset.AssetId}'.");
            foreach (string depId in asset.Dependencies)
            {
                if (byId.TryGetValue(depId, out AssetDescriptor? dep)) Visit(dep);
            }
            visiting.Remove(asset.AssetId);
            visited.Add(asset.AssetId);
            ordered.Add(asset);
        }
        foreach (AssetDescriptor asset in published) Visit(asset);

        var bundles = new List<AssetDistributionBundle>();
        foreach (AssetDescriptor asset in ordered)
        {
            string bundleId = BundleId(normalizedPlatform, asset.AssetId, asset.Version);
            string hashKey = string.Join("|", bundleId, asset.AssetId, asset.Version, asset.Integrity.Hash,
                asset.AddressableAddress, string.Join(",", asset.Dependencies));
            string bundleHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashKey))).ToLowerInvariant();
            long size = Math.Max(1, asset.Integrity.ByteSize);
            bool placeholder = AssetSemanticNormalizer.Token(asset.Category) == "placeholder" ||
                               AssetSemanticNormalizer.Token(asset.Subcategory).Contains("placeholder", StringComparison.Ordinal);
            bundles.Add(new AssetDistributionBundle(
                bundleId,
                asset.AssetId,
                asset.Version,
                normalizedPlatform,
                asset.Category,
                bundleHash,
                size,
                asset.Dependencies,
                string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl + "/" + bundleId + ".bundle",
                placeholder));
        }

        return new AssetDistributionCatalog(catalogId, catalogVersion, minimumClientVersion, maximumClientVersion,
            nowUtc.ToUniversalTime(), bundles);
    }

    public static string BundleId(string platform, string assetId, string version) =>
        "bundle-" + AssetSemanticNormalizer.Token(platform, "standalone") + "-" +
        AssetSemanticNormalizer.Token(assetId, "asset") + "-" +
        AssetSemanticNormalizer.Token(version, "0");
}

public static class AssetDistributionPlanner
{
    public static AssetDistributionPlan PlanInstall(
        AssetDistributionCatalog catalog,
        AssetDistributionClientState state,
        IReadOnlyList<string> requestedAssetIds,
        string? remoteBaseUrl = null)
    {
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));
        if (state is null) throw new ArgumentNullException(nameof(state));
        if (requestedAssetIds is null) throw new ArgumentNullException(nameof(requestedAssetIds));
        var steps = new List<AssetDistributionStep>();
        var messages = new List<string>();
        var rollback = new Dictionary<string, string>(StringComparer.Ordinal);

        if (catalog.CatalogVersion <= 0)
            return Fail(catalog, messages, rollback, "Distribution catalog version is invalid.");
        if (state.ClientVersion < catalog.MinimumClientVersion || state.ClientVersion > catalog.MaximumClientVersion)
            return Fail(catalog, messages, rollback,
                $"Client version {state.ClientVersion} is outside catalog compatibility range {catalog.MinimumClientVersion}..{catalog.MaximumClientVersion}.");

        string platform = AssetSemanticNormalizer.Token(state.Platform, "standalone");
        var platformBundles = catalog.Bundles
            .Where(b => AssetSemanticNormalizer.Token(b.Platform) == platform)
            .GroupBy(b => b.AssetId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.AssetVersion, StringComparer.Ordinal).First(),
                StringComparer.Ordinal);
        if (platformBundles.Count == 0)
            return Fail(catalog, messages, rollback, $"Catalog '{catalog.CatalogId}' has no bundles for platform '{platform}'.");

        var ordered = new List<AssetDistributionBundle>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool TryVisit(string assetId)
        {
            string normalized = AssetSemanticNormalizer.Token(assetId);
            if (!platformBundles.TryGetValue(normalized, out AssetDistributionBundle? bundle))
            {
                messages.Add($"Requested asset '{assetId}' is not present in catalog '{catalog.CatalogId}' for platform '{platform}'.");
                return false;
            }
            if (visited.Contains(normalized)) return true;
            if (!visiting.Add(normalized))
            {
                messages.Add($"Dependency cycle detected at '{normalized}'.");
                return false;
            }
            foreach (string dep in bundle.Dependencies)
            {
                if (!TryVisit(dep)) return false;
            }
            visiting.Remove(normalized);
            visited.Add(normalized);
            ordered.Add(bundle);
            return true;
        }
        foreach (string requested in requestedAssetIds.Distinct(StringComparer.Ordinal))
        {
            if (!TryVisit(requested))
            {
                return new AssetDistributionPlan(false, catalog.CatalogId, catalog.CatalogVersion,
                    Array.Empty<AssetDistributionStep>(), messages, rollback);
            }
        }

        var cache = (state.CacheEntries ?? Array.Empty<AssetDistributionCacheEntry>())
            .GroupBy(c => c.BundleId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var installed = state.InstalledAssetVersions ?? new Dictionary<string, string>();
        bool canInstall = true;

        foreach (AssetDistributionBundle bundle in ordered)
        {
            installed.TryGetValue(bundle.AssetId, out string? installedVersion);
            if (installedVersion is not null && installedVersion != bundle.AssetVersion)
                rollback[bundle.AssetId] = installedVersion;

            bool alreadyInstalled = installedVersion == bundle.AssetVersion &&
                                    cache.TryGetValue(bundle.BundleId, out AssetDistributionCacheEntry? installedEntry) &&
                                    IsVerified(installedEntry, bundle);
            if (alreadyInstalled)
            {
                steps.Add(new AssetDistributionStep(bundle.BundleId, bundle.AssetId, bundle.AssetVersion,
                    "KeepCached", "Already installed and hash-verified.", bundle.ByteSize, bundle.Dependencies));
                continue;
            }

            if (cache.TryGetValue(bundle.BundleId, out AssetDistributionCacheEntry? cached) && IsVerified(cached, bundle))
            {
                steps.Add(new AssetDistributionStep(bundle.BundleId, bundle.AssetId, bundle.AssetVersion,
                    bundle.IsPlaceholder ? "UseCachedPlaceholder" : "UseCache",
                    bundle.IsPlaceholder
                        ? "Verified approved placeholder present in local cache."
                        : "Verified local cache entry matches catalog hash.",
                    bundle.ByteSize, bundle.Dependencies));
                continue;
            }

            string? url = bundle.RemoteUrl;
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(remoteBaseUrl))
                url = remoteBaseUrl.TrimEnd('/') + "/" + bundle.BundleId + ".bundle";
            if (string.IsNullOrWhiteSpace(url))
            {
                canInstall = false;
                messages.Add($"Bundle '{bundle.BundleId}' is not cached and has no remote URL.");
                continue;
            }
            steps.Add(new AssetDistributionStep(bundle.BundleId, bundle.AssetId, bundle.AssetVersion,
                bundle.IsPlaceholder ? "DownloadPlaceholder" : "Download",
                bundle.IsPlaceholder
                    ? "Approved placeholder used while real asset is pending; download from remote catalog."
                    : "Download remote bundle on demand; verify SHA-256 hash before install.",
                bundle.ByteSize, bundle.Dependencies));
        }

        messages.Add($"Planned {steps.Count} step(s) for platform '{platform}' from catalog '{catalog.CatalogId}' v{catalog.CatalogVersion}.");
        return new AssetDistributionPlan(canInstall, catalog.CatalogId, catalog.CatalogVersion, steps, messages, rollback);
    }

    private static bool IsVerified(AssetDistributionCacheEntry entry, AssetDistributionBundle bundle) =>
        entry.Verified &&
        entry.BundleId == bundle.BundleId &&
        entry.AssetVersion == bundle.AssetVersion &&
        string.Equals(entry.BundleHash, bundle.BundleHash, StringComparison.OrdinalIgnoreCase);

    private static AssetDistributionPlan Fail(
        AssetDistributionCatalog catalog,
        List<string> messages,
        Dictionary<string, string> rollback,
        string message)
    {
        messages.Add(message);
        return new AssetDistributionPlan(false, catalog.CatalogId, catalog.CatalogVersion,
            Array.Empty<AssetDistributionStep>(), messages, rollback);
    }


}

public interface IAssetDistributionStore
{
    Task SaveCatalogAsync(string platform, AssetDistributionCatalog catalog, CancellationToken token);
    Task<AssetDistributionCatalog?> GetLatestCatalogAsync(string platform, CancellationToken token);
    Task SaveCacheEntryAsync(string platform, AssetDistributionCacheEntry entry, CancellationToken token);
    Task<IReadOnlyList<AssetDistributionCacheEntry>> ListCacheEntriesAsync(string platform, CancellationToken token);
}

public sealed class InMemoryAssetDistributionStore : IAssetDistributionStore
{
    private readonly Lock _gate = new();
    private readonly List<DistributionCatalogDoc> _catalogs = new();
    private readonly List<DistributionCacheDoc> _cache = new();

    private sealed record DistributionCatalogDoc(string Platform, string CatalogId, int CatalogVersion,
        DateTime PublishedUtc, string PayloadJson);
    private sealed record DistributionCacheDoc(string BundleId, string Platform, string PayloadJson);

    public Task SaveCatalogAsync(string platform, AssetDistributionCatalog catalog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(platform))
            throw new ArgumentException("A platform is required.", nameof(platform));
        string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
        lock (_gate)
        {
            _catalogs.RemoveAll(c => c.Platform == normalized &&
                c.CatalogId == catalog.CatalogId && c.CatalogVersion == catalog.CatalogVersion);
            _catalogs.Add(new DistributionCatalogDoc(normalized,
                catalog.CatalogId, catalog.CatalogVersion, catalog.PublishedUtc,
                AssetArchitectJson.Serialize(catalog)));
        }
        return Task.CompletedTask;
    }

    public Task<AssetDistributionCatalog?> GetLatestCatalogAsync(string platform, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
            DistributionCatalogDoc? doc = _catalogs
                .Where(c => c.Platform == normalized)
                .OrderByDescending(c => c.CatalogVersion)
                .ThenByDescending(c => c.PublishedUtc)
                .FirstOrDefault();
            return Task.FromResult(doc is null
                ? null
                : AssetArchitectJson.Deserialize<AssetDistributionCatalog>(doc.PayloadJson));
        }
    }

    public Task SaveCacheEntryAsync(string platform, AssetDistributionCacheEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
        lock (_gate)
        {
            _cache.RemoveAll(c => c.BundleId == entry.BundleId && c.Platform == normalized);
            _cache.Add(new DistributionCacheDoc(entry.BundleId, normalized, AssetArchitectJson.Serialize(entry)));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AssetDistributionCacheEntry>> ListCacheEntriesAsync(string platform, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<AssetDistributionCacheEntry>>(_cache
                .Where(c => c.Platform == normalized)
                .Select(c => AssetArchitectJson.Deserialize<AssetDistributionCacheEntry>(c.PayloadJson))
                .ToArray());
        }
    }
}

public sealed class MongoAssetDistributionStore : IAssetDistributionStore
{
    private sealed record CatalogDoc(string Id, string Platform, string CatalogId, int CatalogVersion,
        DateTime PublishedUtc, string PayloadJson);
    private sealed record CacheDoc(string Id, string BundleId, string Platform, string AssetVersion,
        string BundleHash, bool Verified, string PayloadJson);

    private readonly IMongoCollection<CatalogDoc> _catalogs;
    private readonly IMongoCollection<CacheDoc> _cache;

    public MongoAssetDistributionStore(IMongoDatabase database)
    {
        if (database is null) throw new ArgumentNullException(nameof(database));
        _catalogs = database.GetCollection<CatalogDoc>("world_asset_distribution_catalogs")
            .WithWriteConcern(WriteConcern.WMajority);
        _cache = database.GetCollection<CacheDoc>("world_asset_distribution_cache")
            .WithWriteConcern(WriteConcern.WMajority);
    }

    public async Task SaveCatalogAsync(string platform, AssetDistributionCatalog catalog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(platform))
            throw new ArgumentException("A platform is required.", nameof(platform));
        string normalizedPlatform = AssetSemanticNormalizer.Token(platform, "standalone");
        string id = normalizedPlatform + ":" + catalog.CatalogId + ":" + catalog.CatalogVersion;
        CatalogDoc doc = new(id, normalizedPlatform, catalog.CatalogId, catalog.CatalogVersion, catalog.PublishedUtc,
            AssetArchitectJson.Serialize(catalog));
        await _catalogs.ReplaceOneAsync(c => c.Id == id, doc, new ReplaceOptions { IsUpsert = true }, token)
            .ConfigureAwait(false);
    }

    public async Task<AssetDistributionCatalog?> GetLatestCatalogAsync(string platform, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
        CatalogDoc? doc = await _catalogs.Find(c => c.Platform == normalized)
            .SortByDescending(c => c.CatalogVersion).ThenByDescending(c => c.PublishedUtc)
            .FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc is null ? null : AssetArchitectJson.Deserialize<AssetDistributionCatalog>(doc.PayloadJson);
    }

    public async Task SaveCacheEntryAsync(string platform, AssetDistributionCacheEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
        string id = normalized + ":" + entry.BundleId;
        CacheDoc doc = new(id, entry.BundleId, normalized, entry.AssetVersion, entry.BundleHash, entry.Verified,
            AssetArchitectJson.Serialize(entry));
        await _cache.ReplaceOneAsync(c => c.Id == id, doc, new ReplaceOptions { IsUpsert = true }, token)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetDistributionCacheEntry>> ListCacheEntriesAsync(string platform, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string normalized = AssetSemanticNormalizer.Token(platform, "standalone");
        List<CacheDoc> docs = await _cache.Find(c => c.Platform == normalized).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(d => AssetArchitectJson.Deserialize<AssetDistributionCacheEntry>(d.PayloadJson)).ToArray();
    }
}

/// <summary>
/// Supervised distribution service. Building a remote catalog is an explicit
/// developer action; only assets with PublicationStatus.Published are included.
/// </summary>
public sealed class AssetDistributionService
{
    private readonly AssetArchitectSystem _system;
    private readonly IAssetDistributionStore _store;
    private readonly TimeProvider _clock;

    public AssetDistributionService(AssetArchitectSystem system, IAssetDistributionStore store, TimeProvider? clock = null)
    {
        _system = system ?? throw new ArgumentNullException(nameof(system));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<AssetDistributionCatalog> PublishCatalogAsync(
        string platform,
        string catalogId,
        int catalogVersion,
        int minimumClientVersion,
        int maximumClientVersion,
        string? remoteBaseUrl,
        Guid developerId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (developerId == Guid.Empty)
            throw new ArgumentException("Developer identity is required to publish a distribution catalog.", nameof(developerId));
        AssetDistributionCatalog catalog = AssetDistributionCatalogBuilder.Build(
            _system.Catalog.All, platform, catalogId, catalogVersion, minimumClientVersion, maximumClientVersion,
            _clock.GetUtcNow().UtcDateTime, remoteBaseUrl);
        await _store.SaveCatalogAsync(platform, catalog, token).ConfigureAwait(false);
        return catalog;
    }

    public async Task<AssetDistributionPlan> PlanInstallAsync(
        string platform,
        int clientVersion,
        IReadOnlyList<string> requestedAssetIds,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AssetDistributionCatalog? catalog = await _store.GetLatestCatalogAsync(platform, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"No distribution catalog published for platform '{platform}'.");
        IReadOnlyList<AssetDistributionCacheEntry> cache = await _store.ListCacheEntriesAsync(platform, token)
            .ConfigureAwait(false);
        var installed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (AssetDistributionCacheEntry entry in cache.Where(c => c.Verified))
        {
            AssetDistributionBundle? bundle = catalog.Bundles.FirstOrDefault(b =>
                b.BundleId == entry.BundleId && b.AssetVersion == entry.AssetVersion &&
                string.Equals(b.BundleHash, entry.BundleHash, StringComparison.OrdinalIgnoreCase));
            if (bundle is not null) installed[bundle.AssetId] = entry.AssetVersion;
        }
        var state = new AssetDistributionClientState(clientVersion, platform, installed, cache);
        return AssetDistributionPlanner.PlanInstall(catalog, state, requestedAssetIds);
    }

    public Task RecordCacheEntryAsync(string platform, AssetDistributionCacheEntry entry, CancellationToken token) =>
        _store.SaveCacheEntryAsync(platform, entry, token);

    public Task<AssetDistributionCatalog?> GetLatestCatalogAsync(string platform, CancellationToken token) =>
        _store.GetLatestCatalogAsync(platform, token);
}
