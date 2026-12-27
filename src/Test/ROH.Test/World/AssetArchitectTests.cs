using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using ROH.Service.World.AssetArchitect;
using ROH.Service.World.Bridge;
using ROH.StandardModels.World;
using ROH.WorldBuilder.Core;
using Xunit;

namespace ROH.Test.World;

public sealed class AssetArchitectTests
{
    private static readonly CancellationToken Token = CancellationToken.None;

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 3, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private static Dictionary<string, JsonElement> Args(object payload)
    {
        string json = JsonSerializer.Serialize(payload);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    private static AssetRequirement Requirement(
        string id,
        string category,
        string subcategory,
        string biome = "volcanic",
        string race = "demon",
        string style = "obsidian-fortress",
        string[]? tags = null,
        bool allowProcedural = true) => new(
        id,
        category,
        subcategory,
        tags ?? Array.Empty<string>(),
        biome,
        race,
        style,
        AllowProceduralGeneration: allowProcedural);

    private static async Task<(AssetArchitectSystem System, AssetDescriptor Asset, AssetValidationReport Report)>
        GeneratedApprovedAsync(
            ProceduralAssetKind kind,
            IAssetArchitectStore? store = null,
            string biome = "volcanic",
            string race = "demon",
            string style = "obsidian-fortress",
            Guid? approver = null,
            bool publish = false)
    {
        var system = new AssetArchitectSystem(store ?? new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        Guid demonId = Guid.NewGuid();
        AssetRequirement req = Requirement("req-" + kind + "-" + Guid.NewGuid().ToString("N")[..6],
            ProceduralAssetFactory.CategoryFor(kind), ProceduralAssetFactory.KindToken(kind),
            biome: biome, race: race, style: style);
        AssetRequest created = await system.SubmitRequestAsync(
            demonId, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region", req,
            "key-" + Guid.NewGuid().ToString("N"), 10, Token);
        AssetRequest processed = await system.ProcessRequestAsync(created.RequestId, Token);
        Assert.Equal(AssetRequestStatus.AwaitingReview, processed.Status);
        Assert.NotNull(processed.ResultAssetId);
        string assetId = processed.ResultAssetId!;
        AssetRequest approved = await system.ApproveRequestAsync(processed.RequestId, approver ?? Guid.NewGuid(), "ok", Token);
        Assert.Equal(AssetRequestStatus.Approved, approved.Status);
        if (publish)
        {
            await system.AuthorizePublicationAsync(assetId, processed.ResultAssetVersion!, approver ?? Guid.NewGuid(), Token);
        }
        AssetDescriptor asset = (await system.InspectAssetAsync(assetId, processed.ResultAssetVersion, Token))!;
        AssetValidationReport report = (await system.GetValidationReportAsync(
            processed.ValidationReportId, assetId, processed.ResultAssetVersion, Token))!;
        return (system, asset, report);
    }

    private static AssetDescriptor SampleAsset(
        string id = "existing-rock",
        string category = "rock",
        string subcategory = "rock",
        AssetPublicationStatus publication = AssetPublicationStatus.Published,
        bool redistribution = true,
        AssetDimension? dimensions = null,
        int triangles = 500,
        int lods = 2,
        bool colliders = true,
        string[]? biomes = null,
        string[]? races = null,
        string[]? styles = null,
        string[]? tags = null,
        IReadOnlyList<string>? dependencies = null) => new(
        id,
        "Basalt rock",
        "Volcanic rock",
        category,
        subcategory,
        tags ?? ["volcanic", "rock", "basalt"],
        biomes ?? ["volcanic"],
        races ?? ["demon"],
        styles ?? ["obsidian-fortress"],
        dimensions ?? new AssetDimension(2f, 2f, 2f),
        triangles,
        [new AssetMaterialRef("basalt", "HDRP/Lit", "#2A211E", 0.05f, 0.25f)],
        [new AssetTextureRef("basalt_albedo", 512, 512, "RGBA32", "BC7", new string('a', 64))],
        Enumerable.Range(0, lods).Select(i => new AssetLodRef(i, $"mesh://{id}/lod{i}", triangles - i * 100, i == 0 && colliders ? "Convex" : "")).ToArray(),
        colliders,
        dependencies ?? Array.Empty<string>(),
        new AssetLicense("ROH", "ROH-Original", "ROH", redistribution),
        "1.0.0",
        new AssetIntegrity("SHA-256", new string('b', 64), 1024),
        AssetValidationStatus.Passed,
        publication,
        $"assets/{category}/{id}",
        $"Assets/ROH/{id}.prefab",
        AssetSourceKind.ExistingUnityAsset);

    [Fact]
    public void ProceduralGenerators_AreDeterministicAndCoverEveryKind()
    {
        foreach (ProceduralAssetKind kind in Enum.GetValues<ProceduralAssetKind>())
        {
            (float w, float h, float d) = AssetResolver.DefaultDimensions(kind);
            ProceduralAssetOutput first = ProceduralAssetFactory.Generate(new ProceduralAssetSpec
            {
                Kind = kind, Biome = "volcanic", Race = "demon", Style = "obsidian",
                Seed = 77, Width = w, Height = h, Depth = d, Complexity = 0.5f,
                LodCount = 2, TextureResolution = 32
            });
            ProceduralAssetOutput second = ProceduralAssetFactory.Generate(new ProceduralAssetSpec
            {
                Kind = kind, Biome = "volcanic", Race = "demon", Style = "obsidian",
                Seed = 77, Width = w, Height = h, Depth = d, Complexity = 0.5f,
                LodCount = 2, TextureResolution = 32
            });

            Assert.Equal(first.AssetId, second.AssetId);
            Assert.Equal(2, first.Lods.Count);
            Assert.Single(first.Materials);
            Assert.Equal("ROH-Original", first.LicenseId);
            Assert.NotEmpty(first.SemanticTags);
            Assert.NotNull(first.Collider);
            foreach (ProceduralMeshData mesh in first.Lods)
            {
                Assert.True(mesh.Vertices.Count > 0, kind + " has vertices");
                Assert.True(mesh.TriangleCount > 0, kind + " has triangles");
                Assert.True(mesh.HasOnlyFiniteData(), kind + " finite");
                Assert.True(mesh.HasValidNormals(), kind + " normals");
                Assert.True(mesh.HasValidUvs(), kind + " uvs");
                Assert.True(mesh.HasValidIndices(), kind + " indices");
            }
            Assert.Equal(first.TriangleCount, second.TriangleCount);
            Assert.Equal(first.Lods[0].Vertices.Count, second.Lods[0].Vertices.Count);
            Assert.Equal(first.Lods[0].Vertices[0].X, second.Lods[0].Vertices[0].X, 5);
            Assert.Equal(first.Lods[0].Vertices[0].Y, second.Lods[0].Vertices[0].Y, 5);
        }
    }

    [Fact]
    public async Task ProceduralGeneration_ValidatesAllKinds_ButNeverAutoPublishes()
    {
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        foreach (ProceduralAssetKind kind in Enum.GetValues<ProceduralAssetKind>())
        {
            (float w, float h, float d) = AssetResolver.DefaultDimensions(kind);
            AssetGenerationResult result = await system.GenerateProceduralAssetAsync(
                kind, "volcanic", "demon", "obsidian", 7, w, h, d, 0.4f, 2, 32, Token);
            Assert.True(result.Validation.Passed,
                kind + ": " + string.Join(", ", result.Validation.Issues.Select(i => i.Code + ":" + i.Message)));
            Assert.Equal(AssetPublicationStatus.PendingReview, result.Descriptor.PublicationStatus);
            Assert.Equal(AssetValidationStatus.Passed, result.Descriptor.ValidationStatus);
            Assert.StartsWith("assets/procedural/", result.Descriptor.AddressableAddress);
            Assert.False(string.IsNullOrWhiteSpace(result.Descriptor.PreviewSvg));
            Assert.True(result.Descriptor.Integrity.IsValidShape);
        }
    }

    [Fact]
    public async Task Validator_RejectsUnsafeInvalidAndOverBudgetAssets()
    {
        var (system, valid, report) = await GeneratedApprovedAsync(ProceduralAssetKind.Rock);
        Assert.True(report.Passed);
        AssertRejected("COLLIDER_MISSING", valid with { HasColliders = false });
        AssertRejected("TRIANGLE_BUDGET", valid with
        {
            TriangleCount = 999_999,
            Lods = [new AssetLodRef(0, "m", 999_999, "Convex")]
        });
        AssertRejected("MATERIAL_SHADER_NOT_HDRP", valid with
        {
            Materials = [new AssetMaterialRef("m", "Standard", "#FFFFFF", 0, 0.5f)]
        });
        AssertRejected("REDISTRIBUTION_NOT_ALLOWED", valid with
        {
            License = new AssetLicense("ThirdParty", "Unknown-Restricted", "?", false)
        });
        AssertRejected("LICENSE_NOT_ALLOWED", valid with
        {
            License = new AssetLicense("ThirdParty", "GPL-3.0", "?", true)
        });
        AssertRejected("EMBEDDED_SCRIPTS", valid with { HasEmbeddedScripts = true });
        AssertRejected("SCRIPT_OR_EXECUTABLE", valid with { ContentFiles = ["payload.exe"] });
        AssertRejected("GEOMETRY_NORMALS_MISSING", valid with { HasValidNormals = false });
        AssertRejected("GEOMETRY_UVS_MISSING", valid with { HasValidUvs = false });
        AssertRejected("PATH_UNSAFE", valid with { AddressableAddress = "assets/../secret" });
        AssertRejected("DEPENDENCY_MISSING", valid with { Dependencies = ["missing-dep"] });

        static void AssertRejected(string code, AssetDescriptor descriptor)
        {
            AssetValidationPolicy policy = AssetValidationPolicy.Default();
            var validator = new AssetValidator(policy, new ManualClock());
            var known = new HashSet<string>(StringComparer.Ordinal) { descriptor.AssetId };
            AssetValidationReport failed = validator.Validate(new AssetValidationInput(descriptor, KnownAssetIds: known));
            Assert.False(failed.Passed, code + " should fail validation");
            Assert.Contains(failed.Issues, i => i.Code == code);
        }
    }

    [Fact]
    public async Task Validator_RespectsConfigurableCategoryLimitsAndVramBudget()
    {
        var (_, valid, _) = await GeneratedApprovedAsync(ProceduralAssetKind.Rock);
        AssetValidationPolicy strict = new()
        {
            CategoryLimits = new Dictionary<string, AssetCategoryLimit>(AssetValidationPolicy.Default().CategoryLimits)
            {
                ["rock"] = new(100, 1f, 1, 16, 0.001, MinLods: 2, RequireColliders: true)
            }
        };
        var validator = new AssetValidator(strict, new ManualClock());
        AssetDescriptor withLargeTexture = valid with
        {
            Materials = [valid.Materials[0] with { TextureResolution = 32 }]
        };
        AssetValidationReport failed = validator.Validate(new AssetValidationInput(
            withLargeTexture, KnownAssetIds: new HashSet<string>(StringComparer.Ordinal) { valid.AssetId }));
        Assert.False(failed.Passed);
        Assert.Contains(failed.Issues, i => i.Code == "TRIANGLE_BUDGET");
        Assert.Contains(failed.Issues, i => i.Code == "VRAM_BUDGET");
        Assert.Contains(failed.Issues, i => i.Code == "TEXTURE_RESOLUTION");

        AssetValidationPolicy badBudget = new() { DeviceVramBudgetMb = 1024, MaxAssetVramBudgetMb = 2048 };
        AssetValidationReport bad = new AssetValidator(badBudget).Validate(new AssetValidationInput(valid));
        Assert.False(bad.Passed);
        Assert.Contains(bad.Issues, i => i.Code == "DEVICE_BUDGET_CONFIG");
    }

    [Fact]
    public void Catalog_FiltersBySemanticsCompatibilityAndPublicationStatus()
    {
        var catalog = new AssetCatalog();
        AssetDescriptor approved = SampleAsset();
        AssetDescriptor draft = SampleAsset("draft-rock") with { PublicationStatus = AssetPublicationStatus.Draft };
        AssetDescriptor otherBiome = SampleAsset("forest-rock", biomes: ["forest"], races: ["elven"], styles: ["elven-organic"]);
        catalog.AddOrReplace(approved);
        catalog.AddOrReplace(draft);
        catalog.AddOrReplace(otherBiome);

        Assert.Equal(3, catalog.Search(new AssetSearchQuery(
            AllowedPublication: Enum.GetValues<AssetPublicationStatus>())).Count);
        Assert.Equal(2, catalog.Search(new AssetSearchQuery()).Count);
        IReadOnlyList<AssetSearchHit> runtime = catalog.Search(new AssetSearchQuery(
            Category: "rock", Biome: "volcanic", Race: "demon", Style: "obsidian-fortress",
            RequiredTags: ["basalt"], MinLods: 2, RequireColliders: true, MaxTriangles: 1000));
        Assert.Single(runtime);
        Assert.Equal("existing-rock", runtime[0].Asset.AssetId);

        Assert.Empty(catalog.Search(new AssetSearchQuery(Biome: "volcanic", Race: "elven")));
        Assert.Empty(catalog.Search(new AssetSearchQuery(Category: "rock", MaxTriangles: 100)));
        Assert.Empty(catalog.Search(new AssetSearchQuery(Text: "castle dragon")));

        IReadOnlyList<AssetSearchHit> text = catalog.Search(new AssetSearchQuery(Text: "volcanic obsidian"));
        Assert.Contains(text, h => h.Asset.AssetId == "existing-rock");
        Assert.Contains(text, h => h.Asset.AssetId == "forest-rock");
    }

    [Fact]
    public void Catalog_UnityManifestImporterKeepsThirdPartyAssetsUnpublishedAndNonRedistributable()
    {
        string root = Path.Combine(Path.GetTempPath(), "roh-asset-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string assetsRoot = Path.Combine(root, "Assets");
            Directory.CreateDirectory(assetsRoot);
            string file = Path.Combine(assetsRoot, "rock.fbx");
            File.WriteAllText(file, "not-a-real-fbx");
            var manifest = new UnityAssetManifest(1, "6000.6.7f1", DateTime.UtcNow,
            [
                new UnityAssetManifestEntry(
                    "purchased-rock", "Purchased Rock", "rock", "Assets/rock.fbx", "rock", "rock",
                    Tags: ["Volcanic", "Rock"], Biomes: ["Volcanic"], Races: ["Demon"], Styles: ["Obsidian"],
                    Width: 2, Height: 2, Depth: 2, Triangles: 1200,
                    Materials: [new UnityAssetManifestMaterial("m", "HDRP/Lit", "#222222", 0, 0.3f)],
                    Textures: Array.Empty<UnityAssetManifestTexture>(),
                    LodTriangles: [1200, 400], HasColliders: true,
                    Dependencies: Array.Empty<string>(),
                    Origin: "AssetStorePack", LicenseId: "ThirdParty-EULA", Attribution: "Pack Author",
                    RedistributionAllowed: false, Version: "1.0.0", AddressableAddress: null)
            ]);
            IReadOnlyList<AssetDescriptor> imported = UnityAssetManifestImporter.Import(manifest, root, DateTime.UtcNow);
            Assert.Single(imported);
            AssetDescriptor asset = imported[0];
            Assert.Equal(AssetPublicationStatus.Draft, asset.PublicationStatus);
            Assert.Equal(AssetValidationStatus.Unvalidated, asset.ValidationStatus);
            Assert.False(asset.License.RedistributionAllowed);
            Assert.Equal("ThirdParty-EULA", asset.License.LicenseId);
            Assert.Equal("AssetStorePack", asset.License.Origin);
            Assert.Equal(64, asset.Integrity.Hash.Length);
            Assert.Empty(asset.Textures);
            Assert.Null(asset.AddressableAddress);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Resolver_FollowsFullDeterministicFallbackChain()
    {
        var clock = new ManualClock();
        var catalog = new AssetCatalog();
        var resolver = new AssetResolver(catalog, clock: clock);
        AssetRequirement baseReq = Requirement("req-resolve", "rock", "rock", tags: ["volcanic"]);

        AssetResolutionResult none = await resolver.ResolveAsync(baseReq, Token);
        Assert.Equal(AssetResolutionStrategy.ProceduralGeneration, none.Strategy);
        Assert.NotNull(none.GenerationPlan);
        Assert.Equal(ProceduralAssetKind.Rock, none.GenerationPlan!.ProceduralKind);

        AssetRequirement noProcedural = baseReq with { AllowProceduralGeneration = false };
        AssetResolutionResult pending = await resolver.ResolveAsync(noProcedural, Token);
        Assert.Equal(AssetResolutionStrategy.PendingPlaceholder, pending.Strategy);
        Assert.True(pending.PendingPlaceholder);
        Assert.Null(pending.Asset);
        Assert.Contains(pending.Attempts, a => a.Strategy == AssetResolutionStrategy.BlenderGeneration);

        catalog.AddOrReplace(SampleAsset("alt-rock") with
        {
            CompatibleBiomes = ["forest"], CompatibleRaces = ["elven"], CompatibleStyles = ["elven"],
            SemanticTags = ["rock", "stone"]
        });
        AssetResolutionResult alternative = await resolver.ResolveAsync(baseReq with
        {
            AllowAdaptation = false, AllowModularComposition = false, AllowProceduralGeneration = false
        }, Token);
        Assert.Equal(AssetResolutionStrategy.CatalogAlternative, alternative.Strategy);
        Assert.Equal("alt-rock", alternative.Asset!.AssetId);

        catalog.AddOrReplace(SampleAsset("exact-rock"));
        AssetResolutionResult exact = await resolver.ResolveAsync(baseReq, Token);
        Assert.Equal(AssetResolutionStrategy.CatalogExact, exact.Strategy);
        Assert.Equal("exact-rock", exact.Asset!.AssetId);

        var adaptCatalog = new AssetCatalog();
        adaptCatalog.AddOrReplace(SampleAsset("source-rock") with
        {
            CompatibleBiomes = ["temperate"], CompatibleRaces = ["human"], CompatibleStyles = ["medieval"]
        });
        var adaptResolver = new AssetResolver(adaptCatalog, clock: clock);
        AssetResolutionResult adapted = await adaptResolver.ResolveAsync(baseReq with
        {
            AllowAlternative = false, AllowModularComposition = false, AllowProceduralGeneration = false
        }, Token);
        Assert.Equal(AssetResolutionStrategy.AdaptExisting, adapted.Strategy);
        Assert.Equal(AssetSourceKind.Adapted, adapted.Asset!.SourceKind);
        Assert.Equal("source-rock", adapted.Asset.SourceAssetId);
        Assert.True(adapted.RequiresHumanApproval);

        var modularCatalog = new AssetCatalog();
        foreach (string part in new[] { "floor", "wall", "roof" })
        {
            modularCatalog.AddOrReplace(SampleAsset("mod-" + part, category: "architecture", subcategory: part,
                tags: ["modular", "architecture"], colliders: true, lods: 2) with
            {
                Dimensions = new AssetDimension(4, 3, 4)
            });
        }
        var modularResolver = new AssetResolver(modularCatalog, clock: clock);
        AssetRequirement house = Requirement("req-house", "architecture", "house");
        AssetResolutionResult composed = await modularResolver.ResolveAsync(house with
        {
            AllowAlternative = false, AllowAdaptation = false, AllowProceduralGeneration = false
        }, Token);
        Assert.Equal(AssetResolutionStrategy.CombineModular, composed.Strategy);
        Assert.Equal(AssetSourceKind.ModularComposite, composed.Asset!.SourceKind);
        Assert.Equal(3, composed.Asset.Dependencies.Count);

        AssetRequirement noProcNoAlternative = baseReq with
        {
            AllowAlternative = false, AllowAdaptation = false, AllowModularComposition = false,
            AllowProceduralGeneration = false
        };
        var emptyResolver = new AssetResolver(new AssetCatalog(), clock: clock);
        AssetResolutionResult pending2 = await emptyResolver.ResolveAsync(noProcNoAlternative, Token);
        Assert.Equal(AssetResolutionStrategy.PendingPlaceholder, pending2.Strategy);
    }

    [Fact]
    public async Task DemonArchitectVolcanicScenario_EndToEnd()
    {
        var clock = new ManualClock();
        var store = new InMemoryAssetArchitectStore();
        var system = new AssetArchitectSystem(store, clock: clock);
        await system.InitializeAsync(Token);
        Guid demonArchitect = Guid.NewGuid();
        Guid reviewer = Guid.NewGuid();

        // 1. Identify available assets / detect missing resources.
        IReadOnlyList<AssetSearchHit> initial = system.SearchAssets(new AssetSearchQuery(
            Biome: "volcanic", Race: "demon", Style: "obsidian-fortress"));
        Assert.Empty(initial);

        // 2. Request volcanic rock, ground material, lava river and vegetation.
        (string Category, string Subcategory, string Key)[] resources =
        [
            ("rock", "rock", "volcanic-rock"),
            ("material", "ground-material", "volcanic-ground"),
            ("lava", "lava-river", "volcanic-lava"),
            ("vegetation", "bush", "volcanic-bush")
        ];
        var requests = new List<AssetRequest>();
        foreach ((string category, string subcategory, string key) in resources)
        {
            AssetRequirement requirement = Requirement("demon-" + key, category, subcategory,
                tags: ["volcanic", "demon"], allowProcedural: true);
            AssetRequest created = await system.SubmitRequestAsync(
                demonArchitect, AssetArchitectRequesterRole.TerritorialArchitect,
                "volcanic-region", requirement, key, 50, Token);
            AssetRequest duplicate = await system.SubmitRequestAsync(
                demonArchitect, AssetArchitectRequesterRole.TerritorialArchitect,
                "volcanic-region", requirement, key, 50, Token);
            Assert.Equal(created.RequestId, duplicate.RequestId);
            requests.Add(created);
        }

        // 3. Resolve/process: all missing resources go through procedural generation.
        var approvedIds = new List<string>();
        foreach (AssetRequest request in requests)
        {
            AssetResolutionResult resolution = await system.ResolveAsync(request.Requirement, Token);
            Assert.Equal(AssetResolutionStrategy.ProceduralGeneration, resolution.Strategy);
            Assert.Equal(0, resolution.Attempts.Count(a => a.Strategy == AssetResolutionStrategy.CatalogExact && a.Outcome == "selected"));

            AssetRequest processed = await system.ProcessRequestAsync(request.RequestId, Token);
            Assert.Equal(AssetRequestStatus.AwaitingReview, processed.Status);
            Assert.Equal(AssetResolutionStrategy.ProceduralGeneration, processed.Strategy);
            Assert.NotNull(processed.ValidationReportId);
            Assert.True(processed.RequiresHumanApproval);

            AssetValidationReport? report = await system.GetValidationReportAsync(
                processed.ValidationReportId, processed.ResultAssetId, processed.ResultAssetVersion, Token);
            Assert.NotNull(report);
            Assert.True(report!.Passed, string.Join("; ", report.Issues.Select(i => i.Code)));

            // Runtime architects cannot see generated assets before approval.
            Assert.Empty(system.SearchAssets(new AssetSearchQuery(Category: request.Requirement.Category,
                Biome: "volcanic", Race: "demon", Style: "obsidian-fortress")));

            // 4. Supervised approval, then register as available.
            AssetRequest approved = await system.ApproveRequestAsync(processed.RequestId, reviewer, "reviewed", Token);
            Assert.Equal(AssetRequestStatus.Approved, approved.Status);
            Assert.NotNull(processed.ResultAssetId);
            approvedIds.Add(processed.ResultAssetId!);
        }

        // 5. Catalog + WorldBuilder availability now expose the approved assets.
        IReadOnlyList<AssetSearchHit> available = system.SearchAssets(new AssetSearchQuery(
            Biome: "volcanic", Race: "demon", Style: "obsidian-fortress"));
        Assert.Equal(4, available.Count);
        (IReadOnlyList<WorldBuilderAssetAvailability> wbAssets, IReadOnlyList<PrefabDefinition> prefabs) =
            await system.GetWorldBuilderAvailabilityAsync(Token);
        Assert.Equal(4, wbAssets.Count);
        Assert.Equal(4, prefabs.Count);
        Assert.All(wbAssets, a => Assert.StartsWith("assets/procedural/", a.AddressableAddress));

        // 6. A repeat request resolves from the catalog without regenerating.
        AssetRequest repeat = await system.SubmitRequestAsync(
            demonArchitect, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("demon-volcanic-rock-again", "rock", "rock", tags: ["volcanic", "obsidian"]),
            "volcanic-rock-repeat", 10, Token);
        AssetRequest repeatProcessed = await system.ProcessRequestAsync(repeat.RequestId, Token);
        Assert.Equal(AssetRequestStatus.Approved, repeatProcessed.Status);
        Assert.Equal(AssetResolutionStrategy.CatalogExact, repeatProcessed.Strategy);
        Assert.Equal(1, repeatProcessed.Attempts);
        Assert.Contains(approvedIds, id => id == repeatProcessed.ResultAssetId);
        Assert.Equal(4, system.Catalog.Count);

        // 7. Catalog/requests survive a restart.
        var restarted = new AssetArchitectSystem(store, clock: clock);
        await restarted.InitializeAsync(Token);
        Assert.Equal(4, restarted.SearchAssets(new AssetSearchQuery(
            Biome: "volcanic", Race: "demon", Style: "obsidian-fortress")).Count);
        AssetRequest reloaded = (await restarted.GetRequestAsync(requests[0].RequestId, Token))!;
        Assert.Equal(AssetRequestStatus.Approved, reloaded.Status);
        Assert.NotNull(reloaded.ResultAssetId);
        Assert.NotNull(await restarted.InspectAssetAsync(reloaded.ResultAssetId!, reloaded.ResultAssetVersion, Token));

        // 8. Produced report with actual results.
        IReadOnlyList<AssetAuditRecord> audit = await restarted.ListAuditAsync(null, 100, Token);
        Assert.Contains(audit, a => a.Action == "asset.registered");
        Assert.Contains(audit, a => a.Action == "asset.approved");
        foreach (string id in approvedIds)
        {
            IReadOnlyList<AssetDescriptor> versions = await restarted.ListAssetVersionsAsync(id, Token);
            Assert.Single(versions);
        }
    }

    [Fact]
    public async Task RequestRecovery_ResetsInterruptedResolvingRequests()
    {
        var store = new InMemoryAssetArchitectStore();
        var clock = new ManualClock();
        var system = new AssetArchitectSystem(store, clock: clock);
        await system.InitializeAsync(Token);
        AssetRequest created = await system.SubmitRequestAsync(
            Guid.NewGuid(), AssetArchitectRequesterRole.TerritorialArchitect, "world",
            Requirement("recover-me", "rock", "rock"), "recover-key", 1, Token);
        await store.SaveRequestAsync(created with { Status = AssetRequestStatus.Resolving, Attempts = 1 }, Token);

        var restarted = new AssetArchitectSystem(store, clock: clock);
        await restarted.InitializeAsync(Token);
        AssetRequest recovered = (await restarted.GetRequestAsync(created.RequestId, Token))!;
        Assert.Equal(AssetRequestStatus.Pending, recovered.Status);
        Assert.Contains(recovered.Events, e => e.Message.Contains("recovered", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessPendingRequests_ProcessesBoundedBatchWithoutApprovalOrPublication()
    {
        var clock = new ManualClock();
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: clock);
        await system.InitializeAsync(Token);
        Guid requester = Guid.NewGuid();
        var queued = new List<AssetRequest>();
        for (int i = 0; i < 3; i++)
        {
            queued.Add(await system.SubmitRequestAsync(
                requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
                Requirement("batch-rock-" + i, "rock", "rock"), "batch-key-" + i, 10, Token));
        }

        IReadOnlyList<AssetRequest> firstBatch = await system.ProcessPendingRequestsAsync(2, Token);
        Assert.Equal(2, firstBatch.Count);
        Assert.Equal(2, firstBatch.Select(r => r.RequestId).Distinct().Count());
        Assert.All(firstBatch, r => Assert.Equal(AssetRequestStatus.AwaitingReview, r.Status));
        Assert.All(firstBatch, r => Assert.True(r.RequiresHumanApproval));
        foreach (AssetRequest processed in firstBatch)
        {
            AssetDescriptor? asset = await system.InspectAssetAsync(
                processed.ResultAssetId!, processed.ResultAssetVersion, Token);
            Assert.NotNull(asset);
            Assert.Equal(AssetPublicationStatus.PendingReview, asset!.PublicationStatus);
            AssetValidationReport? report = await system.GetValidationReportAsync(
                processed.ValidationReportId, processed.ResultAssetId, processed.ResultAssetVersion, Token);
            Assert.NotNull(report);
            Assert.True(report!.Passed);
        }
        Assert.Empty(system.SearchAssets(new AssetSearchQuery(
            Category: "rock", Biome: "volcanic", Race: "demon", Style: "obsidian-fortress")));

        IReadOnlyList<AssetRequest> pending = await system.ListRequestsAsync(AssetRequestStatus.Pending, 10, Token);
        AssetRequest remaining = Assert.Single(pending);
        Assert.Contains(queued, q => q.RequestId == remaining.RequestId);
        Assert.DoesNotContain(firstBatch, r => r.RequestId == remaining.RequestId);

        IReadOnlyList<AssetRequest> secondBatch = await system.ProcessPendingRequestsAsync(2, Token);
        AssetRequest last = Assert.Single(secondBatch);
        Assert.Equal(remaining.RequestId, last.RequestId);
        Assert.Equal(AssetRequestStatus.AwaitingReview, last.Status);
        Assert.Empty(await system.ProcessPendingRequestsAsync(2, Token));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => system.ProcessPendingRequestsAsync(0, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => system.ProcessPendingRequestsAsync(AssetArchitectSystem.MaxPendingBatchSize + 1, Token));
    }

    [Fact]
    public async Task ReProcessingAwaitingReviewRequest_IsIdempotentUntilExplicitRegeneration()
    {
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        Guid requester = Guid.NewGuid();
        AssetRequest created = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("idempotent-review", "rock", "rock"), "idempotent-review-key", 10, Token);
        AssetRequest processed = await system.ProcessRequestAsync(created.RequestId, Token);
        Assert.Equal(AssetRequestStatus.AwaitingReview, processed.Status);
        Assert.Equal(1, processed.Attempts);
        Assert.NotNull(processed.ResultAssetId);
        Assert.NotNull(processed.ResultAssetVersion);
        Assert.NotNull(processed.ValidationReportId);

        AssetRequest repeated = await system.ProcessRequestAsync(created.RequestId, Token);
        Assert.Equal(processed.RequestId, repeated.RequestId);
        Assert.Equal(AssetRequestStatus.AwaitingReview, repeated.Status);
        Assert.Equal(1, repeated.Attempts);
        Assert.Equal(processed.ResultAssetId, repeated.ResultAssetId);
        Assert.Equal(processed.ResultAssetVersion, repeated.ResultAssetVersion);
        Assert.Equal(processed.ValidationReportId, repeated.ValidationReportId);
        Assert.Equal(processed.Events.Count, repeated.Events.Count);
        IReadOnlyList<AssetAuditRecord> audit = await system.ListAuditAsync(processed.ResultAssetId, 100, Token);
        Assert.Single(audit, a => a.Action == "asset.registered");

        AssetRequest regenerated = await system.RequestRegenerationAsync(
            processed.RequestId, Guid.NewGuid(), "explicit retry", Token);
        Assert.NotEqual(processed.RequestId, regenerated.RequestId);
        Assert.Equal(AssetRequestStatus.Pending, regenerated.Status);
    }

    [Fact]
    public async Task ConcurrentPendingBatches_ProcessEachPendingRequestOnce()
    {
        var store = new BlockingPendingListStore(new InMemoryAssetArchitectStore());
        var system = new AssetArchitectSystem(store, clock: new ManualClock());
        await system.InitializeAsync(Token);
        Guid requester = Guid.NewGuid();
        AssetRequest firstQueued = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("concurrent-batch-1", "rock", "rock"), "concurrent-batch-key-1", 10, Token);
        AssetRequest secondQueued = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("concurrent-batch-2", "rock", "rock"), "concurrent-batch-key-2", 10, Token);

        Task<IReadOnlyList<AssetRequest>> firstBatchTask = system.ProcessPendingRequestsAsync(1, Token);
        await store.WaitUntilFirstPendingListAsync();
        Task<IReadOnlyList<AssetRequest>> secondBatchTask = system.ProcessPendingRequestsAsync(1, Token);
        await Task.Yield();
        store.ReleaseFirstPendingList();

        IReadOnlyList<AssetRequest>[] batches = await Task.WhenAll(firstBatchTask, secondBatchTask);
        AssetRequest firstProcessed = Assert.Single(batches[0]);
        AssetRequest secondProcessed = Assert.Single(batches[1]);
        Assert.NotEqual(firstProcessed.RequestId, secondProcessed.RequestId);
        string[] queuedIds = new[] { firstQueued.RequestId, secondQueued.RequestId }
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        string[] processedIds = new[] { firstProcessed.RequestId, secondProcessed.RequestId }
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(queuedIds, processedIds);
        Assert.All(batches.Select(batch => Assert.Single(batch)), request =>
        {
            Assert.Equal(AssetRequestStatus.AwaitingReview, request.Status);
            Assert.Equal(1, request.Attempts);
            Assert.True(request.RequiresHumanApproval);
        });
        Assert.Empty(await system.ListRequestsAsync(AssetRequestStatus.Pending, 10, Token));
    }

    [Fact]
    public async Task ConcurrentDuplicateSubmissions_ConvergeToSingleRequestAndAudit()
    {
        var store = new BlockingFirstLookupStore(new InMemoryAssetArchitectStore());
        var system = new AssetArchitectSystem(store, clock: new ManualClock());
        await system.InitializeAsync(Token);
        Guid requester = Guid.NewGuid();

        Task<AssetRequest> first = system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("duplicate-submit", "rock", "rock"), "duplicate-submit-key", 10, Token);
        await store.WaitUntilFirstLookupAsync();
        Task<AssetRequest> second = system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("duplicate-submit", "rock", "rock"), "duplicate-submit-key", 10, Token);
        await Task.Delay(100, Token);
        Assert.Equal(1, store.MaxConcurrentLookups);
        store.ReleaseFirstLookup();

        AssetRequest[] results = await Task.WhenAll(first, second);
        Assert.Equal(results[0].RequestId, results[1].RequestId);
        Assert.Equal(1, store.MaxConcurrentLookups);
        Assert.Single(await system.ListRequestsAsync(null, 10, Token));
        IReadOnlyList<AssetAuditRecord> audit = await system.ListAuditAsync(null, 100, Token);
        Assert.Single(audit, a => a.Action == "request.created");
    }

    [Fact]
    public async Task StaleSubmissionCannotResetAnotherInstanceReview()
    {
        var store = new InMemoryAssetArchitectStore();
        await VerifyStaleSubmissionAsync(store, store);
    }

    [Mongo]
    public async Task MongoStaleSubmissionCannotResetAnotherInstanceReview()
    {
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=10000");
        var db = mongo.GetDatabase("roh_asset_race_" + Guid.NewGuid().ToString("N"));
        await VerifyStaleSubmissionAsync(new MongoAssetArchitectStore(db), new MongoAssetArchitectStore(db));
    }

    private static async Task VerifyStaleSubmissionAsync(IAssetArchitectStore first, IAssetArchitectStore second)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        var delayed = new BlockingFirstLookupStore(first);
        var slow = new AssetArchitectSystem(delayed, clock: new ManualClock());
        var fast = new AssetArchitectSystem(second, clock: new ManualClock());
        await slow.InitializeAsync(token);
        await fast.InitializeAsync(token);
        Guid requester = Guid.NewGuid();
        Task<AssetRequest> SubmitAsync(AssetArchitectSystem system) => system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("concurrent", "rock", "rock"), "concurrent-key", 10, token);

