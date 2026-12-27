using ROH.Service.World.AssetArchitect;

namespace ROH.Site.Interfaces.Api;

public interface IAssetArchitectAdminService
{
    Task<Guid> AuthorizeAsync(CancellationToken token = default);

    Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token = default);

    Task<AssetValidationReport?> GetValidationReportAsync(string? reportId, string? assetId, string? assetVersion, CancellationToken token = default);

    Task<AssetDescriptor?> InspectAssetAsync(string assetId, string? version, CancellationToken token = default);

    Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit = 100, CancellationToken token = default);

    Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token = default);

    Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit = 200, CancellationToken token = default);

    Task<AssetRequest> ApproveRequestAsync(string requestId, string notes, CancellationToken token = default);

    Task<AssetDescriptor> AuthorizePublicationAsync(string assetId, string version, CancellationToken token = default);

    Task<AssetDistributionCatalog?> GetLatestDistributionCatalogAsync(string platform, CancellationToken token = default);

    Task<AssetDistributionCatalog> PublishDistributionCatalogAsync(
        string platform,
        string catalogId,
        int catalogVersion,
        int minimumClientVersion,
        int maximumClientVersion,
        string? remoteBaseUrl,
        CancellationToken token = default);

    Task<AssetRequest> ProcessRequestAsync(string requestId, CancellationToken token = default);

    Task<int> ProcessPendingRequestsAsync(int maxRequests = 10, CancellationToken token = default);

    Task<AssetRequest> RejectRequestAsync(string requestId, string reason, CancellationToken token = default);

    Task<AssetRequest> RequestRegenerationAsync(string requestId, string reason, CancellationToken token = default);
}
