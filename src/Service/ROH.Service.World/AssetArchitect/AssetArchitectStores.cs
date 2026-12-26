using System.Text.Json;
using MongoDB.Driver;

namespace ROH.Service.World.AssetArchitect;

internal static class AssetArchitectJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("Persisted asset architect payload is invalid.");
}

public sealed class InMemoryAssetArchitectStore : IAssetArchitectStore
{
    private sealed record AssetDoc(string Id, string AssetId, string Version, bool IsLatest, DateTime UpdatedUtc, string PayloadJson);
    private sealed record ReportDoc(string Id, string PayloadJson);
    private sealed record RequestDoc(string Id, string IdempotencyKey, Guid RequesterId, AssetRequestStatus Status,
        DateTime UpdatedUtc, string PayloadJson);
    private sealed record AuditDoc(string Id, string? AssetId, DateTime TimestampUtc, string PayloadJson);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AssetDoc> _assets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReportDoc> _reports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RequestDoc> _requests = new(StringComparer.Ordinal);
    private readonly List<AuditDoc> _audit = new();

    public Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            foreach (string key in _assets.Where(kv => kv.Value.AssetId == asset.AssetId && kv.Value.IsLatest)
                         .Select(kv => kv.Key).ToArray())
            {
                AssetDoc old = _assets[key];
                _assets[key] = old with { IsLatest = false };
            }
            string id = asset.AssetId + "@" + asset.Version;
            _assets[id] = new AssetDoc(id, asset.AssetId, asset.Version, true,
                asset.UpdatedUtc ?? DateTime.UtcNow, AssetArchitectJson.Serialize(asset));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AssetDescriptor>> ListLatestAssetsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<AssetDescriptor>>(_assets.Values
                .Where(d => d.IsLatest)
                .OrderBy(d => d.AssetId, StringComparer.Ordinal)
                .Select(d => AssetArchitectJson.Deserialize<AssetDescriptor>(d.PayloadJson))
                .ToArray());
        }
    }

    public Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<AssetDescriptor>>(_assets.Values
                .Where(d => d.AssetId == assetId)
                .OrderByDescending(d => d.UpdatedUtc)
                .ThenBy(d => d.Version, StringComparer.Ordinal)
                .Select(d => AssetArchitectJson.Deserialize<AssetDescriptor>(d.PayloadJson))
                .ToArray());
        }
    }

    public Task<AssetDescriptor?> GetAssetAsync(string assetId, string? version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            AssetDoc? doc;
            if (!string.IsNullOrWhiteSpace(version))
            {
                _assets.TryGetValue(assetId + "@" + version, out doc);
            }
            else
            {
                doc = _assets.Values.Where(d => d.AssetId == assetId && d.IsLatest)
                    .OrderByDescending(d => d.UpdatedUtc).FirstOrDefault();
            }
            return Task.FromResult(doc is null ? null : AssetArchitectJson.Deserialize<AssetDescriptor>(doc.PayloadJson));
        }
    }

    public Task SaveValidationReportAsync(AssetValidationReport report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _reports[report.ReportId] = new ReportDoc(report.ReportId, AssetArchitectJson.Serialize(report));
        }
        return Task.CompletedTask;
    }

    public Task<AssetValidationReport?> GetValidationReportAsync(string reportId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_reports.TryGetValue(reportId, out ReportDoc? doc)
                ? AssetArchitectJson.Deserialize<AssetValidationReport>(doc.PayloadJson)
                : null);
        }
    }

    private static RequestDoc ToRequestDoc(AssetRequest request) =>
        new(request.RequestId, request.IdempotencyKey, request.RequesterId, request.Status,
            request.UpdatedUtc, AssetArchitectJson.Serialize(request));

    public Task<bool> TryCreateRequestAsync(AssetRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_requests.TryAdd(request.RequestId, ToRequestDoc(request)));
        }
    }

    public Task<bool> TryTransitionRequestAsync(AssetRequest request, AssetRequestStatus expectedStatus, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_requests.TryGetValue(request.RequestId, out var current) || current.Status != expectedStatus)
                return Task.FromResult(false);
            _requests[request.RequestId] = ToRequestDoc(request);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<AssetRequest>> ReadRequestPageAsync(
        AssetRequestStatus status, string? afterId, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<AssetRequest>>(_requests.Values
                .Where(d => d.Status == status && string.CompareOrdinal(d.Id, afterId) > 0)
                .OrderBy(d => d.Id, StringComparer.Ordinal)
                .Take(Math.Clamp(limit, 1, 500))
                .Select(d => AssetArchitectJson.Deserialize<AssetRequest>(d.PayloadJson))
                .ToArray());
        }
    }

    public Task SaveRequestAsync(AssetRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _requests[request.RequestId] = ToRequestDoc(request);
        }
        return Task.CompletedTask;
    }

    public Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_requests.TryGetValue(requestId, out RequestDoc? doc)
                ? AssetArchitectJson.Deserialize<AssetRequest>(doc.PayloadJson)
                : null);
        }
    }

    public Task<AssetRequest?> FindRequestByIdempotencyKeyAsync(Guid requesterId, string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            RequestDoc? doc = _requests.Values.FirstOrDefault(r =>
                r.RequesterId == requesterId && r.IdempotencyKey == key);
            return Task.FromResult(doc is null ? null : AssetArchitectJson.Deserialize<AssetRequest>(doc.PayloadJson));
        }
    }

    public Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IEnumerable<AssetRequest> items = _requests.Values
                .Select(r => AssetArchitectJson.Deserialize<AssetRequest>(r.PayloadJson));
            if (status.HasValue) items = items.Where(r => r.Status == status.Value);
            return Task.FromResult<IReadOnlyList<AssetRequest>>(items
                .OrderByDescending(r => r.Priority)
                .ThenBy(r => r.CreatedUtc)
                .ThenBy(r => r.RequestId, StringComparer.Ordinal)
                .Take(Math.Clamp(limit, 1, 500))
                .ToArray());
        }
    }

    public Task SaveAuditAsync(AssetAuditRecord record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _audit.Add(new AuditDoc(record.Id, record.AssetId, record.TimestampUtc, AssetArchitectJson.Serialize(record)));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IEnumerable<AuditDoc> items = _audit;
            if (!string.IsNullOrWhiteSpace(assetId)) items = items.Where(a => a.AssetId == assetId);
            return Task.FromResult<IReadOnlyList<AssetAuditRecord>>(items
                .OrderByDescending(a => a.TimestampUtc)
                .Take(Math.Clamp(limit, 1, 500))
                .Select(a => AssetArchitectJson.Deserialize<AssetAuditRecord>(a.PayloadJson))
                .ToArray());
        }
    }
}

