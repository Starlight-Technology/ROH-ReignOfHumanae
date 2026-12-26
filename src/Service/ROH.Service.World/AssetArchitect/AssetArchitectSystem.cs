using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using ROH.StandardModels.World;
using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

public sealed record WorldBuilderAssetAvailability(
    string AssetId,
    string Version,
    string Category,
    string Subcategory,
    string? AddressableAddress,
    AssetDimension Dimensions,
    bool HasColliders,
    IReadOnlyList<string> SemanticTags,
    AssetSourceKind SourceKind);

public sealed record AssetGenerationResult(
    AssetDescriptor Descriptor,
    AssetValidationReport Validation,
    IReadOnlyList<ProceduralMeshData>? Meshes,
    IReadOnlyList<ProceduralTextureData>? Textures);

/// <summary>
/// Central Asset Architect coordinator: semantic catalog, resolver, persistent
/// request queue, automatic validation and supervised approval/publication.
/// It works fully offline with deterministic generators and never auto-publishes
/// newly generated assets.
/// </summary>
public sealed class AssetArchitectSystem
{
    private readonly IAssetArchitectStore _store;
    private readonly AssetCatalog _catalog;
    private readonly AssetResolver _resolver;
    private readonly AssetValidator _validator;
    private readonly IProceduralAssetProvider _procedural;
    private readonly IBlenderAssetProvider _blender;
    private readonly ExternalProviderRegistry _externalProviders;
    private readonly AssetArchitectOptions _options;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly SemaphoreSlim _submitGate = new(1, 1);
    private readonly SemaphoreSlim _pendingBatchGate = new(1, 1);
    public const int MaxProcessingAttempts = 3;
    public const int MaxPendingBatchSize = 20;

    public AssetCatalog Catalog => _catalog;
    public AssetValidator Validator => _validator;
    public AssetArchitectOptions Options => _options;

    public AssetArchitectSystem(
        IAssetArchitectStore store,
        IProceduralAssetProvider? procedural = null,
        IBlenderAssetProvider? blender = null,
        ExternalProviderRegistry? externalProviders = null,
        ILicensedExternalSearch? licensedSearch = null,
        AssetValidationPolicy? validationPolicy = null,
        AssetArchitectOptions? options = null,
        TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? new AssetArchitectOptions();
        _clock = clock ?? TimeProvider.System;
        _catalog = new AssetCatalog();
        _validator = new AssetValidator(validationPolicy, _clock);
        _procedural = procedural ?? new WorldBuilderProceduralAssetProvider();
        _blender = blender ?? new BlenderCliAssetProvider(clock: _clock);
        _externalProviders = externalProviders ?? new ExternalProviderRegistry();
        _resolver = new AssetResolver(_catalog, new ModularAssetComposer(), _blender, _externalProviders,
            licensedSearch, _options, _clock);
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        IReadOnlyList<AssetDescriptor> assets = await _store.ListLatestAssetsAsync(token).ConfigureAwait(false);
        _catalog.Clear();
        foreach (AssetDescriptor asset in assets) _catalog.AddOrReplace(asset);
        await RecoverInterruptedRequestsAsync(token).ConfigureAwait(false);
    }

    private async IAsyncEnumerable<AssetRequest> EnumerateRequestsAsync(
        AssetRequestStatus status, [EnumeratorCancellation] CancellationToken token)
    {
        // Updating a request removes it from the status filter. Paging by offset would skip rows.
        const int pageSize = 100;
        string? afterId = null;
        while (true)
        {
            var page = await _store.ReadRequestPageAsync(status, afterId, pageSize, token).ConfigureAwait(false);
            foreach (var request in page)
            {
                token.ThrowIfCancellationRequested();
                if (string.CompareOrdinal(request.RequestId, afterId) <= 0)
                    throw new InvalidDataException("Asset request cursor did not advance.");
                afterId = request.RequestId;
                yield return request;
            }
            if (page.Count < pageSize) yield break;
        }
    }

    public async Task RecoverInterruptedRequestsAsync(CancellationToken token)
    {
        await foreach (var request in EnumerateRequestsAsync(AssetRequestStatus.Resolving, token).ConfigureAwait(false))
        {
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            AssetRequest recovered = request with
            {
                Status = AssetRequestStatus.Pending,
                UpdatedUtc = now,
                Events = AppendEvent(request.Events, AssetRequestEventType.Created,
                    "Request recovered from interrupted Resolving state after restart.", _options.MaxRequestEvents, now)
            };
            await _store.TryTransitionRequestAsync(recovered, AssetRequestStatus.Resolving, token).ConfigureAwait(false);
        }
    }

