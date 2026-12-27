using ROH.Service.World.AssetArchitect;
using ROH.Site.Interfaces.Api;
using ROH.Site.Interfaces.Helpers;

namespace ROH.Site.Api;

/// <summary>
/// Server-side admin adapter for the ROH Asset Architect. Every operation
/// validates the caller JWT on the server and requires an allowlisted admin
/// account; reviewer identities are derived from that validated token, never
/// supplied by the client. Newly generated assets still require explicit human
/// approval and publication.
/// </summary>
public sealed class AssetArchitectAdminService : IAssetArchitectAdminService
{
    private readonly AssetArchitectAdminRuntime _runtime;
    private readonly ICustomAuthenticationStateProvider _authentication;
    private readonly AssetArchitectAdminAccess _access;

    public AssetArchitectAdminService(
        AssetArchitectAdminRuntime runtime,
        ICustomAuthenticationStateProvider authentication,
        AssetArchitectAdminAccess access)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
        _access = access ?? throw new ArgumentNullException(nameof(access));
    }

    public async Task<Guid> AuthorizeAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string jwt = await _authentication.GetToken();
        if (!_access.TryAuthenticate(jwt, out Guid accountId))
            throw new UnauthorizedAccessException(
                "Asset Architect administration requires an authenticated account listed in ROH_ASSET_ARCHITECT_ADMIN_IDS.");
        await _runtime.EnsureInitializedAsync(token).ConfigureAwait(false);
        return accountId;
    }

    private AssetArchitectSystem System => _runtime.System;

    public async Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.GetRequestAsync(requestId, token).ConfigureAwait(false);
    }

    public async Task<AssetValidationReport?> GetValidationReportAsync(string? reportId, string? assetId, string? assetVersion, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.GetValidationReportAsync(reportId, assetId, assetVersion, token).ConfigureAwait(false);
    }

    public async Task<AssetDescriptor?> InspectAssetAsync(string assetId, string? version, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.InspectAssetAsync(assetId, version, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit = 100, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.ListAuditAsync(assetId, limit, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.ListAssetVersionsAsync(assetId, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit = 200, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.ListRequestsAsync(status, limit, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> ApproveRequestAsync(string requestId, string notes, CancellationToken token = default)
    {
        Guid reviewerId = await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.ApproveRequestAsync(requestId, reviewerId, notes, token).ConfigureAwait(false);
    }

    public async Task<AssetDescriptor> AuthorizePublicationAsync(string assetId, string version, CancellationToken token = default)
    {
        Guid reviewerId = await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.AuthorizePublicationAsync(assetId, version, reviewerId, token).ConfigureAwait(false);
    }

    public async Task<AssetDistributionCatalog?> GetLatestDistributionCatalogAsync(string platform, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(platform))
            throw new ArgumentException("A platform is required.", nameof(platform));
        return await _runtime.Distribution.GetLatestCatalogAsync(platform.Trim(), token).ConfigureAwait(false);
    }

    public async Task<AssetDistributionCatalog> PublishDistributionCatalogAsync(
        string platform,
        string catalogId,
        int catalogVersion,
        int minimumClientVersion,
        int maximumClientVersion,
        string? remoteBaseUrl,
        CancellationToken token = default)
    {
        Guid developerId = await AuthorizeAsync(token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(platform))
            throw new ArgumentException("A platform is required.", nameof(platform));
        if (string.IsNullOrWhiteSpace(catalogId))
            throw new ArgumentException("A catalog id is required.", nameof(catalogId));
        return await _runtime.Distribution.PublishCatalogAsync(
            platform.Trim(),
            catalogId.Trim(),
            catalogVersion,
            minimumClientVersion,
            maximumClientVersion,
            string.IsNullOrWhiteSpace(remoteBaseUrl) ? null : remoteBaseUrl.Trim(),
            developerId,
            token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> ProcessRequestAsync(string requestId, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.ProcessRequestAsync(requestId, token).ConfigureAwait(false);
    }

    public async Task<int> ProcessPendingRequestsAsync(int maxRequests = 10, CancellationToken token = default)
    {
        await AuthorizeAsync(token).ConfigureAwait(false);
        IReadOnlyList<AssetRequest> processed =
            await System.ProcessPendingRequestsAsync(maxRequests, token).ConfigureAwait(false);
        return processed.Count;
    }

    public async Task<AssetRequest> RejectRequestAsync(string requestId, string reason, CancellationToken token = default)
    {
        Guid reviewerId = await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.RejectRequestAsync(requestId, reviewerId, reason, token).ConfigureAwait(false);
    }

    public async Task<AssetRequest> RequestRegenerationAsync(string requestId, string reason, CancellationToken token = default)
    {
        Guid reviewerId = await AuthorizeAsync(token).ConfigureAwait(false);
        return await System.RequestRegenerationAsync(requestId, reviewerId, reason, token).ConfigureAwait(false);
    }
}
