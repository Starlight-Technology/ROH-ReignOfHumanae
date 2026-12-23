using System;
using System.Collections.Generic;
using UnityEngine;

namespace ROH.WorldBuilder
{
    public enum WorldBuilderPreset
    {
        MountainDesert,
        RiverForest,
        TropicalRainforest,
        Wetlands,
        Alpine,
        Tundra,
        Savanna,
        Volcanic,
        Canyon,
        Islands,
        Archipelago
    }

    public enum WorldLandform
    {
        Noise,
        Island,
        Atoll,
        Archipelago
    }

    [CreateAssetMenu(menuName = "ROH/World Builder/Profile", fileName = "WorldBuilderProfile")]
    public sealed class WorldBuilderProfile : ScriptableObject
    {
        public WorldBuilderPreset preset;
        public WorldLandform landform;
        [Min(0)] public int seed = 12345;
        [Min(1)] public float chunkSize = 512f;
        [Tooltip("Unity heightmap resolution. Use a supported value such as 257 or 513.")]
        public int heightmapResolution = 257;
        [Min(1f)] public float verticalSize = 180f;
        [Min(0f)] public float baseElevation = 15f;
        [Min(0.001f)] public float noiseScale = 900f;
        [Range(1, 8)] public int noiseOctaves = 5;
        [Range(0.1f, 0.9f)] public float persistence = 0.48f;
        [Min(1f)] public float lacunarity = 2f;
        [Range(0f, 1f)] public float mountainRidge = 0.35f;
        [Tooltip("Adds high-frequency relief detail; this is a shaping control, not a physical erosion simulation.")]
        [Range(0f, 1f)] public float landformDetail = 0.15f;
        [Tooltip("World-space XZ center used by island and atoll landforms.")]
        public Vector2 islandCenter;
        [Min(1f)] public float islandRadius = 700f;
        [Tooltip("Normalized height of the sea around islands and atolls.")]
        [Range(0f, 1f)] public float shorelineHeight = 0.12f;
        [Range(0f, 1f)] public float temperatureBias = 0.5f;
        [Range(0f, 1f)] public float moistureBias = 0.5f;
        [Range(0f, 1f)] public float waterAmount;
        [Range(0f, 1f)] public float caveAmount;
        [Min(0f)] public float vegetationDensity = 1f;
        public Material waterMaterial;
        [Tooltip("Unity Navigation agent type used to bake and validate paths.")]
        public int navMeshAgentTypeId;
        public List<WorldBiome> biomes = new();

        public static readonly int[] SupportedHeightmapResolutions =
            { 33, 65, 129, 257, 513, 1025, 2049 };
    }

    [Serializable]
    public sealed class WorldBiome
    {
        public string name = "Temperate";
        [Range(0f, 1f)] public float minimumTemperature;
        [Range(0f, 1f)] public float maximumTemperature = 1f;
        [Range(0f, 1f)] public float minimumMoisture;
        [Range(0f, 1f)] public float maximumMoisture = 1f;
        [Range(0f, 1f)] public float minimumElevation;
        [Range(0f, 1f)] public float maximumElevation = 1f;
        [Range(0f, 90f)] public float maximumSlope = 90f;
        public TerrainLayer terrainLayer;
        [Range(0f, 1f)] public float vegetationDensity = 0.25f;
        public List<GameObject> vegetationPrefabs = new();
        [Range(0f, 1f)] public float caveWeight = 0.35f;
        public Material caveMaterial;
    }

    [Serializable]
    public sealed class WorldPolyline
    {
        public List<Vector2> points = new();
        [Min(1f)] public float width = 12f;
        [Min(0.1f)] public float depth = 3f;
    }

    [Serializable]
    public sealed class WorldLake
    {
        public Vector2 center;
        [Min(4f)] public float radius = 60f;
        [Min(0.5f)] public float depth = 4f;
    }

    [Serializable]
    public sealed class WorldPolyline3D
    {
        public List<Vector3> points = new();
        [Min(0.5f)] public float radius = 4f;
        [Range(4, 24)] public int radialSegments = 10;
    }
}