    public async Task<AssetRequest> SubmitRequestAsync(
        Guid requesterId,
        AssetArchitectRequesterRole requesterRole,
        string? worldId,
        AssetRequirement requirement,
        string idempotencyKey,
        int priority,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (requesterId == Guid.Empty) throw new ArgumentException("Requester identity is required.", nameof(requesterId));
        if (requirement is null) throw new ArgumentNullException(nameof(requirement));
        if (string.IsNullOrWhiteSpace(requirement.RequirementId) || requirement.RequirementId.Length > 96)
            throw new ArgumentException("RequirementId is required (max 96 chars).", nameof(requirement));
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
            throw new ArgumentException("Idempotency key is required (max 128 chars).", nameof(idempotencyKey));
        if (worldId is not null && worldId.Length > 96)
            throw new ArgumentException("WorldId is too long.", nameof(worldId));

        await _submitGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AssetRequest? existing = await _store.FindRequestByIdempotencyKeyAsync(requesterId, idempotencyKey, token)
                .ConfigureAwait(false);
            if (existing is not null) return existing;

            DateTime now = _clock.GetUtcNow().UtcDateTime;
            string requestId = RequestIdFor(requesterId, idempotencyKey);
            AssetRequest request = new AssetRequest(
                requestId,
                idempotencyKey,
                requesterId,
                requesterRole,
                worldId,
                requirement,
                Math.Clamp(priority, 0, 100),
                AssetRequestStatus.Pending,
                null,
                null,
                null,
                null,
                0,
                null,
                false,
                now,
                now,
                [new AssetRequestEvent(AssetRequestEventType.Created,
                    "Asset request queued by " + requesterRole + ".", now)]);
            // Another server may have already processed this request since the lookup.
            if (!await _store.TryCreateRequestAsync(request, token).ConfigureAwait(false))
            {
                return await _store.FindRequestByIdempotencyKeyAsync(requesterId, idempotencyKey, token)
                    .ConfigureAwait(false)
                    ?? throw new InvalidDataException("Conflicting asset request could not be verified.");
            }
            await AuditAsync("request.created", requesterId.ToString("D"), requirement.RequirementId, null, requestId,
                "Queued " + requirement.Category + "/" + requirement.Subcategory, token).ConfigureAwait(false);
            return request;
        }
        finally
        {
            _submitGate.Release();
        }
    }

    public async Task<AssetRequest?> GetRequestAsync(string requestId, CancellationToken token) =>
        await _store.GetRequestAsync(requestId, token).ConfigureAwait(false);

    public async Task<AssetRequest> ProcessRequestAsync(string requestId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(requestId)) throw new ArgumentException("Request id is required.", nameof(requestId));
        await _mutationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AssetRequest request = await _store.GetRequestAsync(requestId, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("Asset request not found: " + requestId);
            if (IsTerminal(request.Status)) return request;
            // Review is already queued; reprocessing requires an explicit regeneration request.
            if (request.Status == AssetRequestStatus.AwaitingReview) return request;
            if (request.Attempts >= MaxProcessingAttempts)
            {
                DateTime exhausted = _clock.GetUtcNow().UtcDateTime;
                AssetRequest failed = request with
                {
                    Status = AssetRequestStatus.Failed,
                    FailureReason = "Maximum processing attempts exceeded.",
                    UpdatedUtc = exhausted,
                    Events = AppendEvent(request.Events, AssetRequestEventType.Failed,
                        "Maximum processing attempts exceeded.", _options.MaxRequestEvents, exhausted)
                };
                await _store.SaveRequestAsync(failed, token).ConfigureAwait(false);
                return failed;
            }

            DateTime now = _clock.GetUtcNow().UtcDateTime;
            request = request with
            {
                Status = AssetRequestStatus.Resolving,
                Attempts = request.Attempts + 1,
                UpdatedUtc = now,
                Events = AppendEvent(request.Events, AssetRequestEventType.Resolving,
                    "Resolving request attempt " + (request.Attempts + 1) + ".", _options.MaxRequestEvents, now)
            };
            await _store.SaveRequestAsync(request, token).ConfigureAwait(false);

            AssetResolutionResult resolution;
            try
            {
                resolution = await _resolver.ResolveAsync(request.Requirement, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return await FailRequestAsync(request, ex.Message, token).ConfigureAwait(false);
            }

            request = request with
            {
                Strategy = resolution.Strategy,
                UpdatedUtc = _clock.GetUtcNow().UtcDateTime,
                Events = AppendEvent(request.Events, AssetRequestEventType.ResolutionSelected,
                    resolution.Strategy + ": " + resolution.Reason, _options.MaxRequestEvents, _clock.GetUtcNow().UtcDateTime)
            };

            switch (resolution.Strategy)
            {
                case AssetResolutionStrategy.CatalogExact:
                case AssetResolutionStrategy.CatalogAlternative:
                    if (resolution.Asset is null)
                        return await FailRequestAsync(request, "Resolver returned no asset.", token).ConfigureAwait(false);
                    return await CompleteApprovedAssetAsync(request, resolution.Asset, "Reused existing approved asset.", token)
                        .ConfigureAwait(false);

                case AssetResolutionStrategy.AdaptExisting:
                case AssetResolutionStrategy.CombineModular:
                case AssetResolutionStrategy.LicensedExternalSearch:
                    if (resolution.Asset is null)
                        return await FailRequestAsync(request, "Resolver returned no candidate asset.", token).ConfigureAwait(false);
                    return await ValidateAndQueueForReviewAsync(request, resolution.Asset, null, null, token)
                        .ConfigureAwait(false);

                case AssetResolutionStrategy.ProceduralGeneration:
                {
                    AssetGenerationPlan plan = resolution.GenerationPlan
                        ?? throw new InvalidOperationException("Procedural resolution missing plan.");
                    ProceduralAssetOutput output = _procedural.Generate(plan);
                    ProceduralGenerationOutcome outcome = WorldBuilderProceduralAssetProvider.BuildOutcome(output,
                        _clock.GetUtcNow().UtcDateTime);
                    request = AddEvent(request, AssetRequestEventType.Generated,
                        "Generated " + outcome.Output.AssetId + " (" + outcome.Output.TriangleCount + " tris).");
                    await _store.SaveRequestAsync(request, token).ConfigureAwait(false);
                    return await ValidateAndQueueForReviewAsync(request, outcome.Descriptor, output.Lods, output.Textures, token)
                        .ConfigureAwait(false);
                }

                case AssetResolutionStrategy.BlenderGeneration:
                {
                    AssetGenerationPlan plan = resolution.GenerationPlan
                        ?? throw new InvalidOperationException("Blender resolution missing plan.");
                    ExternalGenerationResult external = await _blender.GenerateAsync(plan, token).ConfigureAwait(false);
                    if (!external.Succeeded || external.Asset is null)
                        return await FailRequestAsync(request, external.Message, token).ConfigureAwait(false);
                    request = AddEvent(request, AssetRequestEventType.Generated,
                        "Blender provider: " + external.Message);
                    return await ValidateAndQueueForReviewAsync(request, external.Asset, external.Meshes, external.Textures, token)
                        .ConfigureAwait(false);
                }

                case AssetResolutionStrategy.ExternalProvider:
                {
                    AssetGenerationPlan plan = resolution.GenerationPlan
                        ?? throw new InvalidOperationException("External resolution missing plan.");
                    IExternalAssetProvider? provider = _externalProviders.FindAuthorized(
                        request.Requirement.Category, _options.AllowPaidExternalProviders);
                    if (provider is null)
                        return await FailRequestAsync(request, "No authorized external provider available.", token).ConfigureAwait(false);
                    ExternalGenerationResult external = await provider.GenerateAsync(plan, token).ConfigureAwait(false);
                    if (!external.Succeeded || external.Asset is null)
                        return await FailRequestAsync(request, external.Message, token).ConfigureAwait(false);
                    request = AddEvent(request, AssetRequestEventType.Generated,
                        "External provider " + provider.ProviderId + ": " + external.Message);
                    return await ValidateAndQueueForReviewAsync(request, external.Asset, external.Meshes, external.Textures, token)
                        .ConfigureAwait(false);
                }

                case AssetResolutionStrategy.PendingPlaceholder:
                default:
                {
                    DateTime nowPending = _clock.GetUtcNow().UtcDateTime;
                    AssetRequest pending = request with
                    {
                        Status = AssetRequestStatus.PlaceholderPending,
                        ResultAssetId = resolution.Asset?.AssetId,
                        ResultAssetVersion = resolution.Asset?.Version,
                        RequiresHumanApproval = true,
                        FailureReason = resolution.Asset is null ? resolution.Reason : null,
                        UpdatedUtc = nowPending,
                        Events = AppendEvent(request.Events, AssetRequestEventType.PlaceholderPending,
                            resolution.Reason, _options.MaxRequestEvents, nowPending)
                    };
                    await _store.SaveRequestAsync(pending, token).ConfigureAwait(false);
                    return pending;
                }
            }
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<AssetRequest?> ProcessNextPendingAsync(CancellationToken token)
    {
        IReadOnlyList<AssetRequest> pending = await _store.ListRequestsAsync(AssetRequestStatus.Pending, 20, token).ConfigureAwait(false);
        if (pending.Count == 0) return null;
        return await ProcessRequestAsync(pending[0].RequestId, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Explicit admin-triggered batch processing of queued requests. Each request
    /// still requires human approval and publication; processing only resolves,
    /// generates and validates assets within the bounded batch size.
    /// </summary>
    public async Task<IReadOnlyList<AssetRequest>> ProcessPendingRequestsAsync(int maxRequests, CancellationToken token)
    {
        if (maxRequests is < 1 or > MaxPendingBatchSize)
            throw new ArgumentOutOfRangeException(nameof(maxRequests),
                $"Pending batch size must be between 1 and {MaxPendingBatchSize}.");

        await _pendingBatchGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var processed = new List<AssetRequest>(maxRequests);
            for (int i = 0; i < maxRequests; i++)
            {
                token.ThrowIfCancellationRequested();
                AssetRequest? next = await ProcessNextPendingAsync(token).ConfigureAwait(false);
                if (next is null) break;
                processed.Add(next);
            }
            return processed;
        }
        finally
        {
            _pendingBatchGate.Release();
        }
    }

    public async Task<AssetGenerationResult> GenerateProceduralAssetAsync(
        ProceduralAssetKind kind,
        string biome,
        string race,
        string style,
        int seed,
        float width,
        float height,
        float depth,
        float complexity,
        int lodCount,
        int textureResolution,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AssetGenerationPlan plan = new(
            AssetResolutionStrategy.ProceduralGeneration,
            "ROH.WorldBuilder.Procedural." + ProceduralAssetFactory.KindToken(kind) + ".v1",
            kind,
            ProceduralAssetFactory.CategoryFor(kind),
            ProceduralAssetFactory.KindToken(kind),
            biome,
            race,
            style,
            seed,
            width,
            height,
            depth,
            complexity,
            lodCount,
            textureResolution);
        ProceduralAssetOutput output = _procedural.Generate(plan);
        ProceduralGenerationOutcome outcome = WorldBuilderProceduralAssetProvider.BuildOutcome(output, _clock.GetUtcNow().UtcDateTime);
        (AssetDescriptor descriptor, AssetValidationReport report) =
            await RegisterCandidateAsync(outcome.Descriptor, output.Lods, output.Textures, token).ConfigureAwait(false);
        return new AssetGenerationResult(descriptor, report, output.Lods, output.Textures);
    }

    public async Task<AssetValidationReport> ValidateAssetAsync(string assetId, string? version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AssetDescriptor asset = await RequireAssetAsync(assetId, version, token).ConfigureAwait(false);
        AssetValidationInput input = new(asset, KnownAssetIds: KnownIds());
        AssetValidationReport report = _validator.Validate(input);
        report = report with { ReportId = report.ReportId };
        await _store.SaveValidationReportAsync(report, token).ConfigureAwait(false);
        if (asset.PublicationStatus != AssetPublicationStatus.Approved && asset.PublicationStatus != AssetPublicationStatus.Published)
        {
            AssetDescriptor updated = asset with
            {
                ValidationStatus = report.Passed ? AssetValidationStatus.Passed : AssetValidationStatus.Failed,
                PublicationStatus = report.Passed ? AssetPublicationStatus.PendingReview : AssetPublicationStatus.Rejected,
                UpdatedUtc = _clock.GetUtcNow().UtcDateTime
            };
            await SaveAssetAsync(updated, token).ConfigureAwait(false);
            await AuditAsync("asset.validated", "system", asset.AssetId, asset.Version, null,
                report.Passed ? "Validation passed; awaiting human review." : "Validation failed: " + string.Join("; ", report.Issues.Select(i => i.Code)), token).ConfigureAwait(false);
        }
        return report;
    }

    public async Task<(IReadOnlyList<WorldBuilderAssetAvailability> Assets, IReadOnlyList<PrefabDefinition> Prefabs)> GetWorldBuilderAvailabilityAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IReadOnlyList<AssetDescriptor> approved = _catalog.ApprovedAssets
            .Where(a => a.Category is "architecture" or "rock" or "vegetation" or "infrastructure" or "terrain_feature" or "lava" or "material")
            .OrderBy(a => a.AssetId, StringComparer.Ordinal)
            .ToArray();
        var availability = approved.Select(a => new WorldBuilderAssetAvailability(
            a.AssetId, a.Version, a.Category, a.Subcategory, a.AddressableAddress,
            a.Dimensions, a.HasColliders, a.SemanticTags, a.SourceKind)).ToArray();
        var prefabs = approved.Where(a => IsPrefabIdCompatible(a.AssetId)).Select(a =>
            new PrefabDefinition(a.AssetId, a.Dimensions.Width, a.Dimensions.Height, a.Dimensions.Depth)).ToArray();
        return (availability, prefabs);
    }

    public IReadOnlyList<AssetSearchHit> SearchAssets(AssetSearchQuery query) => _catalog.Search(query);

    public async Task<AssetDescriptor?> InspectAssetAsync(string assetId, string? version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(version))
            return await _store.GetAssetAsync(assetId, version, token).ConfigureAwait(false) ??
                   (_catalog.TryGet(assetId, out AssetDescriptor existing) && existing.Version == version ? existing : null);
        if (_catalog.TryGet(assetId, out AssetDescriptor latest)) return latest;
        return await _store.GetAssetAsync(assetId, null, token).ConfigureAwait(false);
    }

    public async Task<AssetValidationReport?> GetValidationReportAsync(string? reportId, string? assetId, string? version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(reportId))
            return await _store.GetValidationReportAsync(reportId, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(assetId)) return null;
        AssetDescriptor? asset = await InspectAssetAsync(assetId, version, token).ConfigureAwait(false);
        if (asset is null) return null;
        // Report ids are deterministic for the policy version.
        string expectedBase = "val-" + AssetSemanticNormalizer.Token(asset.AssetId, "asset") + "-" +
                              AssetSemanticNormalizer.Token(asset.Version, "0") + "-";
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_validator.Policy.Version)))
            .ToLowerInvariant().Substring(0, 8);
        return await _store.GetValidationReportAsync(expectedBase + fingerprint, token).ConfigureAwait(false);
    }

    public async Task<AssetResolutionResult> ResolveAsync(AssetRequirement requirement, CancellationToken token) =>
        await _resolver.ResolveAsync(requirement, token).ConfigureAwait(false);

    public AssetGenerationPlan BuildProceduralPlan(AssetRequirement requirement) => _resolver.BuildProceduralPlan(requirement);

    // ------------------------- Supervised admin operations -------------------------

    public async Task<AssetRequest> ApproveRequestAsync(string requestId, Guid reviewerId, string notes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (reviewerId == Guid.Empty) throw new ArgumentException("Reviewer identity is required.", nameof(reviewerId));
        await _mutationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AssetRequest request = await _store.GetRequestAsync(requestId, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("Asset request not found: " + requestId);
            if (request.Status is AssetRequestStatus.Approved or AssetRequestStatus.Published) return request;
            if (request.Status != AssetRequestStatus.AwaitingReview)
                throw new InvalidOperationException("Only requests awaiting review can be approved.");
            if (string.IsNullOrWhiteSpace(request.ResultAssetId) || string.IsNullOrWhiteSpace(request.ResultAssetVersion))
                throw new InvalidOperationException("Approval requires a specific asset and version.");
            AssetDescriptor asset = await RequireAssetAsync(request.ResultAssetId, request.ResultAssetVersion, token).ConfigureAwait(false);
            if (asset.PublicationStatus is not (AssetPublicationStatus.PendingReview or AssetPublicationStatus.Approved))
                throw new InvalidOperationException("This asset version is no longer available for approval.");
            AssetValidationReport? report = await GetValidationReportAsync(request.ValidationReportId, asset.AssetId,
                asset.Version, token).ConfigureAwait(false);
            if (asset.ValidationStatus != AssetValidationStatus.Passed || report is null || !report.Passed ||
                report.AssetId != asset.AssetId || report.AssetVersion != asset.Version)
                throw new InvalidOperationException("Approval requires a passing report for this exact asset version.");
            AssetDescriptor approved = asset with
            {
                PublicationStatus = AssetPublicationStatus.Approved,
                UpdatedUtc = _clock.GetUtcNow().UtcDateTime
            };
            await SaveAssetAsync(approved, token).ConfigureAwait(false);
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            AssetRequest updated = request with
            {
                Status = AssetRequestStatus.Approved,
                RequiresHumanApproval = false,
                UpdatedUtc = now,
                Events = AppendEvent(request.Events, AssetRequestEventType.Approved,
                    "Approved by " + reviewerId + ": " + Truncate(notes, 200), _options.MaxRequestEvents, now)
            };
            await _store.SaveRequestAsync(updated, token).ConfigureAwait(false);
            await AuditAsync("asset.approved", reviewerId.ToString("D"), approved.AssetId, approved.Version, requestId,
                Truncate(notes, 240), token).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<AssetRequest> RejectRequestAsync(string requestId, Guid reviewerId, string reason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (reviewerId == Guid.Empty) throw new ArgumentException("Reviewer identity is required.", nameof(reviewerId));
        await _mutationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AssetRequest request = await _store.GetRequestAsync(requestId, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("Asset request not found: " + requestId);
            if (request.Status == AssetRequestStatus.Rejected) return request;
            if (request.Status == AssetRequestStatus.Published)
                throw new InvalidOperationException("Published requests cannot be rejected without an explicit unpublish workflow.");
            if (!string.IsNullOrWhiteSpace(request.ResultAssetId))
            {
                if (string.IsNullOrWhiteSpace(request.ResultAssetVersion))
                    throw new InvalidOperationException("Rejection requires a specific asset version.");
                AssetDescriptor? asset = await InspectAssetAsync(request.ResultAssetId, request.ResultAssetVersion, token).ConfigureAwait(false);
                if (asset is not null)
                {
                    if (asset.PublicationStatus == AssetPublicationStatus.Published)
                        throw new InvalidOperationException("Published assets cannot be rejected without an explicit unpublish workflow.");
                    AssetDescriptor rejected = asset with
                    {
                        PublicationStatus = AssetPublicationStatus.Rejected,
                        UpdatedUtc = _clock.GetUtcNow().UtcDateTime
                    };
                    await SaveAssetAsync(rejected, token).ConfigureAwait(false);
                }
            }
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            AssetRequest updated = request with
            {
                Status = AssetRequestStatus.Rejected,
                FailureReason = Truncate(reason, 240),
                UpdatedUtc = now,
                Events = AppendEvent(request.Events, AssetRequestEventType.Rejected,
                    "Rejected by " + reviewerId + ": " + Truncate(reason, 200), _options.MaxRequestEvents, now)
            };
            await _store.SaveRequestAsync(updated, token).ConfigureAwait(false);
            await AuditAsync("asset.rejected", reviewerId.ToString("D"), request.ResultAssetId ?? request.Requirement.RequirementId,
                request.ResultAssetVersion, requestId, Truncate(reason, 240), token).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<AssetRequest> RequestRegenerationAsync(string requestId, Guid reviewerId, string reason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (reviewerId == Guid.Empty) throw new ArgumentException("Reviewer identity is required.", nameof(reviewerId));
        await _mutationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AssetRequest old = await _store.GetRequestAsync(requestId, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("Asset request not found: " + requestId);
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            string suffix = ShortHash(old.RequestId + "|" + now.Ticks + "|" + reason);
            AssetRequirement regeneratedRequirement = old.Requirement with
            {
                RequirementId = Truncate(old.Requirement.RequirementId + "-regen-" + suffix, 96)
            };
            string idempotencyKey = "regen-" + suffix;
            AssetRequest regenerated = await SubmitRequestAsync(old.RequesterId, old.RequesterRole, old.WorldId,
                regeneratedRequirement, idempotencyKey, old.Priority, token).ConfigureAwait(false);
            AssetRequest markedOld = old with
            {
                UpdatedUtc = now,
                Events = AppendEvent(old.Events, AssetRequestEventType.RegenerationRequested,
                    "Regeneration requested by " + reviewerId + ": " + Truncate(reason, 200), _options.MaxRequestEvents, now)
            };
            await _store.SaveRequestAsync(markedOld, token).ConfigureAwait(false);
            await AuditAsync("asset.regeneration_requested", reviewerId.ToString("D"), old.ResultAssetId ?? old.Requirement.RequirementId,
                old.ResultAssetVersion, regenerated.RequestId, Truncate(reason, 240), token).ConfigureAwait(false);
            return regenerated;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<AssetDescriptor> AuthorizePublicationAsync(string assetId, string version, Guid reviewerId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (reviewerId == Guid.Empty) throw new ArgumentException("Reviewer identity is required.", nameof(reviewerId));
        await _mutationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AssetDescriptor asset = await RequireAssetAsync(assetId, version, token).ConfigureAwait(false);
            if (asset.ValidationStatus != AssetValidationStatus.Passed ||
                asset.PublicationStatus is not (AssetPublicationStatus.Approved or AssetPublicationStatus.Published))
                throw new InvalidOperationException("Only approved, validation-passed assets may be authorized for publication.");
            if (!asset.License.RedistributionAllowed)
                throw new InvalidOperationException("Asset license does not allow redistribution.");
            if (string.IsNullOrWhiteSpace(asset.AddressableAddress) ||
                !asset.AddressableAddress.StartsWith("assets/", StringComparison.Ordinal) ||
                asset.AddressableAddress.Contains("..", StringComparison.Ordinal))
                throw new InvalidOperationException("Asset needs a safe addressable address under 'assets/' before publication.");
            bool newlyPublished = asset.PublicationStatus != AssetPublicationStatus.Published;
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            AssetDescriptor published = newlyPublished
                ? asset with { PublicationStatus = AssetPublicationStatus.Published, UpdatedUtc = now }
                : asset;
            if (newlyPublished)
                await SaveAssetAsync(published, token).ConfigureAwait(false);
            await foreach (var request in EnumerateRequestsAsync(AssetRequestStatus.Approved, token).ConfigureAwait(false))
            {
                if (request.ResultAssetId != assetId || request.ResultAssetVersion != version) continue;
                await _store.TryTransitionRequestAsync(request with
                {
                    Status = AssetRequestStatus.Published,
                    UpdatedUtc = now,
                    Events = AppendEvent(request.Events, AssetRequestEventType.Published,
                        "Publication authorized by " + reviewerId + ".", _options.MaxRequestEvents, now)
                }, AssetRequestStatus.Approved, token).ConfigureAwait(false);
            }
            if (newlyPublished)
                await AuditAsync("asset.published", reviewerId.ToString("D"), assetId, version, null,
                    "Explicit publication authorization granted.", token).ConfigureAwait(false);
            return published;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<IReadOnlyList<AssetDescriptor>> ListAssetVersionsAsync(string assetId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IReadOnlyList<AssetDescriptor> persisted = await _store.ListAssetVersionsAsync(assetId, token).ConfigureAwait(false);
        if (persisted.Count > 0) return persisted;
        return _catalog.TryGet(assetId, out AssetDescriptor current) ? [current] : Array.Empty<AssetDescriptor>();
    }

    public Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(AssetRequestStatus? status, int limit, CancellationToken token) =>
        _store.ListRequestsAsync(status, limit, token);

    public Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token) =>
        _store.ListAuditAsync(assetId, limit, token);

    // ------------------------- Internal helpers -------------------------

    private async Task<AssetRequest> ValidateAndQueueForReviewAsync(
        AssetRequest request,
        AssetDescriptor candidate,
        IReadOnlyList<ProceduralMeshData>? meshes,
        IReadOnlyList<ProceduralTextureData>? textures,
        CancellationToken token)
    {
        (AssetDescriptor validated, AssetValidationReport report) =
            await RegisterCandidateAsync(candidate, meshes, textures, token).ConfigureAwait(false);
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        AssetRequest updated = request with
        {
            ResultAssetId = validated.AssetId,
            ResultAssetVersion = validated.Version,
            ValidationReportId = report.ReportId,
            Status = report.Passed ? AssetRequestStatus.AwaitingReview : AssetRequestStatus.Rejected,
            FailureReason = report.Passed ? null : string.Join("; ", report.Issues.Where(i => i.Severity == "Error").Select(i => i.Code + ": " + i.Message)),
            RequiresHumanApproval = report.Passed,
            UpdatedUtc = now,
            Events = AppendEvent(AppendEvent(request.Events,
                    report.Passed ? AssetRequestEventType.Validated : AssetRequestEventType.ValidationFailed,
                    report.Passed
                        ? "Validation passed (VRAM ~" + report.EstimatedVramMb.ToString("0.00") + " MB); awaiting human review."
                        : "Validation failed: " + string.Join(", ", report.Issues.Where(i => i.Severity == "Error").Select(i => i.Code)),
                    _options.MaxRequestEvents, now),
                report.Passed ? AssetRequestEventType.ApprovalRequested : AssetRequestEventType.Failed,
                report.Passed ? "Human approval required before game/worldbuilder use." : "Request rejected by validation.",
                _options.MaxRequestEvents, now)
        };
        await _store.SaveRequestAsync(updated, token).ConfigureAwait(false);
        return updated;
    }

    private async Task<AssetRequest> CompleteApprovedAssetAsync(AssetRequest request, AssetDescriptor asset, string message, CancellationToken token)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        AssetRequest updated = request with
        {
            Status = AssetRequestStatus.Approved,
            ResultAssetId = asset.AssetId,
            ResultAssetVersion = asset.Version,
            RequiresHumanApproval = false,
            UpdatedUtc = now,
            Events = AppendEvent(request.Events, AssetRequestEventType.Approved, message, _options.MaxRequestEvents, now)
        };
        await _store.SaveRequestAsync(updated, token).ConfigureAwait(false);
        return updated;
    }

    private async Task<AssetRequest> FailRequestAsync(AssetRequest request, string reason, CancellationToken token)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        AssetRequest failed = request with
        {
            Status = AssetRequestStatus.Failed,
            FailureReason = Truncate(reason, 400),
            UpdatedUtc = now,
            Events = AppendEvent(request.Events, AssetRequestEventType.Failed,
                Truncate(reason, 300), _options.MaxRequestEvents, now)
        };
        await _store.SaveRequestAsync(failed, token).ConfigureAwait(false);
        await AuditAsync("request.failed", "system", request.ResultAssetId ?? request.Requirement.RequirementId,
            request.ResultAssetVersion, request.RequestId, Truncate(reason, 240), token).ConfigureAwait(false);
        return failed;
    }

    private async Task<(AssetDescriptor Descriptor, AssetValidationReport Report)> RegisterCandidateAsync(
        AssetDescriptor candidate,
        IReadOnlyList<ProceduralMeshData>? meshes,
        IReadOnlyList<ProceduralTextureData>? textures,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AssetValidationInput input = new(candidate, meshes, textures, KnownAssetIds: KnownIds(candidate));
        AssetValidationReport report = _validator.Validate(input);
        await _store.SaveValidationReportAsync(report, token).ConfigureAwait(false);
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        AssetDescriptor stored = candidate with
        {
            ValidationStatus = report.Passed ? AssetValidationStatus.Passed : AssetValidationStatus.Failed,
            PublicationStatus = report.Passed ? AssetPublicationStatus.PendingReview : AssetPublicationStatus.Rejected,
            UpdatedUtc = now,
            CreatedUtc = candidate.CreatedUtc ?? now
        };
        await SaveAssetAsync(stored, token).ConfigureAwait(false);
        await AuditAsync("asset.registered", "system", stored.AssetId, stored.Version, null,
            "Source=" + stored.SourceKind + "; validation=" + (report.Passed ? "passed" : "failed") + "; status=" + stored.PublicationStatus, token).ConfigureAwait(false);
        return (stored, report);
    }

    private async Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token)
    {
        await _store.SaveAssetAsync(asset, token).ConfigureAwait(false);
        _catalog.AddOrReplace(asset);
    }

    private async Task<AssetDescriptor> RequireAssetAsync(string assetId, string? version, CancellationToken token)
    {
        AssetDescriptor? asset = await InspectAssetAsync(assetId, version, token).ConfigureAwait(false);
        return asset ?? throw new KeyNotFoundException("Asset not found: " + assetId + (version is null ? string.Empty : "@" + version));
    }

    private HashSet<string> KnownIds(AssetDescriptor? candidate = null)
    {
        var ids = new HashSet<string>(_catalog.All.Select(a => a.AssetId), StringComparer.Ordinal);
        if (candidate is not null) ids.Add(candidate.AssetId);
        if (candidate?.SourceAssetId is not null) ids.Add(candidate.SourceAssetId);
        if (candidate?.Dependencies is not null)
            foreach (string dep in candidate.Dependencies) ids.Add(dep);
        return ids;
    }

    private async Task AuditAsync(string action, string actorId, string assetId, string? version, string? requestId,
        string message, CancellationToken token)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        await _store.SaveAuditAsync(new AssetAuditRecord(
            "audit-" + Guid.NewGuid().ToString("N"), action, actorId, assetId, version, requestId, message, now), token)
            .ConfigureAwait(false);
    }

    private AssetRequest AddEvent(AssetRequest request, AssetRequestEventType type, string message)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        return request with
        {
            UpdatedUtc = now,
            Events = AppendEvent(request.Events, type, message, _options.MaxRequestEvents, now)
        };
    }

    private static IReadOnlyList<AssetRequestEvent> AppendEvent(
        IReadOnlyList<AssetRequestEvent>? events,
        AssetRequestEventType type,
        string message,
        int maxEvents,
        DateTime now)
    {
        var list = events is null ? new List<AssetRequestEvent>() : new List<AssetRequestEvent>(events);
        list.Add(new AssetRequestEvent(type, Truncate(message, 400), now));
        if (list.Count > Math.Max(4, maxEvents))
            list = list.Skip(list.Count - Math.Max(4, maxEvents)).ToList();
        return list;
    }

    private static bool IsTerminal(AssetRequestStatus status) =>
        status is AssetRequestStatus.Approved or AssetRequestStatus.Rejected or
            AssetRequestStatus.Published or AssetRequestStatus.Failed or AssetRequestStatus.PlaceholderPending;

    private static bool IsPrefabIdCompatible(string assetId)
    {
        if (string.IsNullOrEmpty(assetId) || assetId.Length > 64) return false;
        foreach (char c in assetId)
            if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-' || c == '_'))
                return false;
        return true;
    }

    // Keep the original request ID format so existing documents can be read by primary key.
    internal static string RequestIdFor(Guid requesterId, string key) =>
        "areq-" + ShortHash(requesterId.ToString("D") + "|" + key);

    private static string ShortHash(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant().Substring(0, 20);
    }

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= max ? value : value.Substring(0, max);
    }
}