        Task<AssetRequest> stale = SubmitAsync(slow);
        await delayed.WaitUntilFirstLookupAsync().WaitAsync(token);
        AssetRequest processed;
        try
        {
            AssetRequest winner = await SubmitAsync(fast);
            processed = await fast.ProcessRequestAsync(winner.RequestId, token);
            Assert.Equal(AssetRequestStatus.AwaitingReview, processed.Status);
        }
        finally
        {
            delayed.ReleaseFirstLookup();
        }

        AssetRequest replay = await stale;
        Assert.Equal(processed.RequestId, replay.RequestId);
        Assert.Equal(processed.Status, replay.Status);
        Assert.Equal(processed.ResultAssetId, replay.ResultAssetId);
        AssetRequest persisted = Assert.Single(await fast.ListRequestsAsync(null, 10, token));
        Assert.Equal(processed.Status, persisted.Status);
        Assert.Equal(processed.Attempts, persisted.Attempts);
        Assert.Single(await fast.ListAuditAsync(null, 100, token), entry => entry.Action == "request.created");
    }

    [Fact]
    public async Task IdempotencyKeysAreScopedPerRequester()
    {
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        Guid firstRequester = Guid.NewGuid();
        Guid secondRequester = Guid.NewGuid();

        AssetRequest first = await system.SubmitRequestAsync(
            firstRequester, AssetArchitectRequesterRole.TerritorialArchitect, "world-a",
            Requirement("scope-first", "rock", "rock"), "shared-idempotency-key", 10, Token);
        AssetRequest second = await system.SubmitRequestAsync(
            secondRequester, AssetArchitectRequesterRole.TerritorialArchitect, "world-b",
            Requirement("scope-second", "rock", "rock"), "shared-idempotency-key", 20, Token);

        Assert.NotEqual(first.RequestId, second.RequestId);
        Assert.Equal(firstRequester, first.RequesterId);
        Assert.Equal(secondRequester, second.RequesterId);
        AssetRequest storedFirst = (await system.GetRequestAsync(first.RequestId, Token))!;
        AssetRequest storedSecond = (await system.GetRequestAsync(second.RequestId, Token))!;
        Assert.Equal("scope-first", storedFirst.Requirement.RequirementId);
        Assert.Equal("world-a", storedFirst.WorldId);
        Assert.Equal("scope-second", storedSecond.Requirement.RequirementId);
        Assert.Equal("world-b", storedSecond.WorldId);

        AssetRequest firstRepeat = await system.SubmitRequestAsync(
            firstRequester, AssetArchitectRequesterRole.TerritorialArchitect, "world-a",
            Requirement("scope-first", "rock", "rock"), "shared-idempotency-key", 10, Token);
        AssetRequest secondRepeat = await system.SubmitRequestAsync(
            secondRequester, AssetArchitectRequesterRole.TerritorialArchitect, "world-b",
            Requirement("scope-second", "rock", "rock"), "shared-idempotency-key", 20, Token);
        Assert.Equal(first.RequestId, firstRepeat.RequestId);
        Assert.Equal(second.RequestId, secondRepeat.RequestId);
        Assert.Equal(2, (await system.ListRequestsAsync(null, 10, Token)).Count);
        IReadOnlyList<AssetAuditRecord> audit = await system.ListAuditAsync(null, 100, Token);
        Assert.Equal(2, audit.Count(a => a.Action == "request.created"));
    }

    [Fact]
    public async Task RegenerationPreservesRequesterOwnershipAndBoundsIdempotencyKey()
    {
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        Guid requester = Guid.NewGuid();
        Guid reviewer = Guid.NewGuid();
        string maximumKey = new('k', 128);
        AssetRequest original = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("regen-long-key", "rock", "rock"), maximumKey, 5, Token);
        AssetRequest processed = await system.ProcessRequestAsync(original.RequestId, Token);
        AssetRequest rejected = await system.RejectRequestAsync(
            processed.RequestId, reviewer, "retry needed", Token);

        AssetRequest regenerated = await system.RequestRegenerationAsync(
            rejected.RequestId, reviewer, "retry with same owner", Token);

        Assert.Equal(requester, regenerated.RequesterId);
        Assert.NotEqual(original.RequestId, regenerated.RequestId);
        Assert.Equal(AssetRequestStatus.Pending, regenerated.Status);
        Assert.True(regenerated.IdempotencyKey.Length <= 128);
        Assert.NotEqual(maximumKey, regenerated.IdempotencyKey);
        Assert.Equal(requester,
            (await system.GetRequestAsync(regenerated.RequestId, Token))!.RequesterId);
        AssetRequest originalAfter = (await system.GetRequestAsync(rejected.RequestId, Token))!;
        Assert.Contains(originalAfter.Events, e => e.Type == AssetRequestEventType.RegenerationRequested);
        IReadOnlyList<AssetAuditRecord> audit = await system.ListAuditAsync(null, 100, Token);
        Assert.Contains(audit, a => a.Action == "asset.regeneration_requested" &&
                                    a.ActorId == reviewer.ToString("D") &&
                                    a.RequestId == regenerated.RequestId);
    }

    [Fact]
    public Task PublicationAndRecoveryVisitEveryPageAndRespectVersions() =>
        VerifyMaintenancePagesAsync(new InMemoryAssetArchitectStore(), 501);

    [Mongo]
    public async Task MongoPublicationAndRecoveryVisitEveryPageAndRespectVersions()
    {
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=10000");
        var db = mongo.GetDatabase("roh_asset_pages_" + Guid.NewGuid().ToString("N"));
        await VerifyMaintenancePagesAsync(new MongoAssetArchitectStore(db), 101);
    }

    private static async Task VerifyMaintenancePagesAsync(IAssetArchitectStore store, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        CancellationToken token = timeout.Token;
        var (system, asset, _) = await GeneratedApprovedAsync(ProceduralAssetKind.Rock, store);
        var original = Assert.Single(await store.ListRequestsAsync(AssetRequestStatus.Approved, 1, token));
        var reviewer = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            system.AuthorizePublicationAsync(asset.AssetId, " ", reviewer, token));

        async Task<AssetRequest> SeedAsync(string key, AssetRequestStatus status, string? version)
        {
            var request = await system.SubmitRequestAsync(original.RequesterId, original.RequesterRole,
                original.WorldId, original.Requirement, key, 20, token);
            var updated = request with
            {
                Status = status,
                ResultAssetId = version is null ? null : asset.AssetId,
                ResultAssetVersion = version
            };
            await store.SaveRequestAsync(updated, token);
            return updated;
        }

        var other = await SeedAsync("other-version", AssetRequestStatus.Approved, "another-version");
        for (int i = 0; i < count; i++)
            await SeedAsync("matching-" + i, AssetRequestStatus.Approved, asset.Version);
        for (int i = 0; i < 101; i++)
            await SeedAsync("interrupted-" + i, AssetRequestStatus.Resolving, null);

        await system.InitializeAsync(token);
        Assert.Empty(await store.ListRequestsAsync(AssetRequestStatus.Resolving, 1, token));
        Assert.Equal(101, (await store.ListRequestsAsync(AssetRequestStatus.Pending, 200, token)).Count);
        await system.AuthorizePublicationAsync(asset.AssetId, asset.Version, reviewer, token);
        var remaining = Assert.Single(await store.ListRequestsAsync(AssetRequestStatus.Approved, 500, token));
        Assert.Equal(other.RequestId, remaining.RequestId);
        Assert.DoesNotContain(remaining.Events, e => e.Type == AssetRequestEventType.Published);

        // A delayed writer must not revert the now-published request.
        Assert.False(await store.TryTransitionRequestAsync(original with { Status = AssetRequestStatus.Rejected },
            AssetRequestStatus.Approved, token));
        var published = Assert.IsType<AssetRequest>(await store.GetRequestAsync(original.RequestId, token));
        Assert.Equal(AssetRequestStatus.Published, published.Status);
        Assert.Single(published.Events, e => e.Type == AssetRequestEventType.Published);
    }

    [Fact]
    public async Task ReviewRequiresAnExactVersionAndMatchingReportAndCannotUndoPublication()
    {
        var store = new InMemoryAssetArchitectStore();
        var system = new AssetArchitectSystem(store, clock: new ManualClock());
        var reviewer = Guid.NewGuid();
        var request = await system.SubmitRequestAsync(Guid.NewGuid(), AssetArchitectRequesterRole.TerritorialArchitect,
            "world", Requirement("review", "rock", "rock"), "review", 10, Token);
        var candidate = await system.ProcessRequestAsync(request.RequestId, Token);
        var report = Assert.IsType<AssetValidationReport>(
            await store.GetValidationReportAsync(candidate.ValidationReportId!, Token));

        Task<AssetRequest> ApproveAsync() => system.ApproveRequestAsync(request.RequestId, reviewer, "ok", Token);
        await store.SaveRequestAsync(candidate with { ResultAssetVersion = null }, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(ApproveAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            system.RejectRequestAsync(request.RequestId, reviewer, "reject", Token));
        await store.SaveRequestAsync(candidate, Token);
        await store.SaveValidationReportAsync(report with { AssetId = "unrelated" }, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(ApproveAsync);
        await store.SaveValidationReportAsync(report with { AssetVersion = "different" }, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(ApproveAsync);
        Assert.Equal(AssetPublicationStatus.PendingReview,
            (await store.GetAssetAsync(report.AssetId, report.AssetVersion, Token))!.PublicationStatus);

        await store.SaveValidationReportAsync(report, Token);
        await ApproveAsync();
        await system.AuthorizePublicationAsync(report.AssetId, report.AssetVersion, reviewer, Token);
        // Another review can still refer to the same deterministic asset.
        var other = await system.SubmitRequestAsync(candidate.RequesterId, candidate.RequesterRole,
            candidate.WorldId, candidate.Requirement, "another-review", 10, Token);
        await store.SaveRequestAsync(candidate with { RequestId = other.RequestId, IdempotencyKey = other.IdempotencyKey }, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            system.ApproveRequestAsync(other.RequestId, reviewer, "late", Token));
        Assert.Equal(AssetPublicationStatus.Published,
            (await store.GetAssetAsync(report.AssetId, report.AssetVersion, Token))!.PublicationStatus);
        Assert.Single(await store.ListAuditAsync(report.AssetId, 100, Token), a => a.Action == "asset.approved");
    }

    [Fact]
    public async Task AdminReviewTransitionsAreGuardedAndPublicationIsIdempotent()
    {
        var clock = new ManualClock();
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: clock);
        await system.InitializeAsync(Token);
        Guid requester = Guid.NewGuid();
        Guid reviewer = Guid.NewGuid();

        AssetRequest pending = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("guard-pending", "rock", "rock"), "guard-pending-key", 10, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => system.ApproveRequestAsync(pending.RequestId, reviewer, "too early", Token));
        Assert.Equal(AssetRequestStatus.Pending,
            (await system.GetRequestAsync(pending.RequestId, Token))!.Status);

        AssetRequest awaitingRejection = await system.ProcessRequestAsync(pending.RequestId, Token);
        AssetRequest rejected = await system.RejectRequestAsync(
            awaitingRejection.RequestId, reviewer, "not suitable", Token);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => system.ApproveRequestAsync(rejected.RequestId, reviewer, "reconsider", Token));
        Assert.Equal(AssetRequestStatus.Rejected,
            (await system.GetRequestAsync(rejected.RequestId, Token))!.Status);
        Assert.Equal(AssetPublicationStatus.Rejected,
            (await system.InspectAssetAsync(rejected.ResultAssetId!, rejected.ResultAssetVersion, Token))!.PublicationStatus);

        AssetRequest pendingToPublish = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("guard-publish", "rock", "rock"), "guard-publish-key", 10, Token);
        AssetRequest awaitingReview = await system.ProcessRequestAsync(pendingToPublish.RequestId, Token);
        AssetRequest approved = await system.ApproveRequestAsync(
            awaitingReview.RequestId, reviewer, "reviewed", Token);
        AssetRequest approvedAgain = await system.ApproveRequestAsync(
            approved.RequestId, reviewer, "reviewed again", Token);
        Assert.Equal(AssetRequestStatus.Approved, approvedAgain.Status);
        IReadOnlyList<AssetAuditRecord> approvedAudit = await system.ListAuditAsync(approved.ResultAssetId, 100, Token);
        Assert.Single(approvedAudit, a => a.Action == "asset.approved");

        AssetDescriptor published = await system.AuthorizePublicationAsync(
            approved.ResultAssetId!, approved.ResultAssetVersion!, reviewer, Token);
        Assert.Equal(AssetPublicationStatus.Published, published.PublicationStatus);
        clock.Now = clock.Now.AddHours(1);
        AssetDescriptor publishedAgain = await system.AuthorizePublicationAsync(
            published.AssetId, published.Version, reviewer, Token);
        Assert.Equal(AssetPublicationStatus.Published, publishedAgain.PublicationStatus);
        Assert.Equal(published.UpdatedUtc, publishedAgain.UpdatedUtc);
        IReadOnlyList<AssetAuditRecord> publishedAudit = await system.ListAuditAsync(published.AssetId, 100, Token);
        Assert.Single(publishedAudit, a => a.Action == "asset.published");
        Assert.Equal(AssetRequestStatus.Published,
            (await system.GetRequestAsync(approved.RequestId, Token))!.Status);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => system.RejectRequestAsync(approved.RequestId, reviewer, "too late", Token));
        AssetRequest finalRequest = (await system.GetRequestAsync(approved.RequestId, Token))!;
        Assert.Equal(AssetRequestStatus.Published, finalRequest.Status);
        AssetDescriptor finalAsset = (await system.InspectAssetAsync(
            published.AssetId, published.Version, Token))!;
        Assert.Equal(AssetPublicationStatus.Published, finalAsset.PublicationStatus);

        AssetRequest reuse = await system.SubmitRequestAsync(
            requester, AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("guard-publish", "rock", "rock"), "guard-publish-reuse-key", 10, Token);
        AssetRequest reuseApproved = await system.ProcessRequestAsync(reuse.RequestId, Token);
        Assert.Equal(AssetRequestStatus.Approved, reuseApproved.Status);
        Assert.Equal(published.AssetId, reuseApproved.ResultAssetId);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => system.RejectRequestAsync(reuse.RequestId, reviewer, "asset already published", Token));
        Assert.Equal(AssetRequestStatus.Approved,
            (await system.GetRequestAsync(reuse.RequestId, Token))!.Status);
        Assert.Equal(AssetPublicationStatus.Published,
            (await system.InspectAssetAsync(published.AssetId, published.Version, Token))!.PublicationStatus);
    }

    [Fact]
    public async Task Admin_RejectRegenerationAndPublicationAreSupervised()
    {
        var clock = new ManualClock();
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: clock);
        await system.InitializeAsync(Token);
        Guid demon = Guid.NewGuid();
        Guid reviewer = Guid.NewGuid();
        AssetRequest created = await system.SubmitRequestAsync(demon, AssetArchitectRequesterRole.TerritorialArchitect,
            "world", Requirement("admin-req", "rock", "rock"), "admin-key", 1, Token);
        AssetRequest processed = await system.ProcessRequestAsync(created.RequestId, Token);
        AssetRequest rejected = await system.RejectRequestAsync(processed.RequestId, reviewer, "needs better silhouette", Token);
        Assert.Equal(AssetRequestStatus.Rejected, rejected.Status);
        Assert.Equal(AssetPublicationStatus.Rejected,
            (await system.InspectAssetAsync(processed.ResultAssetId!, processed.ResultAssetVersion, Token))!.PublicationStatus);

        AssetRequest regenerated = await system.RequestRegenerationAsync(processed.RequestId, reviewer, "retry", Token);
        Assert.NotEqual(processed.RequestId, regenerated.RequestId);
        Assert.Equal(AssetRequestStatus.Pending, regenerated.Status);

        var (sys2, asset, _) = await GeneratedApprovedAsync(ProceduralAssetKind.Rock);
        Assert.Equal(AssetPublicationStatus.Approved, asset.PublicationStatus);
        AssetDescriptor published = await sys2.AuthorizePublicationAsync(asset.AssetId, asset.Version, reviewer, Token);
        Assert.Equal(AssetPublicationStatus.Published, published.PublicationStatus);
    }

    [Fact]
    public async Task DistributionCatalog_PlansCacheDownloadPlaceholderRollbackAndCompatibility()
    {
        var clock = new ManualClock();
        var store = new InMemoryAssetArchitectStore();
        var distributionStore = new InMemoryAssetDistributionStore();
        var system = new AssetArchitectSystem(store, clock: clock);
        await system.InitializeAsync(Token);
        Guid reviewer = Guid.NewGuid();
        Guid requester = Guid.NewGuid();

        // Publish one real generated asset via the supervised flow.
        AssetRequest created = await system.SubmitRequestAsync(requester, AssetArchitectRequesterRole.TerritorialArchitect,
            "world", Requirement("dist-rock", "rock", "rock"), "dist-key", 1, Token);
        AssetRequest processed = await system.ProcessRequestAsync(created.RequestId, Token);
        await system.ApproveRequestAsync(processed.RequestId, reviewer, "ok", Token);
        AssetDescriptor published = await system.AuthorizePublicationAsync(
            processed.ResultAssetId!, processed.ResultAssetVersion!, reviewer, Token);

        // Add an approved placeholder and an approved non-redistributable asset.
        var placeholder = SampleAsset("placeholder-volcanic", category: "placeholder", subcategory: "placeholder",
            publication: AssetPublicationStatus.Published, tags: ["placeholder", "volcanic"],
            biomes: ["volcanic"], races: ["demon"], styles: ["obsidian-fortress"]) with
        {
            AddressableAddress = "assets/placeholder/volcanic"
        };
        var restricted = SampleAsset("restricted-rock", publication: AssetPublicationStatus.Approved, redistribution: false);
        // Directly add descriptor just for catalog builder behavior (system independent).
        AssetDistributionCatalog catalog = AssetDistributionCatalogBuilder.Build(
            [published, placeholder, restricted],
            "Windows64", "roh-content", 3, 1, 5, clock.GetUtcNow().UtcDateTime, "https://cdn.example/roh");
        Assert.Equal(2, catalog.Bundles.Count);
        AssetDistributionBundle rockBundle = Assert.Single(catalog.Bundles, b => b.AssetId == published.AssetId);
        Assert.Equal("windows64", rockBundle.Platform);
        Assert.Contains("/bundle-windows64-", rockBundle.RemoteUrl!);
        Assert.Contains(catalog.Bundles, b => b.AssetId == placeholder.AssetId && b.IsPlaceholder);

        var distribution = new AssetDistributionService(system, distributionStore, clock);
        await distributionStore.SaveCatalogAsync("Windows64", catalog, Token);

        // Compatible client with empty cache plans download with dependencies first.
        AssetDistributionPlan download = AssetDistributionPlanner.PlanInstall(catalog,
            new AssetDistributionClientState(2, "Windows64", new Dictionary<string, string>(), []),
            [published.AssetId]);
        Assert.True(download.CanInstall);
        Assert.Contains(download.Steps, s => s.Action == "Download");

        // Incompatible client version fails clearly.
        AssetDistributionPlan incompatible = AssetDistributionPlanner.PlanInstall(catalog,
            new AssetDistributionClientState(99, "Windows64", new Dictionary<string, string>(), []),
            [published.AssetId]);
        Assert.False(incompatible.CanInstall);
        Assert.Contains(incompatible.Messages, m => m.Contains("compatibility range", StringComparison.Ordinal));

        // Verified cache avoids download; tampered hash forces download.
        var bundle = rockBundle;
        var verified = new AssetDistributionClientState(2, "Windows64", new Dictionary<string, string>(),
            [new AssetDistributionCacheEntry(bundle.BundleId, bundle.BundleHash, bundle.AssetVersion, "cache/x", true)]);
        AssetDistributionPlan cached = AssetDistributionPlanner.PlanInstall(catalog, verified, [published.AssetId]);
        Assert.True(cached.CanInstall);
        Assert.Contains(cached.Steps, s => s.Action == "UseCache");
        var tampered = new AssetDistributionClientState(2, "Windows64", new Dictionary<string, string>(),
            [new AssetDistributionCacheEntry(bundle.BundleId, "deadbeef", bundle.AssetVersion, "cache/x", true)]);
        AssetDistributionPlan retry = AssetDistributionPlanner.PlanInstall(catalog, tampered, [published.AssetId]);
        Assert.Contains(retry.Steps, s => s.Action == "Download");

        // Version upgrade records rollback version.
        var installedOld = new AssetDistributionClientState(2, "Windows64",
            new Dictionary<string, string>(StringComparer.Ordinal) { [published.AssetId] = "0.9.0" },
            []);
        AssetDistributionPlan upgrade = AssetDistributionPlanner.PlanInstall(catalog, installedOld, [published.AssetId]);
        Assert.Equal("0.9.0", upgrade.RollbackBundleVersions[published.AssetId]);

        // Placeholder handling.
        AssetDistributionCatalog placeholderCatalog = AssetDistributionCatalogBuilder.Build(
            [placeholder], "Windows64", "roh-content-placeholder", 10, 1, 5, clock.GetUtcNow().UtcDateTime,
            "https://cdn.example/roh");
        AssetDistributionPlan placeholderPlan = AssetDistributionPlanner.PlanInstall(placeholderCatalog,
            new AssetDistributionClientState(2, "Windows64", new Dictionary<string, string>(), []),
            [placeholder.AssetId]);
        Assert.True(placeholderPlan.CanInstall);
        Assert.Contains(placeholderPlan.Steps, s => s.Action == "DownloadPlaceholder");

        // No remote URL and no cache fails.
        AssetDistributionCatalog offlineCatalog = AssetDistributionCatalogBuilder.Build(
            [SampleAsset("offline", publication: AssetPublicationStatus.Published)], "LinuxServer",
            "offline", 1, 1, 5, clock.GetUtcNow().UtcDateTime);
        AssetDistributionPlan offline = AssetDistributionPlanner.PlanInstall(offlineCatalog,
            new AssetDistributionClientState(2, "LinuxServer", new Dictionary<string, string>(), []),
            ["offline"]);
        Assert.False(offline.CanInstall);

        // Distribution store persistence.
        await distributionStore.SaveCatalogAsync("Windows64", placeholderCatalog, Token);
        AssetDistributionCatalog? latest = await distributionStore.GetLatestCatalogAsync("windows64", Token);
        Assert.Equal("roh-content-placeholder", latest!.CatalogId);
        await distributionStore.SaveCacheEntryAsync("Windows64",
            new AssetDistributionCacheEntry(bundle.BundleId, bundle.BundleHash, bundle.AssetVersion, "cache/x", true), Token);
        Assert.Single(await distributionStore.ListCacheEntriesAsync("windows64", Token));
    }

    [Fact]
    public async Task DistributionCatalog_RejectsUnpublishedInvalidAndCyclicDependencies()
    {
        var now = DateTime.UtcNow;
        AssetDescriptor draft = SampleAsset("draft", publication: AssetPublicationStatus.PendingReview);
        Assert.Empty(AssetDistributionCatalogBuilder.Build([draft], "Windows64", "c", 1, 1, 5, now).Bundles);
        Assert.Throws<InvalidOperationException>(() => AssetDistributionCatalogBuilder.Build(
            [SampleAsset("noredist", redistribution: false)], "Windows64", "c", 1, 1, 5, now));
        Assert.Throws<InvalidOperationException>(() => AssetDistributionCatalogBuilder.Build(
            [SampleAsset("dep-missing", dependencies: ["missing"])], "Windows64", "c", 1, 1, 5, now));
        Assert.Throws<InvalidOperationException>(() => AssetDistributionCatalogBuilder.Build(
        [
            SampleAsset("a", dependencies: ["b"]),
            SampleAsset("b", dependencies: ["a"])
        ], "Windows64", "c", 1, 1, 5, now));
    }

    [Fact]
    public async Task Bridge_AssetArchitectToolsEnforceScopeSchemasAndOwnership()
    {
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        var bridge = new EditorBridgeDispatcher(new PrefabCatalog(1, Array.Empty<PrefabDefinition>()));
        bridge.RegisterAssetArchitectTools(system);

        string[] runtimeTools = ["SearchAssets", "InspectAsset", "RequestAsset", "ResolveAsset",
            "PreviewAsset", "GetAssetRequestStatus"];
        string[] developerTools = ["GenerateProceduralAsset", "ValidateAsset", "ProcessAssetRequest",
            "ApproveAssetRequest", "RejectAssetRequest", "RequestAssetRegeneration", "AuthorizeAssetPublication"];
        foreach (string tool in runtimeTools)
            Assert.Contains(bridge.Catalog(BridgeCallerScope.RuntimeNpc), t => t.Name == tool);
        foreach (string tool in developerTools)
            Assert.Contains(bridge.Catalog(BridgeCallerScope.Developer), t => t.Name == tool);
        Assert.DoesNotContain(bridge.Catalog(BridgeCallerScope.RuntimeNpc), t => t.Name == "ApproveAssetRequest");
        Assert.DoesNotContain(bridge.Catalog(BridgeCallerScope.RuntimeNpc), t => t.Name == "GenerateProceduralAsset");
        Assert.DoesNotContain(bridge.Catalog(BridgeCallerScope.RuntimeNpc), t => t.Name == "AuthorizeAssetPublication");

        // Territorial architect cannot generate or publish.
        BridgeToolResponse deniedGenerate = await bridge.DispatchAsync(new BridgeToolRequest(
            "GenerateProceduralAsset", BridgeCallerScope.RuntimeNpc, false, "b1",
            Args(new { kind = "rock", biome = "volcanic", race = "demon", style = "obsidian" })), Token);
        Assert.Equal(BridgeStatus.Denied, deniedGenerate.Status);
        BridgeToolResponse deniedPublish = await bridge.DispatchAsync(new BridgeToolRequest(
            "AuthorizeAssetPublication", BridgeCallerScope.RuntimeNpc, false, "b2",
            Args(new { assetId = "x", version = "1.0.0" })), Token);
        Assert.Equal(BridgeStatus.Denied, deniedPublish.Status);

        // No filesystem/command parameters accepted, traversal rejected.
        BridgeToolResponse extra = await bridge.DispatchAsync(new BridgeToolRequest(
            "RequestAsset", BridgeCallerScope.RuntimeNpc, false, "b3",
            Args(new
            {
                requirementId = "r1", category = "rock", subcategory = "rock",
                biome = "volcanic", race = "demon", style = "obsidian", command = "rm -rf /"
            }), CallerId: Guid.NewGuid()), Token);
        Assert.Equal(BridgeStatus.InvalidSchema, extra.Status);
        BridgeToolResponse traversal = await bridge.DispatchAsync(new BridgeToolRequest(
            "InspectAsset", BridgeCallerScope.RuntimeNpc, false, "b4",
            Args(new { assetId = "../../etc/passwd" })), Token);
        Assert.Equal(BridgeStatus.PathRejected, traversal.Status);

        Guid demon = Guid.NewGuid();
        BridgeToolResponse requestResponse = await bridge.DispatchAsync(new BridgeToolRequest(
            "RequestAsset", BridgeCallerScope.RuntimeNpc, false, "b5",
            Args(new
            {
                requirementId = "volcanic-rock", category = "rock", subcategory = "rock",
                biome = "volcanic", race = "demon", style = "obsidian-fortress",
                tags = "volcanic obsidian", allowBlender = true
            }), CallerId: demon), Token);
        Assert.Equal(BridgeStatus.Ok, requestResponse.Status);
        var data = JsonSerializer.SerializeToElement(requestResponse.Data);
        string requestId = data.GetProperty("RequestId").GetString()!;
        string assetId = data.GetProperty("ResultAssetId").ValueKind == JsonValueKind.Null
            ? string.Empty : data.GetProperty("ResultAssetId").GetString() ?? string.Empty;
        Assert.Equal(string.Empty, assetId);

        // Other architects cannot inspect requests they do not own.
        BridgeToolResponse otherCaller = await bridge.DispatchAsync(new BridgeToolRequest(
            "GetAssetRequestStatus", BridgeCallerScope.RuntimeNpc, false, "b6",
            Args(new { requestId }), CallerId: Guid.NewGuid()), Token);
        Assert.Equal(BridgeStatus.Denied, otherCaller.Status);
        BridgeToolResponse ownCaller = await bridge.DispatchAsync(new BridgeToolRequest(
            "GetAssetRequestStatus", BridgeCallerScope.RuntimeNpc, false, "b7",
            Args(new { requestId }), CallerId: demon), Token);
        Assert.Equal(BridgeStatus.Ok, ownCaller.Status);

        // Even if the request asked for Blender, territorial request strips that permission.
        AssetRequest stored = (await system.GetRequestAsync(requestId, Token))!;
        Assert.False(stored.Requirement.AllowBlender);

        // ResolveAsset does not execute generation.
        BridgeToolResponse resolve = await bridge.DispatchAsync(new BridgeToolRequest(
            "ResolveAsset", BridgeCallerScope.RuntimeNpc, false, "b8",
            Args(new
            {
                requirementId = "volcanic-rock-2", category = "rock", subcategory = "rock",
                biome = "volcanic", race = "demon", style = "obsidian-fortress"
            }), CallerId: demon), Token);
        Assert.Equal(BridgeStatus.Ok, resolve.Status);
        Assert.Contains("ProceduralGeneration", JsonSerializer.Serialize(resolve.Data,
            new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));

        // Developer can process, preview and approve through typed tools.
        Guid dev = Guid.NewGuid();
        BridgeToolResponse processed = await bridge.DispatchAsync(new BridgeToolRequest(
            "ProcessAssetRequest", BridgeCallerScope.Developer, false, "b9",
            Args(new { requestId }), CallerId: dev), Token);
        Assert.Equal(BridgeStatus.Ok, processed.Status);
        var processedData = JsonSerializer.SerializeToElement(processed.Data);
        string generatedAssetId = processedData.GetProperty("ResultAssetId").GetString()!;
        BridgeToolResponse preview = await bridge.DispatchAsync(new BridgeToolRequest(
            "PreviewAsset", BridgeCallerScope.RuntimeNpc, false, "b10",
            Args(new { assetId = generatedAssetId })), Token);
        Assert.Equal(BridgeStatus.UnknownAsset, preview.Status);
        BridgeToolResponse devPreview = await bridge.DispatchAsync(new BridgeToolRequest(
            "PreviewAsset", BridgeCallerScope.Developer, false, "b11",
            Args(new { assetId = generatedAssetId })), Token);
        Assert.Equal(BridgeStatus.Ok, devPreview.Status);
        JsonElement previewData = JsonSerializer.SerializeToElement(devPreview.Data);
        Assert.Contains("<svg", previewData.GetProperty("PreviewSvg").GetString());
        BridgeToolResponse approve = await bridge.DispatchAsync(new BridgeToolRequest(
            "ApproveAssetRequest", BridgeCallerScope.Developer, false, "b12",
            Args(new { requestId }), CallerId: dev), Token);
        Assert.Equal(BridgeStatus.Ok, approve.Status);
        BridgeToolResponse runtimePreview = await bridge.DispatchAsync(new BridgeToolRequest(
            "PreviewAsset", BridgeCallerScope.RuntimeNpc, false, "b13",
            Args(new { assetId = generatedAssetId })), Token);
        Assert.Equal(BridgeStatus.Ok, runtimePreview.Status);
    }

    [Fact]
    public async Task Bridge_RequestAssetIdempotencyKeyIsScopedByCaller()
    {
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), clock: new ManualClock());
        await system.InitializeAsync(Token);
        var bridge = new EditorBridgeDispatcher(new PrefabCatalog(1, Array.Empty<PrefabDefinition>()));
        bridge.RegisterAssetArchitectTools(system);
        Guid firstCaller = Guid.NewGuid();
        Guid secondCaller = Guid.NewGuid();

        BridgeToolResponse first = await bridge.DispatchAsync(new BridgeToolRequest(
            "RequestAsset", BridgeCallerScope.RuntimeNpc, false, "bridge-scope-1",
            Args(new
            {
                requirementId = "bridge-scope-first", category = "rock", subcategory = "rock",
                biome = "volcanic", race = "demon", style = "obsidian-fortress",
                idempotencyKey = "shared-bridge-key", worldId = "world-first"
            }), CallerId: firstCaller), Token);
        BridgeToolResponse second = await bridge.DispatchAsync(new BridgeToolRequest(
            "RequestAsset", BridgeCallerScope.RuntimeNpc, false, "bridge-scope-2",
            Args(new
            {
                requirementId = "bridge-scope-second", category = "rock", subcategory = "rock",
                biome = "volcanic", race = "demon", style = "obsidian-fortress",
                idempotencyKey = "shared-bridge-key", worldId = "world-second"
            }), CallerId: secondCaller), Token);

        Assert.Equal(BridgeStatus.Ok, first.Status);
        Assert.Equal(BridgeStatus.Ok, second.Status);
        JsonElement firstData = JsonSerializer.SerializeToElement(first.Data);
        JsonElement secondData = JsonSerializer.SerializeToElement(second.Data);
        string firstRequestId = firstData.GetProperty("RequestId").GetString()!;
        string secondRequestId = secondData.GetProperty("RequestId").GetString()!;
        Assert.NotEqual(firstRequestId, secondRequestId);
        Assert.Equal(firstCaller, firstData.GetProperty("RequesterId").GetGuid());
        Assert.Equal(secondCaller, secondData.GetProperty("RequesterId").GetGuid());
        Assert.Equal("world-first", firstData.GetProperty("WorldId").GetString());
        Assert.Equal("world-second", secondData.GetProperty("WorldId").GetString());
        Assert.Equal(2, (await system.ListRequestsAsync(null, 10, Token)).Count);
    }

    [Fact]
    public async Task BlenderProvider_IsOptionalAndFailsCleanlyWhenMissingOrDenied()
    {
        var runner = new FakeBlenderRunner(new BlenderProcessResult(1, "", "not found", false));
        var provider = new BlenderCliAssetProvider(runner, configuredExecutable: "/nonexistent/blender");
        BlenderAvailability availability = await provider.DetectAsync(Token);
        Assert.False(availability.Available);
        Assert.Contains("not found", availability.Reason, StringComparison.OrdinalIgnoreCase);

        BlenderAvailability missingExecutable = await new BlenderCliAssetProvider(scriptDirectory: "/nonexistent").DetectAsync(Token);
        Assert.False(missingExecutable.Available);

        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(), blender: provider);
        await system.InitializeAsync(Token);
        AssetRequest req = await system.SubmitRequestAsync(Guid.NewGuid(),
            AssetArchitectRequesterRole.TerritorialArchitect, "world",
            Requirement("no-proc", "rock", "rock", allowProcedural: false) with
            {
                AllowAlternative = false, AllowAdaptation = false, AllowModularComposition = false,
                AllowBlender = true
            }, "blender-key", 1, Token);
        AssetRequest processed = await system.ProcessRequestAsync(req.RequestId, Token);
        Assert.Equal(AssetRequestStatus.PlaceholderPending, processed.Status);
        Assert.Equal(AssetResolutionStrategy.PendingPlaceholder, processed.Strategy);
    }

    [Fact]
    public async Task ExternalProviders_RemainDisabledWithoutExplicitAuthorization()
    {
        var provider = new FakeExternalProvider("paid-provider", requiresPaidAuthorization: true);
        var registry = new ExternalProviderRegistry();
        registry.Register(provider);
        var system = new AssetArchitectSystem(new InMemoryAssetArchitectStore(),
            externalProviders: registry);
        await system.InitializeAsync(Token);
        AssetRequest req = await system.SubmitRequestAsync(Guid.NewGuid(),
            AssetArchitectRequesterRole.TerritorialArchitect, "world",
            Requirement("external", "rock", "rock", allowProcedural: false) with
            {
                AllowAlternative = false, AllowAdaptation = false, AllowModularComposition = false,
                AllowBlender = false, AllowExternalProvider = true
            }, "external-key", 1, Token);
        AssetRequest processed = await system.ProcessRequestAsync(req.RequestId, Token);
        Assert.Equal(AssetResolutionStrategy.PendingPlaceholder, processed.Strategy);
        Assert.Equal(0, provider.CallCount);
    }

    [Mongo]
    public async Task LegacyRequestSurvivesRestartAndCannotBeReturnedToAnotherRequester()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=10000");
        var db = mongo.GetDatabase("roh_asset_request_legacy");
        var store = new MongoAssetArchitectStore(db);
        var system = new AssetArchitectSystem(store);
        var documents = db.GetCollection<BsonDocument>("world_asset_requests");
        Guid owner = new("932a8940-10bf-49de-af4e-5c011df07283");
        const string key = "shared-legacy";
        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            var original = await system.SubmitRequestAsync(owner, AssetArchitectRequesterRole.TerritorialArchitect,
                "world", Requirement("legacy", "rock", "rock"), key, 5, token);
            await documents.UpdateOneAsync(new BsonDocument("_id", original.RequestId),
                Builders<BsonDocument>.Update.Unset("RequesterId"), cancellationToken: token);
        }

        var legacy = Assert.IsType<AssetRequest>(await store.FindRequestByIdempotencyKeyAsync(owner, key, token));
        Assert.Equal(owner, legacy.RequesterId);
        Assert.Null(await store.FindRequestByIdempotencyKeyAsync(Guid.NewGuid(), key, token));
        var replay = await system.SubmitRequestAsync(owner, AssetArchitectRequesterRole.TerritorialArchitect,
            "world", Requirement("legacy", "rock", "rock"), key, 5, token);
        Assert.Equal(legacy.RequestId, replay.RequestId);
        Assert.Single(await store.ListAuditAsync(null, 10, token));
    }

    [Mongo]
    public async Task MongoStore_PersistsAssetsRequestsReportsAuditAndRecoversAfterRestart()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=10000");
        var db = mongo.GetDatabase("roh_asset_architect_smoke_" + Guid.NewGuid().ToString("N")[..8]);
        var store = new MongoAssetArchitectStore(db);
        var clock = new ManualClock();
        var system = new AssetArchitectSystem(store, clock: clock);
        await system.InitializeAsync(token);
        Guid demon = Guid.NewGuid();
        Guid reviewer = Guid.NewGuid();
        AssetRequest created = await system.SubmitRequestAsync(demon,
            AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("mongo-rock", "rock", "rock"), "mongo-idempotency", 5, token);
        AssetRequest duplicate = await system.SubmitRequestAsync(demon,
            AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("mongo-rock", "rock", "rock"), "mongo-idempotency", 5, token);
        Assert.Equal(created.RequestId, duplicate.RequestId);
        Guid otherDemon = Guid.NewGuid();
        AssetRequest otherScoped = await system.SubmitRequestAsync(otherDemon,
            AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("mongo-rock-other", "rock", "rock"), "mongo-idempotency", 5, token);
        Assert.NotEqual(created.RequestId, otherScoped.RequestId);
        Assert.Equal(otherDemon, otherScoped.RequesterId);
        AssetRequest otherDuplicate = await system.SubmitRequestAsync(otherDemon,
            AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("mongo-rock-other", "rock", "rock"), "mongo-idempotency", 5, token);
        Assert.Equal(otherScoped.RequestId, otherDuplicate.RequestId);
        AssetRequest processed = await system.ProcessRequestAsync(created.RequestId, token);
        Assert.Equal(AssetRequestStatus.AwaitingReview, processed.Status);
        Assert.NotNull(processed.ResultAssetId);
        await system.ApproveRequestAsync(processed.RequestId, reviewer, "ok", token);

        // Insert an interrupted request directly to verify recovery on restart.
        AssetRequest interrupted = await system.SubmitRequestAsync(Guid.NewGuid(),
            AssetArchitectRequesterRole.TerritorialArchitect, "volcanic-region",
            Requirement("interrupted", "rock", "rock"), "interrupted-key", 5, token);
        await store.SaveRequestAsync(interrupted with { Status = AssetRequestStatus.Resolving }, token);

        var restarted = new AssetArchitectSystem(store, clock: clock);
        await restarted.InitializeAsync(token);
        AssetSearchHit? hit = restarted.SearchAssets(new AssetSearchQuery(
            Category: "rock", Biome: "volcanic", Race: "demon", Style: "obsidian-fortress")).FirstOrDefault();
        Assert.NotNull(hit);
        Assert.Equal(processed.ResultAssetId, hit!.Asset.AssetId);
        AssetRequest reloaded = (await restarted.GetRequestAsync(created.RequestId, token))!;
        Assert.Equal(AssetRequestStatus.Approved, reloaded.Status);
        Assert.NotNull(await restarted.GetValidationReportAsync(reloaded.ValidationReportId, null, null, token));
        Assert.Single(await restarted.ListAssetVersionsAsync(reloaded.ResultAssetId!, token));
        AssetRequest recovered = (await restarted.GetRequestAsync(interrupted.RequestId, token))!;
        Assert.Equal(AssetRequestStatus.Pending, recovered.Status);
        Assert.NotEmpty(await restarted.ListAuditAsync(null, 100, token));

        // Distribution Mongo store persistence.
        var distributionStore = new MongoAssetDistributionStore(db);
        AssetDescriptor asset = (await restarted.InspectAssetAsync(
            reloaded.ResultAssetId!, reloaded.ResultAssetVersion, token))!;
        AssetDistributionCatalog catalog = AssetDistributionCatalogBuilder.Build(
            [asset with { PublicationStatus = AssetPublicationStatus.Published }],
            "Windows64", "mongo-content", 1, 1, 5, clock.GetUtcNow().UtcDateTime);
        await distributionStore.SaveCatalogAsync("Windows64", catalog, token);
        AssetDistributionCatalog? storedCatalog = await distributionStore.GetLatestCatalogAsync("Windows64", token);
        Assert.NotNull(storedCatalog);
        Assert.Single(storedCatalog!.Bundles);
        var bundle = storedCatalog.Bundles[0];
        await distributionStore.SaveCacheEntryAsync("Windows64",
            new AssetDistributionCacheEntry(bundle.BundleId, bundle.BundleHash, bundle.AssetVersion, "cache/m", true), token);
        Assert.Single(await distributionStore.ListCacheEntriesAsync("Windows64", token));

        await mongo.DropDatabaseAsync(db.DatabaseNamespace.DatabaseName);
    }

    private sealed class FakeBlenderRunner(BlenderProcessResult result) : IBlenderProcessRunner
    {
        private readonly BlenderProcessResult _result = result;
        public Task<BlenderProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments,
            TimeSpan timeout, CancellationToken token) => Task.FromResult(_result);
    }

    private sealed class BlockingPendingListStore(IAssetArchitectStore inner) : IAssetArchitectStore
    {
        private readonly TaskCompletionSource<bool> _firstListEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _releaseFirstList = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _blockedPendingList;

        public Task WaitUntilFirstPendingListAsync() => _firstListEntered.Task;

        public void ReleaseFirstPendingList() => _releaseFirstList.TrySetResult(true);

        public Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token) => inner.SaveAssetAsync(asset, token);

        public Task<IReadOnlyList<AssetDescriptor>> ListLatestAssetsAsync(CancellationToken token) =>
            inner.ListLatestAssetsAsync(token);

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

        public async Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(
            AssetRequestStatus? status, int limit, CancellationToken token)
        {
            IReadOnlyList<AssetRequest> snapshot = await inner.ListRequestsAsync(status, limit, token);
            if (status == AssetRequestStatus.Pending &&
                Interlocked.Increment(ref _blockedPendingList) == 1)
            {
                _firstListEntered.TrySetResult(true);
                await _releaseFirstList.Task.WaitAsync(token);
            }
            return snapshot;
        }

        public Task SaveAuditAsync(AssetAuditRecord record, CancellationToken token) =>
            inner.SaveAuditAsync(record, token);

        public Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token) =>
            inner.ListAuditAsync(assetId, limit, token);
    }

    private sealed class BlockingFirstLookupStore(IAssetArchitectStore inner) : IAssetArchitectStore
    {
        private readonly TaskCompletionSource<bool> _firstLookupEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _releaseFirstLookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _countGate = new();
        private int _activeLookups;
        private int _maxConcurrentLookups;
        private int _lookupCount;

        public int MaxConcurrentLookups
        {
            get { lock (_countGate) return _maxConcurrentLookups; }
        }

        public Task WaitUntilFirstLookupAsync() => _firstLookupEntered.Task;

        public void ReleaseFirstLookup() => _releaseFirstLookup.TrySetResult(true);

        public async Task<AssetRequest?> FindRequestByIdempotencyKeyAsync(Guid requesterId, string key, CancellationToken token)
        {
            lock (_countGate)
            {
                _activeLookups++;
                if (_activeLookups > _maxConcurrentLookups) _maxConcurrentLookups = _activeLookups;
            }
            try
            {
                // Freeze the initial read while another instance can insert and process the request.
                var result = await inner.FindRequestByIdempotencyKeyAsync(requesterId, key, token);
                if (Interlocked.Increment(ref _lookupCount) == 1)
                {
                    _firstLookupEntered.TrySetResult(true);
                    await _releaseFirstLookup.Task.WaitAsync(token);
                }
                return result;
            }
            finally
            {
                lock (_countGate) _activeLookups--;
            }
        }

        public Task SaveAssetAsync(AssetDescriptor asset, CancellationToken token) => inner.SaveAssetAsync(asset, token);

        public Task<IReadOnlyList<AssetDescriptor>> ListLatestAssetsAsync(CancellationToken token) =>
            inner.ListLatestAssetsAsync(token);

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

        public Task<IReadOnlyList<AssetRequest>> ListRequestsAsync(
            AssetRequestStatus? status, int limit, CancellationToken token) =>
            inner.ListRequestsAsync(status, limit, token);

        public Task SaveAuditAsync(AssetAuditRecord record, CancellationToken token) =>
            inner.SaveAuditAsync(record, token);

        public Task<IReadOnlyList<AssetAuditRecord>> ListAuditAsync(string? assetId, int limit, CancellationToken token) =>
            inner.ListAuditAsync(assetId, limit, token);
    }

    private sealed class FakeExternalProvider(string id, bool requiresPaidAuthorization) : IExternalAssetProvider
    {
        public string ProviderId { get; } = id;
        public bool IsAuthorized => true;
        public bool RequiresPaidService { get; } = requiresPaidAuthorization;
        public int CallCount { get; private set; }
        public IReadOnlyList<string> Capabilities { get; } = ["rock"];
        public Task<ExternalGenerationResult> GenerateAsync(AssetGenerationPlan plan, CancellationToken token)
        {
            CallCount++;
            return Task.FromResult(new ExternalGenerationResult(false, null, null, null, "disabled"));
        }
    }
}
