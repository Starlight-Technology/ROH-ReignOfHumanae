using System.Diagnostics;
using ROH.Service.World.Building;
using ROH.StandardModels.World;
using ROH.WorldBuilder.Core;
using Xunit;
using Xunit.Abstractions;

namespace ROH.Test.World;

public sealed class ScaleAndRecoveryTests
{
    private sealed class StepClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => Now = Now.Add(delta);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private readonly ITestOutputHelper _output;

    public ScaleAndRecoveryTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static WorldSamplerProfile CreateProfile(int seed = 424242) => new()
    {
        Seed = seed,
        Landform = WorldLandformType.Noise,
        ChunkSize = 256f,
        HeightmapResolution = 33,
        VerticalSize = 180f,
        BaseElevation = 15f,
        NoiseScale = 600f,
        NoiseOctaves = 5,
        Persistence = 0.48f,
        Lacunarity = 2f,
        MountainRidge = 0.35f,
        LandformDetail = 0.15f,
        IslandCenterX = 0,
        IslandCenterZ = 0,
        IslandRadius = 700f,
        ShorelineHeight = 0.12f,
        TemperatureBias = 0.5f,
        MoistureBias = 0.5f
    };

    [Fact]
    public void RegionPreview_BenchmarkScalesAcrossRepresentativeRegions()
    {
        var profile = CreateProfile();
        var road = WorldRoadPlanner.Bake(new WorldRoadSpec
        {
            Id = "benchmark-road",
            Width = 10f,
            BlendWidth = 6f,
            MaxSlopeDegrees = 45f,
            ControlPoints = [new(-700, -200), new(0, 0), new(700, 220)]
        }, profile, 0);
        var pads = WorldBuildingPadPlanner.ResolveAll(
        [
            new WorldBuildingPadSpec { Id = "pad-a", Center = new(-120, 40), WidthX = 16, DepthZ = 16, BlendWidth = 6 },
            new WorldBuildingPadSpec { Id = "pad-b", Center = new(120, -40), WidthX = 16, DepthZ = 16, BlendWidth = 6 },
            new WorldBuildingPadSpec { Id = "pad-c", Center = new(320, 180), WidthX = 20, DepthZ = 16, BlendWidth = 6 }
        ], profile, null, null, [road]);

        foreach (int size in new[] { 4, 12, 20 })
        {
            var queue = IncrementalChunkQueue.ForRectangle(-size / 2, -size / 2, size, size,
                focusChunk: new WorldChunkCoord(0, 0));
            var stopwatch = Stopwatch.StartNew();
            var preview = IncrementalChunkQueue.BuildPreview(profile, 0, 0, queue.AllChunks, [road], pads);
            stopwatch.Stop();

            Assert.Equal(size * size, preview.TotalChunks);
            Assert.True(preview.MinElevation <= preview.MaxElevation);
            Assert.All(preview.Chunks, chunk =>
            {
                Assert.True(float.IsFinite(chunk.MinElevation));
                Assert.True(float.IsFinite(chunk.MaxElevation));
            });
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15),
                $"Region {size}x{size} preview exceeded 15s smoke budget: {stopwatch.Elapsed}.");

            double chunksPerSecond = preview.TotalChunks / Math.Max(0.0001, stopwatch.Elapsed.TotalSeconds);
            _output.WriteLine(
                $"region {size}x{size}: {preview.TotalChunks} chunks in {stopwatch.Elapsed.TotalMilliseconds:0.0} ms " +
                $"({chunksPerSecond:0} chunks/s), roads={preview.TotalRoads}, pads={preview.ValidPadCount}");

