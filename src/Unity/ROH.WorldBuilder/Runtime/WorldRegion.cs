using System.Collections.Generic;
using UnityEngine;

namespace ROH.WorldBuilder
{
    public enum WorldRegionShape
    {
        Polygon,
        Box,
        Sphere,
        Cylinder
    }

    [CreateAssetMenu(menuName = "ROH/World Builder/Region", fileName = "WorldRegion")]
    public sealed class WorldRegion : ScriptableObject
    {
        [Tooltip("World-space origin of chunk coordinate (0, 0).")]
        public Vector3 origin;
        [Tooltip("First chunk coordinate to generate; expand this range to grow the world.")]
        public Vector2Int firstChunk;
        [Min(1)] public int chunksX = 2;
        [Min(1)] public int chunksZ = 2;
        public WorldBuilderProfile profile;
        [Min(0f)] public float generationStrength = 1f;
        [Tooltip("Blend inward from the region boundary to avoid a hard transition on existing terrain.")]
        [Min(0f)] public float blendWidth = 48f;
        [Tooltip("Optional world-space polygon used to select intersecting chunks. Empty means the full rectangular chunk range.")]
        public List<Vector2> inclusionPolygon = new();
        [Tooltip("Shape drawn in the Scene View. Sphere and Cylinder use a circular footprint on the terrain.")]
        public WorldRegionShape shape;
        [Tooltip("World-space XZ center of a box, sphere, or cylinder selection.")]
        public Vector2 shapeCenter;
        [Tooltip("World-space half-width and half-depth for Box; radius in X for Sphere and Cylinder.")]
        public Vector2 shapeSize = new Vector2(100f, 100f);
        [Tooltip("Optional hand-authored river centerlines in world XZ coordinates.")]
        public List<WorldPolyline> rivers = new();
        [Tooltip("Optional hand-authored lakes in world XZ coordinates.")]
        public List<WorldLake> lakes = new();
        [Tooltip("Optional hand-authored cave centerlines in world XYZ coordinates. Cave meshes are generated along them.")]
        public List<WorldPolyline3D> caveTunnels = new();
        [Tooltip("World-space NavMesh test origins. Each origin is tested against every destination.")]
        public List<Vector3> pathTestStarts = new();
        [Tooltip("World-space NavMesh test destinations.")]
        public List<Vector3> pathTestGoals = new();
        [Min(0.1f)] public float pathSnapDistance = 5f;
        public bool rebuildNavMeshAfterTerrainCompletion = true;
        [Tooltip("Optional hand-authored roads in world XZ coordinates.")]
        public List<WorldRoad> roads = new();
        [Tooltip("Optional building pads flattened and validated against slope, water and roads.")]
        public List<WorldBuildingPad> buildingPads = new();
        [Tooltip("Maximum chunks generated per incremental batch step.")]
        [Min(1)] public int chunksPerBatch = 1;
    }
}
