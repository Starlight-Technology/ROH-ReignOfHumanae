using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using ROH.Service.Authentication;
using ROH.Service.World.AssetArchitect;
using ROH.Site.Api;
using ROH.Site.Interfaces.Helpers;
using ROH.StandardModels.World;
using ROH.WorldBuilder.Core;
using Xunit;

namespace ROH.Test.World;

public sealed class AssetArchitectAdminServiceTests
{
    private const string Key = "thisisaverysecurekeywith32charslong!";
    private const string OtherKey = "anotherverysecurekeywith32charslong!";
    private static readonly CancellationToken Token = CancellationToken.None;

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class FakeAuthenticationStateProvider(string token) : ICustomAuthenticationStateProvider
    {
        public string Token { get; set; } = token;

        public Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));

        public Task<string> GetToken() => Task.FromResult(Token);

        public Task<string> GetUser() => Task.FromResult("admin");

        public void Initialize()
        {
        }

        public Task MarkUserAsAuthenticated(string value)
        {
            Token = value;
            return Task.CompletedTask;
        }

        public Task MarkUserAsLoggedOut()
        {
            Token = string.Empty;
            return Task.CompletedTask;
        }

        public Task SetUserToken(string user = "", string token = "")
        {
            Token = token;
            return Task.CompletedTask;
        }
    }

    private sealed class CountingStore(IAssetArchitectStore inner) : IAssetArchitectStore
    {
        private int _listLatestCalls;
        private int _listRequestsCalls;
        private bool _failNextListLatest;

        public int ListLatestCalls => Volatile.Read(ref _listLatestCalls);
        public int ListRequestsCalls => Volatile.Read(ref _listRequestsCalls);

        public void FailNextListLatest() => _failNextListLatest = true;

        public Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token) => inner.SaveAssetAsync(asset, token);

        public Task<IReadOnlyList<AssetDescriptor>> ListLatestAssetsAsync(CancellationToken token)
        {
            Interlocked.Increment(ref _listLatestCalls);
            if (_failNextListLatest)
            {
                _failNextListLatest = false;
                throw new InvalidOperationException("Simulated store outage.");
            }
            return inner.ListLatestAssetsAsync(token);
        }

        public Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token) =>
            inner.ListAssetVersionsAsync(assetId, token);

        public Task<AssetDescriptor?> GetAssetAsync(string assetId, string? version, CancellationToken token) =>
            inner.GetAssetAsync(assetId, version, token);

        public Task SaveValidationReportAsync(AssetValidationReport report, CancellationToken token) =>
            inner.SaveValidationReportAsync(report, token);

        public Task<AssetValidationReport?> GetValidationReportAsync(string reportId, CancellationToken token) =>
            inner.GetValidationReportAsync(reportId, token);

        public Task<bool> TryCreateRequestAsync(AssetRequest request, CancellationToken token) =>
            inner.TryCreateRequestAsync(request, token);

        public Task<bool> TryTransitionRequestAsync(AssetRequest request, AssetRequestStatus expectedStatus, CancellationToken token) =>
            inner.TryTransitionRequestAsync(request, expectedStatus, token);

        public Task<IReadOnlyList<AssetRequest>> ReadRequestPageAsync(
            AssetRequestStatus status, string? afterId, int limit, CancellationToken token) =>
            inner.ReadRequestPageAsync(status, afterId, limit, token);

        public Task SaveRequestAsync(AssetRequest request, CancellationToken token) =>
            inner.SaveRequestAsync(request, token);

        public Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token) =>
            inner.GetRequestAsync(requestId, token);

        public Task<AssetRequest?> FindRequestByIdempotencyKeyAsync(Guid requesterId, string key, CancellationToken token) =>
            inner.FindRequestByIdempotencyKeyAsync(requesterId, key, token);

        public Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(
            AssetRequestStatus? status, int limit, CancellationToken token)
        {
            Interlocked.Increment(ref _listRequestsCalls);
            return inner.ListRequestsAsync(status, limit, token);
        }

        public Task SaveAuditAsync(AssetAuditRecord record, CancellationToken token) =>
            inner.SaveAuditAsync(record, token);

        public Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token) =>
            inner.ListAuditAsync(assetId, limit, token);
    }

    private static string CreateToken(
        Guid accountId,
        string key = Key,
        string issuer = JwtTokenValidator.Issuer,
        string audience = JwtTokenValidator.Audience,
        DateTime? expiresUtc = null)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.ASCII.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        DateTime expires = expiresUtc ?? DateTime.UtcNow.AddMinutes(5);
        DateTime notBefore = expiresUtc.HasValue ? expires.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(-1);
        var token = new JwtSecurityToken(
            issuer,
            audience,
            [new Claim(JwtRegisteredClaimNames.Sub, "admin"), new Claim(JwtRegisteredClaimNames.Jti, accountId.ToString())],
            notBefore: notBefore,
            expires: expires,
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static AssetRequirement Requirement(string id) => new(
        id,
        ProceduralAssetFactory.CategoryFor(ProceduralAssetKind.Rock),
        ProceduralAssetFactory.KindToken(ProceduralAssetKind.Rock),
        Array.Empty<string>(),
        "volcanic",
        "demon",
        "obsidian-fortress",
        AllowProceduralGeneration: true);

    private static (AssetArchitectSystem System, AssetArchitectAdminRuntime Runtime, AssetArchitectAdminService Service,
        FakeAuthenticationStateProvider Auth, Guid AdminId, Guid DemonId) CreateService(IAssetArchitectStore? store = null)
    {
        Guid adminId = Guid.NewGuid();
        Guid demonId = Guid.NewGuid();
        var runtime = new AssetArchitectAdminRuntime(
            new AssetArchitectSystem(store ?? new InMemoryAssetArchitectStore(), clock: new ManualClock()));
        var auth = new FakeAuthenticationStateProvider(string.Empty);
        var access = new AssetArchitectAdminAccess(new AssetArchitectAdminPolicy([adminId]), Key);
        var service = new AssetArchitectAdminService(runtime, auth, access);
        return (runtime.System, runtime, service, auth, adminId, demonId);
    }

    private static async Task<AssetRequest> QueueRequestAsync(AssetArchitectSystem system, Guid demonId, string key)
    {
        return await system.SubmitRequestAsync(demonId, AssetArchitectRequesterRole.TerritorialArchitect,
            "volcanic-region", Requirement("req-" + key), key, 10, Token);
    }

    [Fact]
    public async Task NonAdminAndInvalidTokensAreDeniedWithoutMutatingRequests()
    {
        (AssetArchitectSystem system, AssetArchitectAdminRuntime runtime, AssetArchitectAdminService service,
            FakeAuthenticationStateProvider auth, Guid adminId, Guid demonId) = CreateService();
        await runtime.EnsureInitializedAsync(Token);
        AssetRequest pending = await QueueRequestAsync(system, demonId, "denied-request");

        Guid outsider = Guid.NewGuid();
        string[] deniedTokens =
        [
            string.Empty,
            "not-a-jwt",
            CreateToken(adminId, key: OtherKey),
            CreateToken(adminId, expiresUtc: DateTime.UtcNow.AddMinutes(-2)),
            CreateToken(adminId, issuer: "other-issuer"),
            CreateToken(outsider, key: Key)
        ];

        foreach (string token in deniedTokens)
        {
            auth.Token = token;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.AuthorizeAsync());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListRequestsAsync(null));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ProcessPendingRequestsAsync());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ProcessRequestAsync(pending.RequestId));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ApproveRequestAsync(pending.RequestId, "x"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RejectRequestAsync(pending.RequestId, "x"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.AuthorizePublicationAsync("asset", "v1"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetLatestDistributionCatalogAsync("Windows64"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PublishDistributionCatalogAsync(
                "Windows64", "catalog", 1, 1, 5, null));
        }

        AssetRequest? reloaded = await system.GetRequestAsync(pending.RequestId, Token);
        Assert.NotNull(reloaded);
        Assert.Equal(AssetRequestStatus.Pending, reloaded!.Status);
        Assert.Equal(0, reloaded.Attempts);
        IReadOnlyList<AssetAuditRecord> auditAfterDenied = await system.ListAuditAsync(null, 100, Token);
        Assert.DoesNotContain(auditAfterDenied, a => a.Action.StartsWith("asset.", StringComparison.Ordinal));

        // An empty allowlist must fail closed even for an otherwise valid token.
        auth.Token = CreateToken(adminId);
        var closedAccess = new AssetArchitectAdminAccess(new AssetArchitectAdminPolicy([]), Key);
        var closedService = new AssetArchitectAdminService(runtime, auth, closedAccess);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => closedService.AuthorizeAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => closedService.ProcessPendingRequestsAsync());
    }

    [Fact]
    public async Task AdminTokenDrivesBoundedBatchAndDerivesReviewerForApprovalAndPublication()
    {
        (AssetArchitectSystem system, AssetArchitectAdminRuntime runtime, AssetArchitectAdminService service,
            FakeAuthenticationStateProvider auth, Guid adminId, Guid demonId) = CreateService();
        AssetRequest pending = await QueueRequestAsync(system, demonId, "admin-flow");
        auth.Token = CreateToken(adminId);

        Assert.Equal(adminId, await service.AuthorizeAsync());
        Assert.Single(await service.ListRequestsAsync(AssetRequestStatus.Pending));
        Assert.Equal(1, await service.ProcessPendingRequestsAsync(10));

        AssetRequest awaiting = (await service.GetRequestAsync(pending.RequestId))!;
        Assert.Equal(AssetRequestStatus.AwaitingReview, awaiting.Status);
        Assert.True(awaiting.RequiresHumanApproval);
        Assert.NotNull(awaiting.ResultAssetId);
        Assert.NotNull(await service.GetValidationReportAsync(awaiting.ValidationReportId, null, null));
        Assert.DoesNotContain(system.Catalog.ApprovedAssets, a => a.AssetId == awaiting.ResultAssetId);
        Assert.Empty(system.SearchAssets(new AssetSearchQuery(Category: "rock")));
        Assert.Equal(0, await service.ProcessPendingRequestsAsync(10));

        AssetRequest approved = await service.ApproveRequestAsync(pending.RequestId, "Reviewed by admin");
        Assert.Equal(AssetRequestStatus.Approved, approved.Status);
        Assert.False(approved.RequiresHumanApproval);
        Assert.Contains(approved.Events, e => e.Type == AssetRequestEventType.Approved &&
                                              e.Message.Contains(adminId.ToString("D"), StringComparison.Ordinal));

        IReadOnlyList<AssetAuditRecord> audit = await service.ListAuditAsync(awaiting.ResultAssetId, 100);
        AssetAuditRecord approvalAudit = Assert.Single(audit, a => a.Action == "asset.approved");
        Assert.Equal(adminId.ToString("D"), approvalAudit.ActorId);
        Assert.Equal(demonId, awaiting.RequesterId);

        AssetDescriptor descriptor = (await service.InspectAssetAsync(awaiting.ResultAssetId!, awaiting.ResultAssetVersion))!;
        Assert.Equal(AssetPublicationStatus.Approved, descriptor.PublicationStatus);
        Assert.NotEqual(AssetPublicationStatus.Published, descriptor.PublicationStatus);

        AssetDescriptor published = await service.AuthorizePublicationAsync(descriptor.AssetId, descriptor.Version);
        Assert.Equal(AssetPublicationStatus.Published, published.PublicationStatus);
        AssetRequest publishedRequest = (await service.GetRequestAsync(pending.RequestId))!;
        Assert.Equal(AssetRequestStatus.Published, publishedRequest.Status);
        IReadOnlyList<AssetAuditRecord> publishedAudit = await service.ListAuditAsync(descriptor.AssetId, 100);
        AssetAuditRecord publishRecord = Assert.Single(publishedAudit, a => a.Action == "asset.published");
        Assert.Equal(adminId.ToString("D"), publishRecord.ActorId);
    }

    [Fact]
    public async Task DistributionCatalogRequiresAdminAndIncludesOnlyExplicitlyPublishedAssets()
    {
        (AssetArchitectSystem system, AssetArchitectAdminRuntime runtime, AssetArchitectAdminService service,
            FakeAuthenticationStateProvider auth, Guid adminId, Guid demonId) = CreateService();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetLatestDistributionCatalogAsync("Windows64"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PublishDistributionCatalogAsync(
            "Windows64", "roh-content", 1, 1, 5, null));

        auth.Token = CreateToken(adminId);
        Assert.Null(await service.GetLatestDistributionCatalogAsync("Windows64"));
        AssetRequest pending = await QueueRequestAsync(system, demonId, "catalog-flow");
        Assert.Equal(1, await service.ProcessPendingRequestsAsync(10));
        await service.ApproveRequestAsync(pending.RequestId, "Approved but not published");
        AssetRequest awaiting = (await service.GetRequestAsync(pending.RequestId))!;

        AssetDistributionCatalog draft = await service.PublishDistributionCatalogAsync(
            "Windows64", "roh-content", 1, 1, 5, "https://cdn.example/assets/");
        Assert.Empty(draft.Bundles);
        AssetDistributionCatalog? reloadedDraft = await service.GetLatestDistributionCatalogAsync("Windows64");
        Assert.NotNull(reloadedDraft);
        Assert.Equal(1, reloadedDraft!.CatalogVersion);
        Assert.Empty(reloadedDraft.Bundles);
        Assert.Null(await service.GetLatestDistributionCatalogAsync("LinuxServer"));

        AssetDescriptor published = await service.AuthorizePublicationAsync(
            awaiting.ResultAssetId!, awaiting.ResultAssetVersion!);
        AssetDistributionCatalog catalog = await service.PublishDistributionCatalogAsync(
            "Windows64", "roh-content", 2, 1, 5, "https://cdn.example/assets/");
        AssetDistributionBundle bundle = Assert.Single(catalog.Bundles);
        Assert.Equal(published.AssetId, bundle.AssetId);
        Assert.Equal(published.Version, bundle.AssetVersion);
        Assert.Equal("https://cdn.example/assets/" + bundle.BundleId + ".bundle", bundle.RemoteUrl);
        Assert.True(bundle.ByteSize > 0);
        Assert.NotEmpty(bundle.BundleHash);

        AssetDistributionCatalog? latest = await service.GetLatestDistributionCatalogAsync("windows64");
        Assert.Equal(2, latest!.CatalogVersion);

        auth.Token = CreateToken(Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PublishDistributionCatalogAsync(
            "Windows64", "roh-content", 3, 1, 5, null));
        auth.Token = CreateToken(adminId);
        Assert.Equal(2, (await service.GetLatestDistributionCatalogAsync("Windows64"))!.CatalogVersion);
    }

    [Fact]
    public async Task RuntimeInitializesOnceRecoversInterruptedRequestsAndRetriesAfterTransientFailure()
    {
        var inner = new InMemoryAssetArchitectStore();
        var store = new CountingStore(inner);
        (AssetArchitectSystem system, AssetArchitectAdminRuntime runtime, _, _, _, Guid demonId) = CreateService(store);
        AssetRequest interrupted = await system.SubmitRequestAsync(demonId,
            AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("interrupted-runtime"), "interrupted-runtime", 10, Token);
        await store.SaveRequestAsync(interrupted with { Status = AssetRequestStatus.Resolving }, Token);

        store.FailNextListLatest();
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.EnsureInitializedAsync(Token));
        Assert.Equal(1, store.ListLatestCalls);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => runtime.EnsureInitializedAsync(Token)));
        await runtime.EnsureInitializedAsync(Token);
        Assert.Equal(2, store.ListLatestCalls);
        AssetRequest recovered = (await system.GetRequestAsync(interrupted.RequestId, Token))!;
        Assert.Equal(AssetRequestStatus.Pending, recovered.Status);
    }

    [Mongo]
    public async Task AdminReviewerAndPublicationPersistInMongoAcrossRestart()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=10000");
        var db = mongo.GetDatabase("roh_admin_architect_smoke_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new MongoAssetArchitectStore(db);
            Guid adminId = Guid.NewGuid();
            Guid demonId = Guid.NewGuid();
            var clock = new ManualClock();
            var runtime = new AssetArchitectAdminRuntime(new AssetArchitectSystem(store, clock: clock));
            var auth = new FakeAuthenticationStateProvider(string.Empty);
            var service = new AssetArchitectAdminService(runtime, auth,
                new AssetArchitectAdminAccess(new AssetArchitectAdminPolicy([adminId]), Key));
            await runtime.EnsureInitializedAsync(token);
            AssetRequest pending = await runtime.System.SubmitRequestAsync(demonId,
                AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
                Requirement("mongo-admin-rock"), "mongo-admin-key", 10, token);
            auth.Token = CreateToken(adminId);

            Assert.Equal(1, await service.ProcessPendingRequestsAsync(5, token));
            AssetRequest approved = await service.ApproveRequestAsync(pending.RequestId, "Mongo review", token);
            Assert.Equal(AssetRequestStatus.Approved, approved.Status);

            var restartedRuntime = new AssetArchitectAdminRuntime(
                new AssetArchitectSystem(store, clock: clock), new MongoAssetDistributionStore(db));
            var restartedService = new AssetArchitectAdminService(restartedRuntime, auth,
                new AssetArchitectAdminAccess(new AssetArchitectAdminPolicy([adminId]), Key));
            AssetRequest reloaded = (await restartedService.GetRequestAsync(pending.RequestId, token))!;
            Assert.Equal(AssetRequestStatus.Approved, reloaded.Status);
            AssetDescriptor asset = (await restartedService.InspectAssetAsync(
                reloaded.ResultAssetId!, reloaded.ResultAssetVersion, token))!;
            Assert.Equal(AssetPublicationStatus.Approved, asset.PublicationStatus);
            IReadOnlyList<AssetAuditRecord> audit = await restartedService.ListAuditAsync(asset.AssetId, 100, token);
            Assert.Contains(audit, a => a.Action == "asset.approved" && a.ActorId == adminId.ToString("D"));

            AssetDescriptor published = await restartedService.AuthorizePublicationAsync(
                asset.AssetId, asset.Version, token);
            Assert.Equal(AssetPublicationStatus.Published, published.PublicationStatus);
            AssetRequest publishedRequest = (await restartedService.GetRequestAsync(pending.RequestId, token))!;
            Assert.Equal(AssetRequestStatus.Published, publishedRequest.Status);

            AssetDistributionCatalog catalog = await restartedService.PublishDistributionCatalogAsync(
                "Windows64", "mongo-content", 1, 1, 5, "https://cdn.example/assets/", token);
            AssetDistributionBundle bundle = Assert.Single(catalog.Bundles);
            Assert.Equal(asset.AssetId, bundle.AssetId);
            var catalogRuntime = new AssetArchitectAdminRuntime(
                new AssetArchitectSystem(store, clock: clock), new MongoAssetDistributionStore(db));
            var catalogService = new AssetArchitectAdminService(catalogRuntime, auth,
                new AssetArchitectAdminAccess(new AssetArchitectAdminPolicy([adminId]), Key));
            AssetDistributionCatalog? reloadedCatalog = await catalogService.GetLatestDistributionCatalogAsync("Windows64", token);
            Assert.NotNull(reloadedCatalog);
            Assert.Equal(1, reloadedCatalog!.CatalogVersion);
            Assert.Equal(bundle.BundleId, Assert.Single(reloadedCatalog.Bundles).BundleId);
        }
        finally
        {
            await mongo.DropDatabaseAsync(db.DatabaseNamespace.DatabaseName);
        }
    }
}