            if (size == 12)
            {
                var repeat = IncrementalChunkQueue.BuildPreview(profile, 0, 0, queue.AllChunks, [road], pads);
                Assert.Equal(preview.MinElevation, repeat.MinElevation);
                Assert.Equal(preview.MaxElevation, repeat.MaxElevation);
                Assert.Equal(preview.ValidPadCount, repeat.ValidPadCount);
                Assert.Equal(preview.RejectedPadCount, repeat.RejectedPadCount);
            }
        }
    }

    [Fact]
    public async Task BuildingBatch_LoadTestPlacesManyStructuresWithinRateAndQuota()
    {
        var clock = new StepClock();
        var manifest = new WorldManifest("roh-load", 1, 1, 42, 256, 1);
        var store = new InMemoryBuildingStore();
        var pipeline = new BuildingPipeline(store, manifest, BuildingCatalog.CreateDevelopmentDefault(1),
            (_, _) => 0f, clock);
        var owner = Guid.NewGuid();
        await store.SaveClaimAsync(new LandClaim(
            "load-claim", manifest.WorldId, manifest.BaseVersion,
            owner, BuildingActorRole.NpcArchitect, 0, 0, 256, 256, true, 64, []), CancellationToken.None);
        await store.SetBalanceAsync(owner, manifest.WorldId, "stone", 64 * 5, CancellationToken.None);

        var actor = new BuildingActor(owner, manifest.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);
        var commands = new List<BuildingCommand>(64);
        var stopwatch = Stopwatch.StartNew();
        for (int i = 0; i < 64; i++)
        {
            if (i % 16 == 0) clock.Advance(TimeSpan.FromSeconds(2));
            int x = 20 + (i % 8) * 24;
            int z = 20 + (i / 8) * 24;
            var cmd = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, i,
                "brazier_obsidian", null, 0, 0, x, 0, z, 0);
            commands.Add(cmd);
            var receipt = await pipeline.ExecuteAsync(actor, cmd, CancellationToken.None);
            Assert.True(receipt.Status == BuildingStatus.Applied,
                $"Placement {i} failed: {receipt.Status} ({receipt.Reason}).");
        }
        stopwatch.Stop();

        var placed = await store.ListChunkStructuresAsync(manifest.WorldId, manifest.BaseVersion, 0, 0, false, CancellationToken.None);
        Assert.Equal(64, placed.Count);
        Assert.Equal(0, await store.GetBalanceAsync(owner, manifest.WorldId, "stone", CancellationToken.None));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15),
            $"Building batch exceeded 15s smoke budget: {stopwatch.Elapsed}.");

        clock.Advance(TimeSpan.FromSeconds(2));
        var replay = await pipeline.ExecuteAsync(actor, commands[^1], CancellationToken.None);
        Assert.Equal(BuildingStatus.Replayed, replay.Status);
        var afterReplay = await store.ListChunkStructuresAsync(manifest.WorldId, manifest.BaseVersion, 0, 0, false, CancellationToken.None);
        Assert.Equal(64, afterReplay.Count);
        _output.WriteLine($"64 placements in {stopwatch.Elapsed.TotalMilliseconds:0.0} ms ({64 / stopwatch.Elapsed.TotalSeconds:0}/s)");
    }

    [Fact]
    public async Task FarCoordinates_KeepSamplingBuildingsAndManifestChunkMappingExact()
    {
        var profile = CreateProfile(seed: 777);
        double farX = 12_500_000.25;
        double farZ = -18_750_000.75;
        float elevation = WorldSampler.EvaluateElevation(profile, farX, farZ);
        Assert.True(float.IsFinite(elevation));
        Assert.True(elevation >= 0f);
        Assert.Equal(elevation, WorldSampler.EvaluateElevation(profile, farX, farZ));

        var map = WorldSampler.SampleChunkHeightmap(profile, 0, 0, 123456, -654321);
        foreach (float value in map)
        {
            Assert.True(float.IsFinite(value));
            Assert.InRange(value, 0f, 1f);
        }

        var road = WorldRoadPlanner.Bake(new WorldRoadSpec
        {
            Id = "far-road",
            Width = 8f,
            BlendWidth = 6f,
            MaxSlopeDegrees = 89f,
            ControlPoints = [new(farX - 80, farZ - 40), new(farX, farZ), new(farX + 80, farZ + 40)]
        }, profile, 0);
        Assert.True(double.IsFinite(road.MinX) && double.IsFinite(road.MaxX));
        Assert.True(double.IsFinite(road.MinZ) && double.IsFinite(road.MaxZ));
        Assert.True(double.IsFinite(road.TotalLength));
        Assert.True(road.IntersectsBounds(farX - 1, farZ - 1, farX + 1, farZ + 1));

        var manifest = new WorldManifest("roh-far", 1, 1, 42, 256, 1);
        Assert.Equal((int.MaxValue, int.MinValue),
            manifest.GetChunk((double)int.MaxValue * manifest.ChunkSizeMeters,
                (double)int.MinValue * manifest.ChunkSizeMeters));

        var store = new InMemoryBuildingStore();
        var pipeline = new BuildingPipeline(store, manifest, BuildingCatalog.CreateDevelopmentDefault(1),
            (_, _) => 0f);
        int chunkX = 8_000_000;
        int chunkZ = -8_000_000;
        double baseX = (double)chunkX * manifest.ChunkSizeMeters;
        double baseZ = (double)chunkZ * manifest.ChunkSizeMeters;
        Assert.Equal((chunkX, chunkZ), manifest.GetChunk(baseX + 20, baseZ + 20));

        var owner = Guid.NewGuid();
        await store.SaveClaimAsync(new LandClaim(
            "far-claim", manifest.WorldId, manifest.BaseVersion,
            owner, BuildingActorRole.Player, baseX, baseZ, baseX + 80, baseZ + 80, true, 10, []),
            CancellationToken.None);
        await store.SetBalanceAsync(owner, manifest.WorldId, "wood", 100, CancellationToken.None);
        await store.SetBalanceAsync(owner, manifest.WorldId, "stone", 100, CancellationToken.None);

        var actor = new BuildingActor(owner, manifest.WorldId, BuildingActorRole.Player,
            baseX + 20, 0, baseZ + 20);
        var receipt = await pipeline.ExecuteAsync(actor,
            new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "house_basic", null,
                chunkX, chunkZ, 20, 0, 20, 0), CancellationToken.None);
        Assert.Equal(BuildingStatus.Applied, receipt.Status);
        var structure = await store.GetStructureAsync(receipt.StructureId!, CancellationToken.None);
        Assert.NotNull(structure);
        Assert.Equal(chunkX, structure!.ChunkX);
        Assert.Equal(chunkZ, structure.ChunkZ);
        Assert.Equal(20, structure.LocalX);
        Assert.Equal(20, structure.LocalZ);
    }
}
