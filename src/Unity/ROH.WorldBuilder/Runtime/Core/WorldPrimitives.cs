#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    public readonly struct WorldPoint2 : IEquatable<WorldPoint2>
    {
        public double X { get; }
        public double Z { get; }

        public WorldPoint2(double x, double z)
        {
            X = x;
            Z = z;
        }

        public bool Equals(WorldPoint2 other) => X.Equals(other.X) && Z.Equals(other.Z);
        public override bool Equals(object? obj) => obj is WorldPoint2 other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                return (X.GetHashCode() * 397) ^ Z.GetHashCode();
            }
        }
        public static bool operator ==(WorldPoint2 left, WorldPoint2 right) => left.Equals(right);
        public static bool operator !=(WorldPoint2 left, WorldPoint2 right) => !left.Equals(right);
        public override string ToString() => $"({X:0.###}, {Z:0.###})";
    }

    public readonly struct WorldChunkCoord : IEquatable<WorldChunkCoord>
    {
        public int X { get; }
        public int Z { get; }

        public WorldChunkCoord(int x, int z)
        {
            X = x;
            Z = z;
        }

        public bool Equals(WorldChunkCoord other) => X == other.X && Z == other.Z;
        public override bool Equals(object? obj) => obj is WorldChunkCoord other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                return (X * 397) ^ Z;
            }
        }
        public static bool operator ==(WorldChunkCoord left, WorldChunkCoord right) => left.Equals(right);
        public static bool operator !=(WorldChunkCoord left, WorldChunkCoord right) => !left.Equals(right);
        public override string ToString() => $"({X}, {Z})";
    }

    public enum WorldLandformType
    {
        Noise = 0,
        Island = 1,
        Atoll = 2,
        Archipelago = 3
    }

    public sealed class WorldBiomeParameters
    {
        public string Name { get; set; } = "Temperate";
        public float MinimumTemperature { get; set; }
        public float MaximumTemperature { get; set; } = 1f;
        public float MinimumMoisture { get; set; }
        public float MaximumMoisture { get; set; } = 1f;
        public float MinimumElevation { get; set; }
        public float MaximumElevation { get; set; } = 1f;
        public float MaximumSlope { get; set; } = 90f;
        public float VegetationDensity { get; set; } = 0.25f;
        public float CaveWeight { get; set; } = 0.35f;
    }

    public sealed class WorldSamplerProfile
    {
        public WorldLandformType Landform { get; set; } = WorldLandformType.Noise;
        public int Seed { get; set; } = 12345;
        public float ChunkSize { get; set; } = 512f;
        public int HeightmapResolution { get; set; } = 257;
        public float VerticalSize { get; set; } = 180f;
        public float BaseElevation { get; set; } = 15f;
        public float NoiseScale { get; set; } = 900f;
        public int NoiseOctaves { get; set; } = 5;
        public float Persistence { get; set; } = 0.48f;
        public float Lacunarity { get; set; } = 2f;
        public float MountainRidge { get; set; } = 0.35f;
        public float LandformDetail { get; set; } = 0.15f;
        public double IslandCenterX { get; set; }
        public double IslandCenterZ { get; set; }
        public float IslandRadius { get; set; } = 700f;
        public float ShorelineHeight { get; set; } = 0.12f;
        public float TemperatureBias { get; set; } = 0.5f;
        public float MoistureBias { get; set; } = 0.5f;
        public float WaterAmount { get; set; }
        public float CaveAmount { get; set; }
        public float VegetationDensity { get; set; } = 1f;
        public List<WorldBiomeParameters> Biomes { get; set; } = new List<WorldBiomeParameters>();

        public static readonly int[] SupportedHeightmapResolutions =
            { 33, 65, 129, 257, 513, 1025, 2049 };

        public void Validate()
        {
            if (Array.IndexOf(SupportedHeightmapResolutions, HeightmapResolution) < 0)
                throw new ArgumentException("Choose a supported heightmap resolution (33, 65, 129, 257, 513, 1025, or 2049).");
            if (ChunkSize <= 0f || VerticalSize <= 0f)
                throw new ArgumentException("Chunk size and vertical size must be positive.");
            if (BaseElevation < 0f || BaseElevation > VerticalSize)
                throw new ArgumentException("Base elevation must be between 0 and the profile's vertical size.");
            if (NoiseScale <= 0f || NoiseOctaves < 1 || Lacunarity < 1f)
                throw new ArgumentException("Noise scale, octave count, and lacunarity must be positive.");
        }
    }

    public sealed class WorldRiverSpec
    {
        public List<WorldPoint2> Points { get; set; } = new List<WorldPoint2>();
        public float Width { get; set; } = 12f;
        public float Depth { get; set; } = 3f;
    }

    public sealed class WorldLakeSpec
    {
        public WorldPoint2 Center { get; set; }
        public float Radius { get; set; } = 60f;
        public float Depth { get; set; } = 4f;
    }

    public sealed class WorldRoadSpec
    {
        public string Id { get; set; } = "road";
        public List<WorldPoint2> ControlPoints { get; set; } = new List<WorldPoint2>();
        public float Width { get; set; } = 6f;
        public float BlendWidth { get; set; } = 4f;
        public float MaxSlopeDegrees { get; set; } = 22f;
        public float FlattenStrength { get; set; } = 1f;
        public int SubdivisionsPerSegment { get; set; } = 6;
        public float CrownOffset { get; set; } = 0.05f;
    }

    public sealed class WorldBuildingPadSpec
    {
        public string Id { get; set; } = "pad";
        public WorldPoint2 Center { get; set; }
        public float WidthX { get; set; } = 16f;
        public float DepthZ { get; set; } = 16f;
        public float RotationDegrees { get; set; }
        public float BlendWidth { get; set; } = 6f;
        public float MaxSlopeDegrees { get; set; } = 28f;
        public bool HasExplicitHeight { get; set; }
        public float TargetElevation { get; set; }
    }
}