public sealed class MongoAssetArchitectStore : IAssetArchitectStore
{
    private sealed record AssetDoc(
        string Id, string AssetId, string Version, string Category, int PublicationStatus, bool IsLatest,
        DateTime UpdatedUtc, string PayloadJson);
    private sealed record ReportDoc(string Id, string AssetId, string Version, bool Passed, DateTime GeneratedUtc, string PayloadJson);
    private sealed record RequestDoc(
        string Id, string IdempotencyKey, int Status, int Priority, DateTime CreatedUtc, DateTime UpdatedUtc, string PayloadJson)
    {
        public string? RequesterId { get; init; }
    }
    private sealed record AuditDoc(string Id, string AssetId, DateTime TimestampUtc, string PayloadJson);

    private readonly IMongoCollection<AssetDoc> _assets;
    private readonly IMongoCollection<ReportDoc> _reports;
    private readonly IMongoCollection<RequestDoc> _requests;
    private readonly IMongoCollection<AuditDoc> _audit;

    public MongoAssetArchitectStore(IMongoDatabase database)
    {
        if (database is null) throw new ArgumentNullException(nameof(database));
        _assets = database.GetCollection<AssetDoc>("world_asset_definitions").WithWriteConcern(WriteConcern.WMajority);
        _reports = database.GetCollection<ReportDoc>("world_asset_validation_reports").WithWriteConcern(WriteConcern.WMajority);
        _requests = database.GetCollection<RequestDoc>("world_asset_requests").WithWriteConcern(WriteConcern.WMajority);
        _audit = database.GetCollection<AuditDoc>("world_asset_audit").WithWriteConcern(WriteConcern.WMajority);
    }

    public async Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DateTime updated = asset.UpdatedUtc ?? DateTime.UtcNow;
        var latestFilter = Builders<AssetDoc>.Filter.Eq(d => d.AssetId, asset.AssetId);
        var unsetLatest = Builders<AssetDoc>.Update.Set(d => d.IsLatest, false);
        await _assets.UpdateManyAsync(latestFilter, unsetLatest, cancellationToken: token).ConfigureAwait(false);
        string id = asset.AssetId + "@" + asset.Version;
        AssetDoc doc = new(id, asset.AssetId, asset.Version, asset.Category, (int)asset.PublicationStatus, true, updated,
            AssetArchitectJson.Serialize(asset));
        await _assets.ReplaceOneAsync(d => d.Id == id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetDescriptor>> ListLatestAssetsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        List<AssetDoc> docs = await _assets.Find(d => d.IsLatest).SortBy(d => d.AssetId).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(d => AssetArchitectJson.Deserialize<AssetDescriptor>(d.PayloadJson)).ToArray();
    }

