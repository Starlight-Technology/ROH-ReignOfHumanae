using ROH.Service.World.AssetArchitect;

namespace ROH.Site.Interfaces.Api;

public interface IAssetArchitectAdminService
{
    Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token = default);

    Task<AssetValidationReport?> GetValidationReportAsync(string? reportId, string? assetId, string? assetVersion, CancellationToken token = default);

    Task<AssetDescriptor?> InspectAssetAsync(string assetId, string? version, CancellationToken token = default);

    Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit = 100, CancellationToken token = default);

    Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token = default);

    Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit = 200, CancellationToken token = default);

    Task<AssetRequest> ApproveRequestAsync(string requestId, Guid reviewerId, string notes, CancellationToken token = default);

    Task<AssetDescriptor> AuthorizePublicationAsync(string assetId, string version, Guid reviewerId, CancellationToken token = default);

    Task<AssetRequest> ProcessRequestAsync(string requestId, CancellationToken token = default);

    Task<AssetRequest> RejectRequestAsync(string requestId, Guid reviewerId, string reason, CancellationToken token = default);

    Task<AssetRequest> RequestRegenerationAsync(string requestId, Guid reviewerId, string reason, CancellationToken token = default);
}
