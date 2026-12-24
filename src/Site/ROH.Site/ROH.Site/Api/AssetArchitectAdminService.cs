using MongoDB.Driver;

using ROH.Service.World.AssetArchitect;
using ROH.Site.Interfaces.Api;

namespace ROH.Site.Api;

/// <summary>
/// Server-side admin adapter for the ROH Asset Architect. Uses durable MongoDB
/// persistence when a world connection string is configured and falls back to
/// an in-memory store for local development. Admin actions still require an
/// authenticated reviewer and never auto-publish newly generated assets.
/// </summary>
public sealed class AssetArchitectAdminService : IAssetArchitectAdminService
{
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly AssetArchitectSystem _system;
    private bool _initialized;

    public AssetArchitectAdminService()
        : this(new AssetArchitectSystem(CreateStore()))
    {
    }

    public AssetArchitectAdminService(AssetArchitectSystem system)
    {
        _system = system ?? throw new ArgumentNullException(nameof(system));
    }

    private static IAssetArchitectStore CreateStore()
    {
        string? connectionString = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("ROH_MONGO_PLAYER_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
            return new InMemoryAssetArchitectStore();
        string database = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_DATABASE") ?? "ROHWorld";
        MongoClient client = new(connectionString);
        return new MongoAssetArchitectStore(client.GetDatabase(database));
    }

    private async Task EnsureInitializedAsync(CancellationToken token)
    {
        if (_initialized) return;
        await _initGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            await _system.InitializeAsync(token).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.GetRequestAsync(requestId, token).ConfigureAwait(false);
    }

    public async Task<AssetValidationReport?> GetValidationReportAsync(string? reportId, string? assetId, string? assetVersion, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.GetValidationReportAsync(reportId, assetId, assetVersion, token).ConfigureAwait(false);
    }

    public async Task<AssetDescriptor?> InspectAssetAsync(string assetId, string? version, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.InspectAssetAsync(assetId, version, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit = 100, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.ListAuditAsync(assetId, limit, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.ListAssetVersionsAsync(assetId, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit = 200, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.ListRequestsAsync(status, limit, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> ApproveRequestAsync(string requestId, Guid reviewerId, string notes, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.ApproveRequestAsync(requestId, reviewerId, notes, token).ConfigureAwait(false);
    }

    public async Task<AssetDescriptor> AuthorizePublicationAsync(string assetId, string version, Guid reviewerId, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.AuthorizePublicationAsync(assetId, version, reviewerId, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> ProcessRequestAsync(string requestId, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.ProcessRequestAsync(requestId, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> RejectRequestAsync(string requestId, Guid reviewerId, string reason, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.RejectRequestAsync(requestId, reviewerId, reason, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> RequestRegenerationAsync(string requestId, Guid reviewerId, string reason, CancellationToken token = default)
    {
        await EnsureInitializedAsync(token).ConfigureAwait(false);
        return await _system.RequestRegenerationAsync(requestId, reviewerId, reason, token).ConfigureAwait(false);
    }
}
