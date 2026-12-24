using ROH.WorldBuilder.Core;
using Xunit;

namespace ROH.Test.World;

public sealed class WorldBuilderCoreTests
{
    private static WorldSamplerProfile CreateProfile(int seed = 12345, WorldLandformType landform = WorldLandformType.Noise) => new()
    {
        Seed = seed,
        Landform = landform,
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
        IslandRadius = 320f,
        ShorelineHeight = 0.12f,
        TemperatureBias = 0.5f,
        MoistureBias = 0.5f
    };

    [Fact]
    public void SampleChunkHeightmap_IsDeterministicAndSeedSensitive()
    {
        var profileA = CreateProfile(seed: 42);
        var profileB = CreateProfile(seed: 42);
        var profileC = CreateProfile(seed: 99);

        var a = WorldSampler.SampleChunkHeightmap(profileA, 0, 0, -2, 3);
        var b = WorldSampler.SampleChunkHeightmap(profileB, 0, 0, -2, 3);
        var c = WorldSampler.SampleChunkHeightmap(profileC, 0, 0, -2, 3);

        for (int z = 0; z < profileA.HeightmapResolution; z++)
        for (int x = 0; x < profileA.HeightmapResolution; x++)
            Assert.Equal(a[z, x], b[z, x]);

        bool differs = false;
        for (int z = 0; z < profileA.HeightmapResolution && !differs; z++)
        for (int x = 0; x < profileA.HeightmapResolution && !differs; x++)
            if (Math.Abs(a[z, x] - c[z, x]) > 0.0001f) differs = true;

        Assert.True(differs);
    }

    [Fact]
    public void NeighboringChunks_IncludingNegativeCoords_ShareExactBorders()
    {
        var profile = CreateProfile(seed: 777);
        int last = profile.HeightmapResolution - 1;
        var road = WorldRoadPlanner.Bake(new WorldRoadSpec
        {
            Id = "border-road",
            Width = 10f,
            BlendWidth = 8f,
            ControlPoints = [new(-60, -10), new(0, 0), new(60, 12)]
        }, profile, 0);
        var river = new WorldRiverSpec
        {
            Width = 12f,
            Depth = 3f,
            Points = [new(-80, -30), new(80, 40)]
        };

        var bottomLeft = WorldSampler.SampleChunkHeightmap(profile, 0, 0, -1, -1, [river], null, [road]);
        var bottomRight = WorldSampler.SampleChunkHeightmap(profile, 0, 0, 0, -1, [river], null, [road]);
        var topLeft = WorldSampler.SampleChunkHeightmap(profile, 0, 0, -1, 0, [river], null, [road]);

        for (int i = 0; i <= last; i++)
        {
            Assert.Equal(bottomLeft[i, last], bottomRight[i, 0]);
            Assert.Equal(bottomLeft[last, i], topLeft[0, i]);
        }
    }

    [Theory]
    [InlineData(WorldLandformType.Noise)]
    [InlineData(WorldLandformType.Island)]
    [InlineData(WorldLandformType.Atoll)]
    [InlineData(WorldLandformType.Archipelago)]
    public void AllLandforms_ProduceBoundedFiniteElevations(WorldLandformType landform)
    {
        var profile = CreateProfile(seed: 123, landform: landform);
        var map = WorldSampler.SampleChunkHeightmap(profile, 0, 0, 0, 0);

        foreach (float value in map)
        {
            Assert.True(float.IsFinite(value));
            Assert.InRange(value, 0f, 1f);
        }
    }

    [Fact]
    public void IslandAndAtoll_LowerFarFromShoreAndAtCenterForAtoll()
    {
        var island = CreateProfile(landform: WorldLandformType.Island);
        float islandCenter = WorldSampler.EvaluateElevation(island, 0, 0);
        float islandOcean = WorldSampler.EvaluateElevation(island, 1500, 1500);
        Assert.True(islandCenter > islandOcean);

        var atoll = CreateProfile(landform: WorldLandformType.Atoll);
        float seaLevel = atoll.BaseElevation + atoll.ShorelineHeight * (atoll.VerticalSize - atoll.BaseElevation);
        float atollLagoon = WorldSampler.EvaluateElevation(atoll, 0, 0);
        Assert.Equal(seaLevel, atollLagoon, precision: 2);
    }