    public async Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        List<AssetDoc> docs = await _assets.Find(d => d.AssetId == assetId)
            .SortByDescending(d => d.UpdatedUtc).ThenBy(d => d.Version).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(d => AssetArchitectJson.Deserialize<AssetDescriptor>(d.PayloadJson)).ToArray();
    }

    public async Task<AssetDescriptor?> GetAssetAsync(string assetId, string? version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AssetDoc? doc;
        if (!string.IsNullOrWhiteSpace(version))
        {
            string id = assetId + "@" + version;
            doc = await _assets.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        }
        else
        {
            doc = await _assets.Find(d => d.AssetId == assetId && d.IsLatest)
                .SortByDescending(d => d.UpdatedUtc).FirstOrDefaultAsync(token).ConfigureAwait(false);
        }
        return doc is null ? null : AssetArchitectJson.Deserialize<AssetDescriptor>(doc.PayloadJson);
    }

    public async Task SaveValidationReportAsync(AssetValidationReport report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ReportDoc doc = new(report.ReportId, report.AssetId, report.AssetVersion, report.Passed,
            report.GeneratedUtc, AssetArchitectJson.Serialize(report));
        await _reports.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<AssetValidationReport?> GetValidationReportAsync(string reportId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ReportDoc? doc = await _reports.Find(d => d.Id == reportId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc is null ? null : AssetArchitectJson.Deserialize<AssetValidationReport>(doc.PayloadJson);
    }

    private static RequestDoc ToRequestDoc(AssetRequest request) =>
        new(request.RequestId, request.IdempotencyKey, (int)request.Status, request.Priority,
            request.CreatedUtc, request.UpdatedUtc, AssetArchitectJson.Serialize(request))
        {
            RequesterId = request.RequesterId.ToString("D")
        };

    public async Task<bool> TryCreateRequestAsync(AssetRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await _requests.InsertOneAsync(ToRequestDoc(request), cancellationToken: token).ConfigureAwait(false);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    public async Task<bool> TryTransitionRequestAsync(AssetRequest request, AssetRequestStatus expectedStatus, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await _requests.ReplaceOneAsync(
            d => d.Id == request.RequestId && d.Status == (int)expectedStatus,
            ToRequestDoc(request), cancellationToken: token).ConfigureAwait(false);
        return result.MatchedCount == 1;
    }

    public async Task<IReadOnlyList<AssetRequest>> ReadRequestPageAsync(
        AssetRequestStatus status, string? afterId, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var filters = Builders<RequestDoc>.Filter;
        var filter = filters.Eq(d => d.Status, (int)status);
        if (afterId is not null) filter &= filters.Gt(d => d.Id, afterId);
        var docs = await _requests.Find(filter).SortBy(d => d.Id)
            .Limit(Math.Clamp(limit, 1, 500)).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(d =>
        {
            var request = AssetArchitectJson.Deserialize<AssetRequest>(d.PayloadJson);
            if (request.RequestId != d.Id || request.Status != status)
                throw new InvalidDataException("Inconsistent asset request in maintenance page.");
            return request;
        }).ToArray();
    }

    public async Task SaveRequestAsync(AssetRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequestDoc doc = ToRequestDoc(request);
        await _requests.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequestDoc? doc = await _requests.Find(d => d.Id == requestId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc is null ? null : AssetArchitectJson.Deserialize<AssetRequest>(doc.PayloadJson);
    }

    public async Task<AssetRequest?> FindRequestByIdempotencyKeyAsync(Guid requesterId, string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string id = AssetArchitectSystem.RequestIdFor(requesterId, key);
        RequestDoc? doc = await _requests.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (doc is null) return null;

        // Legacy documents carry the requester only inside PayloadJson. Never
        // return or overwrite an inconsistent document, even on a matching ID.
        var request = AssetArchitectJson.Deserialize<AssetRequest>(doc.PayloadJson);
        if (request.RequestId != id || request.RequesterId != requesterId || request.IdempotencyKey != key ||
            doc.IdempotencyKey != key || (doc.RequesterId is not null && doc.RequesterId != requesterId.ToString("D")))
            throw new InvalidDataException("Persisted asset request identity does not match its lookup key.");
        return request;
    }

    public async Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FilterDefinition<RequestDoc> filter = status.HasValue
            ? Builders<RequestDoc>.Filter.Eq(d => d.Status, (int)status.Value)
            : Builders<RequestDoc>.Filter.Empty;
        List<RequestDoc> docs = await _requests.Find(filter)
            .SortByDescending(d => d.Priority).ThenBy(d => d.CreatedUtc).ThenBy(d => d.Id)
            .Limit(Math.Clamp(limit, 1, 500))
            .ToListAsync(token).ConfigureAwait(false);
        return docs.Select(d => AssetArchitectJson.Deserialize<AssetRequest>(d.PayloadJson)).ToArray();
    }

    public async Task SaveAuditAsync(AssetAuditRecord record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AuditDoc doc = new(record.Id, record.AssetId, record.TimestampUtc, AssetArchitectJson.Serialize(record));
        await _audit.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FilterDefinition<AuditDoc> filter = string.IsNullOrWhiteSpace(assetId)
            ? Builders<AuditDoc>.Filter.Empty
            : Builders<AuditDoc>.Filter.Eq(d => d.AssetId, assetId);
        List<AuditDoc> docs = await _audit.Find(filter)
            .SortByDescending(d => d.TimestampUtc)
            .Limit(Math.Clamp(limit, 1, 500))
            .ToListAsync(token).ConfigureAwait(false);
        return docs.Select(d => AssetArchitectJson.Deserialize<AssetAuditRecord>(d.PayloadJson)).ToArray();
    }
}