    [Fact]
    public void RoadPlanner_FlattensTerrainAndValidatesWalkability()
    {
        var profile = CreateProfile(seed: 2026);
        var flatProfile = CreateProfile(seed: 2026);
        flatProfile.NoiseScale = 10000f;
        flatProfile.MountainRidge = 0f;
        flatProfile.LandformDetail = 0f;

        var walkableSpec = new WorldRoadSpec
        {
            Id = "trade-road",
            Width = 8f,
            BlendWidth = 6f,
            MaxSlopeDegrees = 30f,
            FlattenStrength = 1f,
            SubdivisionsPerSegment = 6,
            ControlPoints = [new(-40, 20), new(0, 25), new(40, 30)]
        };

        var road = WorldRoadPlanner.Bake(walkableSpec, flatProfile, 0);
        Assert.True(road.IsWalkable);
        Assert.True(road.TotalLength > 75.0);
        Assert.True(road.IntersectsBounds(-256, 0, 0, 256));
        Assert.True(road.IntersectsBounds(0, 0, 256, 256));

        float roadWeightOnCenter = WorldRoadPlanner.EvaluateRoadWeight([road], 0, 25);
        float roadWeightFar = WorldRoadPlanner.EvaluateRoadWeight([road], 0, 120);
        Assert.True(roadWeightOnCenter > 0.9f);
        Assert.Equal(0f, roadWeightFar);

        var impossibleSpec = new WorldRoadSpec
        {
            Id = "cliff-path",
            Width = 4f,
            BlendWidth = 2f,
            MaxSlopeDegrees = 0.01f,
            ControlPoints = [new(0, 0), new(100, 100)]
        };
        var steepRoad = WorldRoadPlanner.Bake(impossibleSpec, profile, 0);
        Assert.False(steepRoad.IsWalkable);
    }

    [Fact]
    public void BuildingPadPlanner_FlattensValidPadAndRejectsConflicts()
    {
        var profile = CreateProfile(seed: 555);
        profile.NoiseScale = 8000f;
        profile.MountainRidge = 0f;
        profile.LandformDetail = 0f;

        var road = WorldRoadPlanner.Bake(new WorldRoadSpec
        {
            Id = "main",
            Width = 8f,
            BlendWidth = 4f,
            ControlPoints = [new(-80, 0), new(80, 0)]
        }, profile, 0);

        var lake = new WorldLakeSpec { Center = new(120, 120), Radius = 30f, Depth = 5f };

        var pads = WorldBuildingPadPlanner.ResolveAll(
        [
            new WorldBuildingPadSpec { Id = "house-ok", Center = new(20, 40), WidthX = 16, DepthZ = 14, BlendWidth = 6, MaxSlopeDegrees = 30, HasExplicitHeight = true, TargetElevation = 90f },
            new WorldBuildingPadSpec { Id = "house-overlap-pad", Center = new(24, 42), WidthX = 16, DepthZ = 14, BlendWidth = 6, MaxSlopeDegrees = 30 },
            new WorldBuildingPadSpec { Id = "house-overlap-road", Center = new(10, 2), WidthX = 12, DepthZ = 12, BlendWidth = 4, MaxSlopeDegrees = 30 },
            new WorldBuildingPadSpec { Id = "house-overlap-water", Center = new(120, 120), WidthX = 12, DepthZ = 12, BlendWidth = 4, MaxSlopeDegrees = 30 },
            new WorldBuildingPadSpec { Id = "house-bad-dim", Center = new(-40, 40), WidthX = 0, DepthZ = 12 },
            new WorldBuildingPadSpec { Id = "house-steep", Center = new(-60, 60), WidthX = 20, DepthZ = 20, MaxSlopeDegrees = 0.001f }
        ], profile, null, [lake], [road]);

        Assert.Equal(PadValidationStatus.Valid, pads[0].Status);
        Assert.Equal(PadValidationStatus.OverlapsPad, pads[1].Status);
        Assert.Equal(PadValidationStatus.OverlapsRoad, pads[2].Status);
        Assert.Equal(PadValidationStatus.OverlapsWater, pads[3].Status);
        Assert.Equal(PadValidationStatus.InvalidDimensions, pads[4].Status);
        Assert.Equal(PadValidationStatus.TooSteep, pads[5].Status);

        float inside = WorldSampler.EvaluateShapedElevation(profile, 20, 40, null, [lake], [road], pads);
        Assert.Equal(90f, inside, precision: 2);
    }

    [Fact]
    public void IncrementalChunkQueue_BatchesDeterministicallyWithoutDuplicatesAndPreviews()
    {
        var profile = CreateProfile(seed: 314);
        var queue = IncrementalChunkQueue.ForRectangle(-1, -1, 3, 3, focusChunk: new WorldChunkCoord(0, 0));

        Assert.Equal(9, queue.TotalCount);
        var visited = new List<WorldChunkCoord>();
        while (!queue.IsComplete)
            visited.AddRange(queue.DequeueBatch(2));

        Assert.Equal(9, visited.Count);
        Assert.Equal(9, visited.Distinct().Count());
        Assert.Equal(new WorldChunkCoord(0, 0), visited[0]);

        queue.Reset();
        Assert.Equal(9, queue.RemainingCount);

        var road = WorldRoadPlanner.Bake(new WorldRoadSpec
        {
            Id = "preview-road",
            Width = 6f,
            MaxSlopeDegrees = 0.01f,
            ControlPoints = [new(-100, -100), new(100, 100)]
        }, profile, 0);
        var preview = IncrementalChunkQueue.BuildPreview(profile, 0, 0, queue.AllChunks, [road], []);

        Assert.Equal(9, preview.TotalChunks);
        Assert.Equal(1, preview.TotalRoads);
        Assert.Equal(1, preview.UnwalkableRoadCount);
        Assert.Single(preview.Warnings);
        Assert.True(preview.MaxElevation >= preview.MinElevation);
    }
}
