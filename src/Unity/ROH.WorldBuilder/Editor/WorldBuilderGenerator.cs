using System;
using System.Collections.Generic;
using ROH.WorldBuilder.Core;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

namespace ROH.WorldBuilder.Editor
{
    public sealed class IncrementalGenerationSession
    {
        private readonly WorldRegion _region;
        private readonly WorldBuilderProfile _profile;
        private readonly WorldSamplerProfile _samplerProfile;
        private readonly IncrementalChunkQueue _queue;
        private readonly List<WorldPolyline3D> _caves;
        private readonly List<WorldPolyline> _rivers;
        private readonly List<WorldLake> _lakes;
        private readonly List<WorldRiverSpec> _riverSpecs;
        private readonly List<WorldLakeSpec> _lakeSpecs;
        private readonly List<BakedRoadPath> _roads;
        private readonly List<ResolvedBuildingPad> _pads;
        private readonly string _generationFolder;
        private readonly GameObject _root;
        private readonly List<Terrain> _terrains = new();
        private bool _finalized;
        private bool _cancelled;

        public int BatchSize { get; }
        public int CompletedChunks => _queue.CompletedCount;
        public int TotalChunks => _queue.TotalCount;
        public bool IsComplete => _queue.IsComplete;
        public bool IsFinalized => _finalized;
        public string GenerationFolder => _generationFolder;
        public GameObject Root => _root;
        public IReadOnlyList<BakedRoadPath> Roads => _roads;
        public IReadOnlyList<ResolvedBuildingPad> BuildingPads => _pads;

        internal IncrementalGenerationSession(
            WorldRegion region,
            WorldBuilderProfile profile,
            WorldSamplerProfile samplerProfile,
            IncrementalChunkQueue queue,
            List<WorldPolyline3D> caves,
            List<WorldPolyline> rivers,
            List<WorldLake> lakes,
            List<WorldRiverSpec> riverSpecs,
            List<WorldLakeSpec> lakeSpecs,
            List<BakedRoadPath> roads,
            List<ResolvedBuildingPad> pads,
            string generationFolder,
            GameObject root,
            int batchSize)
        {
            _region = region;
            _profile = profile;
            _samplerProfile = samplerProfile;
            _queue = queue;
            _caves = caves;
            _rivers = rivers;
            _lakes = lakes;
            _riverSpecs = riverSpecs;
            _lakeSpecs = lakeSpecs;
            _roads = roads;
            _pads = pads;
            _generationFolder = generationFolder;
            _root = root;
            BatchSize = Math.Max(1, batchSize);
        }

        public int GenerateNextBatch()
        {
            if (_cancelled) throw new InvalidOperationException("Generation session was cancelled.");
            if (_finalized) throw new InvalidOperationException("Generation session is already finalized.");
            IReadOnlyList<WorldChunkCoord> batch = _queue.DequeueBatch(BatchSize);
            if (batch.Count == 0) return 0;

            try
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    WorldChunkCoord coord = batch[i];
                    TerrainData data = WorldBuilderGenerator.CreateTerrainDataInternal(
                        _region, _samplerProfile, coord.X, coord.Z,
                        _caves, _riverSpecs, _lakeSpecs, _roads, _pads, _generationFolder);
                    GameObject terrainObject = Terrain.CreateTerrainGameObject(data);
                    Undo.RegisterCreatedObjectUndo(terrainObject, "Create generated terrain chunk");
                    terrainObject.name = $"Terrain_{coord.X}_{coord.Z}";
                    terrainObject.transform.SetParent(_root.transform, true);
                    terrainObject.transform.position = new Vector3(
                        _region.origin.x + coord.X * _profile.chunkSize,
                        _region.origin.y,
                        _region.origin.z + coord.Z * _profile.chunkSize);
                    Terrain terrain = terrainObject.GetComponent<Terrain>();
                    terrain.drawInstanced = true;
                    _terrains.Add(terrain);
                }

                WorldBuilderGenerator.ConnectNeighbors(_terrains);
                return batch.Count;
            }
            catch
            {
                Cancel();
                throw;
            }
        }

        public GameObject FinalizeGeneration()
        {
            if (_cancelled) throw new InvalidOperationException("Generation session was cancelled.");
            if (_finalized) return _root;

            try
            {
                WorldBuilderGenerator.ConnectNeighbors(_terrains);
                WorldBuilderGenerator.CreateRiverMeshes(_region, _rivers, _lakes, _root.transform, _terrains, _generationFolder);
                WorldBuilderGenerator.CreateOceanSurface(_region, _profile, _root.transform, _terrains, _generationFolder);
                WorldBuilderGenerator.CreateRoadMeshes(_region, _roads, _root.transform, _generationFolder);
                WorldBuilderGenerator.CreateBuildingPadMarkers(_region, _pads, _root.transform);
                WorldBuilderGenerator.CreateCaveMeshes(_caves, _root.transform, _generationFolder, WorldBuilderGenerator.GetCaveMaterial(_profile));

                var surface = Undo.AddComponent<NavMeshSurface>(_root);
                surface.agentTypeID = _profile.navMeshAgentTypeId;
                surface.collectObjects = CollectObjects.Children;
                surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
                surface.BuildNavMesh();

                EditorSceneManager.MarkSceneDirty(_root.scene);
                Selection.activeGameObject = _root;
                _finalized = true;
                return _root;
            }
            catch
            {
                Cancel();
                throw;
            }
        }

        public void Cancel()
        {
            if (_cancelled) return;
            _cancelled = true;
            if (_root != null)
                Undo.DestroyObjectImmediate(_root);
        }
    }

    public static class WorldBuilderGenerator
    {
        const string OutputFolder = "Assets/ROHWorldBuilderGenerated";

        public static RegionPreviewSummary PreviewRegion(WorldRegion region)
        {
            if (region == null || region.profile == null)
                throw new ArgumentException("Select a region and assign a world profile.");
            ValidateRegion(region);
            ValidateProfile(region.profile);

            WorldSamplerProfile sampler = region.profile.ToSamplerProfile();
            List<WorldLake> lakes;
            List<WorldPolyline> rivers = BuildRiverNetwork(region, region.profile, out lakes);
            List<WorldRiverSpec> riverSpecs = ToRiverSpecs(rivers);
            List<WorldLakeSpec> lakeSpecs = ToLakeSpecs(lakes);
            List<BakedRoadPath> roads = WorldRoadPlanner.BakeAll(ToRoadSpecs(region.roads), sampler, region.origin.y, riverSpecs, lakeSpecs);
            List<ResolvedBuildingPad> pads = WorldBuildingPadPlanner.ResolveAll(ToPadSpecs(region.buildingPads), sampler, riverSpecs, lakeSpecs, roads);

            IncrementalChunkQueue queue = IncrementalChunkQueue.ForRectangle(
                region.firstChunk.x, region.firstChunk.y, region.chunksX, region.chunksZ,
                coord => ChunkIntersectsPolygon(region, coord.X, coord.Z, region.profile.chunkSize));
            return IncrementalChunkQueue.BuildPreview(sampler, region.origin.x, region.origin.z, queue.AllChunks, roads, pads);
        }

        public static IncrementalGenerationSession StartIncremental(
            WorldRegion region,
            int batchSize = 1,
            Vector2Int? focusChunk = null)
        {
            if (region == null || region.profile == null)
                throw new ArgumentException("Select a region and assign a world profile.");

            WorldBuilderProfile profile = region.profile;
            ValidateRegion(region);
            ValidateProfile(profile);
            EnsureFolder(OutputFolder);
            string regionFolder = OutputFolder + "/" + Sanitize(region.name);
            EnsureFolder(regionFolder);

            string id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            string generationFolder = regionFolder + "/Generation-" + id;
            EnsureFolder(generationFolder);

            var root = new GameObject(region.name + " Generation " + id);
            Undo.RegisterCreatedObjectUndo(root, "Generate ROH World Region");
            var marker = Undo.AddComponent<GeneratedWorldMarker>(root);
            marker.region = region;
            marker.generationId = id;
            marker.generatedChunkRoot = true;

            foreach (GeneratedWorldMarker oldMarker in UnityEngine.Object.FindObjectsByType<GeneratedWorldMarker>())
                if (oldMarker != marker && oldMarker.generatedChunkRoot && oldMarker.region == region)
                    Undo.DestroyObjectImmediate(oldMarker.gameObject);

            WorldSamplerProfile sampler = profile.ToSamplerProfile();
            List<WorldPolyline3D> caves = BuildCaveNetwork(region, profile);
            List<WorldLake> lakes;
            List<WorldPolyline> rivers = BuildRiverNetwork(region, profile, out lakes);
            List<WorldRiverSpec> riverSpecs = ToRiverSpecs(rivers);
            List<WorldLakeSpec> lakeSpecs = ToLakeSpecs(lakes);
            List<BakedRoadPath> roads = WorldRoadPlanner.BakeAll(ToRoadSpecs(region.roads), sampler, region.origin.y, riverSpecs, lakeSpecs);
            List<ResolvedBuildingPad> pads = WorldBuildingPadPlanner.ResolveAll(ToPadSpecs(region.buildingPads), sampler, riverSpecs, lakeSpecs, roads);

            WorldChunkCoord? focus = focusChunk.HasValue ? new WorldChunkCoord(focusChunk.Value.x, focusChunk.Value.y) : (WorldChunkCoord?)null;
            IncrementalChunkQueue queue = IncrementalChunkQueue.ForRectangle(
                region.firstChunk.x, region.firstChunk.y, region.chunksX, region.chunksZ,
                coord => ChunkIntersectsPolygon(region, coord.X, coord.Z, profile.chunkSize),
                focus);

            return new IncrementalGenerationSession(
                region, profile, sampler, queue, caves, rivers, lakes,
                riverSpecs, lakeSpecs, roads, pads, generationFolder, root, batchSize);
        }

        public static GameObject Generate(WorldRegion region)
        {
            if (region == null || region.profile == null)
                throw new ArgumentException("Select a region and assign a world profile.");
            int total = Math.Max(1, region.chunksX * region.chunksZ);
            IncrementalGenerationSession session = StartIncremental(region, total);
            while (!session.IsComplete)
                session.GenerateNextBatch();
            return session.FinalizeGeneration();
        }

        public static GameObject ApplyToExistingTerrains(WorldRegion region, Terrain[] targets)
        {
            if (region == null || region.profile == null) throw new ArgumentException("Select a region and assign a world profile.");
            if (targets == null || targets.Length == 0) throw new ArgumentException("Select at least one existing Terrain.");
            ValidateRegion(region);
            ValidateProfile(region.profile);
            EnsureFolder(OutputFolder);
            string regionFolder = OutputFolder + "/" + Sanitize(region.name);
            EnsureFolder(regionFolder);
            string id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            string generationFolder = regionFolder + "/Overlay-" + id;
            EnsureFolder(generationFolder);

            var root = new GameObject(region.name + " Terrain Completion " + id);
            Undo.RegisterCreatedObjectUndo(root, "Apply ROH World Profile to Terrain");
            var marker = Undo.AddComponent<GeneratedWorldMarker>(root);
            marker.region = region;
            marker.generationId = id;
            marker.overlayRoot = true;

            List<WorldPolyline3D> caves = BuildCaveNetwork(region, region.profile);
            List<WorldLake> lakes;
            List<WorldPolyline> rivers = BuildRiverNetwork(region, region.profile, out lakes);
            var validTargets = new List<Terrain>();
            try
            {
                foreach (Terrain terrain in targets)
                {
                    if (terrain == null || terrain.terrainData == null) continue;
                    GeneratedWorldMarker terrainMarker = terrain.GetComponent<GeneratedWorldMarker>();
                    TerrainData sourceData = terrainMarker != null && terrainMarker.region == region && terrainMarker.originalTerrainData != null
                        ? terrainMarker.originalTerrainData
                        : terrain.terrainData;
                    TerrainData copy = UnityEngine.Object.Instantiate(sourceData);
                    copy.name = sourceData.name + "_ROH_" + id;
                    string path = AssetDatabase.GenerateUniqueAssetPath(generationFolder + "/" + Sanitize(copy.name) + ".asset");
                    AssetDatabase.CreateAsset(copy, path);

                    Vector3 position = terrain.transform.position;
                    float[,] heights = copy.GetHeights(0, 0, copy.heightmapResolution, copy.heightmapResolution);
                    for (int z = 0; z < copy.heightmapResolution; z++)
                    for (int x = 0; x < copy.heightmapResolution; x++)
                    {
                        double worldX = position.x + (double)x / (copy.heightmapResolution - 1) * copy.size.x;
                        double worldZ = position.z + (double)z / (copy.heightmapResolution - 1) * copy.size.z;
                        float weight = RegionWeight(region, (float)worldX, (float)worldZ) * region.generationStrength;
                        if (weight <= 0f) continue;
                        float worldHeight = region.origin.y + EvaluateElevation(region.profile, worldX, worldZ);
                        worldHeight = CarveRivers(rivers, worldX, worldZ, worldHeight - region.origin.y);
                        worldHeight = CarveLakes(lakes, worldX, worldZ, worldHeight) + region.origin.y;
                        float generated = Mathf.Clamp01((worldHeight - position.y) / copy.size.y);
                        heights[z, x] = Mathf.Lerp(heights[z, x], generated, Mathf.Clamp01(weight));
                    }
                    copy.SetHeights(0, 0, heights);
                    ApplyBiomeLayersMasked(copy, region, heights, position);
                    AddBiomeTrees(copy, region, heights, position);
                    ApplyCaveEntrances(copy, region, caves, position.x, position.z);

                    Undo.RecordObject(terrain, "Assign generated Terrain data");
                    terrain.terrainData = copy;
                    if (terrainMarker == null) terrainMarker = Undo.AddComponent<GeneratedWorldMarker>(terrain.gameObject);
                    Undo.RecordObject(terrainMarker, "Track generated Terrain source");
                    terrainMarker.region = region;
                    terrainMarker.generationId = id;
                    terrainMarker.originalTerrainData = sourceData;
                    EditorUtility.SetDirty(terrainMarker);
                    TerrainCollider collider = terrain.GetComponent<TerrainCollider>();
                    if (collider != null)
                    {
                        Undo.RecordObject(collider, "Assign generated Terrain collider data");
                        collider.terrainData = copy;
                    }
                    validTargets.Add(terrain);
                }

                var targetSet = new HashSet<Terrain>(validTargets);
                foreach (GeneratedWorldMarker oldMarker in UnityEngine.Object.FindObjectsByType<GeneratedWorldMarker>())
                {
                    if (oldMarker == marker || !oldMarker.overlayRoot) continue;
                    bool overlaps = oldMarker.region == region;
                    foreach (Terrain oldTarget in oldMarker.overlayTerrains)
                        if (targetSet.Contains(oldTarget)) { overlaps = true; break; }
                    if (overlaps) Undo.DestroyObjectImmediate(oldMarker.gameObject);
                }
                marker.overlayTerrains.AddRange(validTargets);

                CreateRiverMeshes(region, rivers, lakes, root.transform, validTargets, generationFolder);
                CreateOceanSurface(region, region.profile, root.transform, validTargets, generationFolder);
                CreateCaveMeshes(caves, root.transform, generationFolder, GetCaveMaterial(region.profile));
                if (region.rebuildNavMeshAfterTerrainCompletion)
                {
                    var surface = Undo.AddComponent<NavMeshSurface>(root);
                    surface.agentTypeID = region.profile.navMeshAgentTypeId;
                    surface.collectObjects = CollectObjects.All;
                    surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
                    surface.BuildNavMesh();
                }
                foreach (Terrain terrain in validTargets) EditorUtility.SetDirty(terrain);
                if (validTargets.Count > 0) EditorSceneManager.MarkSceneDirty(validTargets[0].gameObject.scene);
                Selection.activeGameObject = root;
                return root;
            }
            catch
            {
                Undo.DestroyObjectImmediate(root);
                throw;
            }
        }

        static void ApplyBiomeLayersMasked(TerrainData data, WorldRegion region, float[,] heights, Vector3 terrainPosition)
        {
            WorldBuilderProfile profile = region.profile;
            List<WorldBiome> biomes = GetUsableBiomes(profile);
            if (biomes.Count == 0) return;
            TerrainLayer[] oldLayers = data.terrainLayers ?? Array.Empty<TerrainLayer>();
            float[,,] oldMaps = oldLayers.Length == 0
                ? new float[data.alphamapHeight, data.alphamapWidth, 0]
                : data.GetAlphamaps(0, 0, data.alphamapWidth, data.alphamapHeight);
            var layers = new List<TerrainLayer>(oldLayers);
            foreach (WorldBiome biome in biomes)
                if (biome.terrainLayer != null && !layers.Contains(biome.terrainLayer)) layers.Add(biome.terrainLayer);
            if (layers.Count > 16) throw new InvalidOperationException("Terrain layer count exceeds the supported overlay limit of 16.");
            data.terrainLayers = layers.ToArray();

            int width = data.alphamapWidth, height = data.alphamapHeight;
            var maps = new float[height, width, layers.Count];
            for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                for (int layer = 0; layer < oldLayers.Length; layer++) maps[z, x, layer] = oldMaps[z, x, layer];
                float nx = (float)x / Mathf.Max(1, width - 1), nz = (float)z / Mathf.Max(1, height - 1);
                float weight = RegionWeight(region, terrainPosition.x + nx * data.size.x, terrainPosition.z + nz * data.size.z) * region.generationStrength;
                if (weight <= 0f) continue;
                float elevation = SampleHeight(heights, nx, nz) * data.size.y;
                double worldX = terrainPosition.x + nx * data.size.x, worldZ = terrainPosition.z + nz * data.size.z;
                float temperature = Mathf.Clamp01(profile.temperatureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 3.7f, 431) - 0.5f) * 0.8f - elevation / profile.verticalSize * 0.2f);
                float moisture = Mathf.Clamp01(profile.moistureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 2.3f, 947) - 0.5f) * 0.9f);
                float slope = EstimateSlope(heights, nx, nz, data.size.y, data.size.x);
                float total = 0f;
                var scores = new float[layers.Count];
                foreach (WorldBiome biome in biomes)
                {
                    int index = layers.IndexOf(biome.terrainLayer);
                    float score = RangeFit(temperature, biome.minimumTemperature, biome.maximumTemperature)
                        * RangeFit(moisture, biome.minimumMoisture, biome.maximumMoisture)
                        * RangeFit(elevation / data.size.y, biome.minimumElevation, biome.maximumElevation)
                        * (slope <= biome.maximumSlope ? 1f : Mathf.Clamp01(1f - (slope - biome.maximumSlope) / Mathf.Max(1f, 90f - biome.maximumSlope)));
                    score = Mathf.Max(0.0001f, score);
                    scores[index] += score;
                    total += score;
                }
                for (int layer = 0; layer < layers.Count; layer++)
                    maps[z, x, layer] = Mathf.Lerp(maps[z, x, layer], total > 0f ? scores[layer] / total : 0f, Mathf.Clamp01(weight));
                NormalizeSplat(maps, z, x, layers.Count);
            }
            data.SetAlphamaps(0, 0, maps);
        }

        static void AddBiomeTrees(TerrainData data, WorldRegion region, float[,] heights, Vector3 terrainPosition)
        {
            WorldBuilderProfile profile = region.profile;
            if (profile.vegetationDensity <= 0f) return;
            List<WorldBiome> biomes = GetUsableBiomes(profile);
            var prefabs = new List<GameObject>();
            var prototypes = new List<TreePrototype>(data.treePrototypes ?? Array.Empty<TreePrototype>());
            foreach (TreePrototype prototype in prototypes) if (prototype.prefab != null) prefabs.Add(prototype.prefab);
            foreach (WorldBiome biome in biomes)
            foreach (GameObject prefab in biome.vegetationPrefabs)
                if (prefab != null && !prefabs.Contains(prefab)) { prefabs.Add(prefab); prototypes.Add(new TreePrototype { prefab = prefab }); }
            if (prefabs.Count == 0) return;

            data.treePrototypes = prototypes.ToArray();
            var instances = new List<TreeInstance>(data.treeInstances);
            int spacing = Mathf.Clamp(Mathf.RoundToInt(12f / profile.vegetationDensity), 2, 64);
            int gridX = Mathf.CeilToInt(data.size.x / spacing), gridZ = Mathf.CeilToInt(data.size.z / spacing);
            int seedX = Mathf.FloorToInt(terrainPosition.x / spacing), seedZ = Mathf.FloorToInt(terrainPosition.z / spacing);
            for (int gz = 0; gz < gridZ; gz++)
            for (int gx = 0; gx < gridX; gx++)
            {
                long cellX = seedX + gx, cellZ = seedZ + gz;
                float nx = (gx * spacing + Hash01(cellX, cellZ, (uint)profile.seed + 613u) * spacing) / data.size.x;
                float nz = (gz * spacing + Hash01(cellX, cellZ, (uint)profile.seed + 617u) * spacing) / data.size.z;
                if (nx >= 1f || nz >= 1f) continue;
                double worldX = terrainPosition.x + nx * data.size.x, worldZ = terrainPosition.z + nz * data.size.z;
                float mask = RegionWeight(region, (float)worldX, (float)worldZ) * region.generationStrength;
                if (Hash01(cellX, cellZ, (uint)profile.seed + 619u) > Mathf.Clamp01(mask)) continue;
                float elevation = SampleHeight(heights, nx, nz) * data.size.y;
                float temperature = Mathf.Clamp01(profile.temperatureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 3.7f, 431) - 0.5f) * 0.8f - elevation / profile.verticalSize * 0.2f);
                float moisture = Mathf.Clamp01(profile.moistureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 2.3f, 947) - 0.5f) * 0.9f);
                float slope = EstimateSlope(heights, nx, nz, data.size.y, data.size.x);
                WorldBiome biome = FindBiome(biomes, temperature, moisture, elevation / data.size.y);
                if (biome == null || biome.vegetationPrefabs.Count == 0 || slope > biome.maximumSlope || Hash01(cellX, cellZ, (uint)profile.seed + 631u) > biome.vegetationDensity) continue;
                int proto = prefabs.IndexOf(biome.vegetationPrefabs[(int)((uint)HashCode(cellX, cellZ, (uint)profile.seed + 641u) % (uint)biome.vegetationPrefabs.Count)]);
                if (proto < 0) continue;
                instances.Add(new TreeInstance
                {
                    position = new Vector3(nx, Mathf.Clamp01((region.origin.y + elevation - terrainPosition.y) / data.size.y), nz),
                    prototypeIndex = proto,
                    heightScale = 0.8f + Hash01(cellX, cellZ, (uint)profile.seed + 643u) * 0.45f,
                    widthScale = 0.8f + Hash01(cellX, cellZ, (uint)profile.seed + 647u) * 0.45f,
                    color = Color.white,
                    lightmapColor = Color.white
                });
            }
            data.treeInstances = instances.ToArray();
        }

        static void NormalizeSplat(float[,,] maps, int z, int x, int layers)
        {
            float sum = 0f;
            for (int layer = 0; layer < layers; layer++) sum += maps[z, x, layer];
            if (sum <= 0.0001f) { maps[z, x, 0] = 1f; return; }
            for (int layer = 0; layer < layers; layer++) maps[z, x, layer] /= sum;
        }

        static float RegionWeight(WorldRegion region, float x, float z)
        {
            Vector2 point = new(x, z);
            bool inside;
            float edgeDistance = float.MaxValue;
            if (region.shape == WorldRegionShape.Box)
            {
                float dx = region.shapeSize.x - Mathf.Abs(x - region.shapeCenter.x);
                float dz = region.shapeSize.y - Mathf.Abs(z - region.shapeCenter.y);
                inside = dx >= 0f && dz >= 0f;
                edgeDistance = Mathf.Min(dx, dz);
            }
            else if (region.shape == WorldRegionShape.Sphere || region.shape == WorldRegionShape.Cylinder)
            {
                float radius = Mathf.Max(0.1f, region.shapeSize.x);
                edgeDistance = radius - Vector2.Distance(point, region.shapeCenter);
                inside = edgeDistance >= 0f;
            }
            else if (region.inclusionPolygon != null && region.inclusionPolygon.Count >= 3)
            {
                inside = PointInPolygon(region.inclusionPolygon, point);
                for (int i = 0; i < region.inclusionPolygon.Count; i++)
                {
                    Vector2 a = region.inclusionPolygon[i], delta = region.inclusionPolygon[(i + 1) % region.inclusionPolygon.Count] - a;
                    float t = delta.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(point - a, delta) / delta.sqrMagnitude) : 0f;
                    edgeDistance = Mathf.Min(edgeDistance, Vector2.Distance(point, a + delta * t));
                }
            }
            else
            {
                float minX = region.origin.x + region.firstChunk.x * region.profile.chunkSize;
                float maxX = minX + region.chunksX * region.profile.chunkSize;
                float minZ = region.origin.z + region.firstChunk.y * region.profile.chunkSize;
                float maxZ = minZ + region.chunksZ * region.profile.chunkSize;
                inside = x >= minX && x <= maxX && z >= minZ && z <= maxZ;
                edgeDistance = Mathf.Min(x - minX, maxX - x, z - minZ, maxZ - z);
            }
            if (!inside) return 0f;
            float blend = region.blendWidth <= 0f ? 1f : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(edgeDistance / region.blendWidth));
            return blend;
        }

        static bool RegionContains(WorldRegion region, Vector2 point)
        {
            if (region.shape == WorldRegionShape.Box)
                return Mathf.Abs(point.x - region.shapeCenter.x) <= region.shapeSize.x
                    && Mathf.Abs(point.y - region.shapeCenter.y) <= region.shapeSize.y;
            if (region.shape == WorldRegionShape.Sphere || region.shape == WorldRegionShape.Cylinder)
                return Vector2.Distance(point, region.shapeCenter) <= Mathf.Max(0.1f, region.shapeSize.x);
            return region.inclusionPolygon != null && region.inclusionPolygon.Count >= 3
                ? PointInPolygon(region.inclusionPolygon, point)
                : false;
        }

        internal static TerrainData CreateTerrainDataInternal(
            WorldRegion region,
            WorldSamplerProfile samplerProfile,
            int chunkX,
            int chunkZ,
            List<WorldPolyline3D> caves,
            List<WorldRiverSpec> riverSpecs,
            List<WorldLakeSpec> lakeSpecs,
            List<BakedRoadPath> roads,
            List<ResolvedBuildingPad> pads,
            string assetFolder)
        {
            WorldBuilderProfile profile = region.profile;
            var data = new TerrainData
            {
                heightmapResolution = profile.heightmapResolution,
                size = new Vector3(profile.chunkSize, profile.verticalSize, profile.chunkSize),
                baseMapResolution = Mathf.Clamp(Mathf.NextPowerOfTwo(profile.heightmapResolution * 2), 16, 2048),
                alphamapResolution = Mathf.Clamp(Mathf.NextPowerOfTwo(profile.heightmapResolution * 2), 16, 2048)
            };
            data.SetDetailResolution(Mathf.Clamp(Mathf.NextPowerOfTwo(profile.heightmapResolution * 2), 16, 4048), 8);

            List<TerrainLayer> layers = GetLayers(profile);
            if (profile.roadTerrainLayer != null && !layers.Contains(profile.roadTerrainLayer))
                layers.Add(profile.roadTerrainLayer);
            data.terrainLayers = layers.ToArray();

            double originX = (double)region.origin.x + (double)chunkX * profile.chunkSize;
            double originZ = (double)region.origin.z + (double)chunkZ * profile.chunkSize;
            float[,] heightmap = WorldSampler.SampleChunkHeightmap(
                samplerProfile, region.origin.x, region.origin.z, chunkX, chunkZ,
                riverSpecs, lakeSpecs, roads, pads);
            data.SetHeights(0, 0, heightmap);
            ApplyCaveEntrances(data, region, caves, originX, originZ);
            ApplyBiomeLayers(data, profile, originX, originZ);
            ApplyRoadSplatLayer(data, profile, originX, originZ, roads);
            ApplyVegetation(data, profile, originX, originZ, chunkX, chunkZ);

            string path = $"{assetFolder}/TerrainData_{chunkX}_{chunkZ}.asset";
            AssetDatabase.CreateAsset(data, AssetDatabase.GenerateUniqueAssetPath(path));
            return data;
        }

        static void ApplyRoadSplatLayer(TerrainData data, WorldBuilderProfile profile, double originX, double originZ, List<BakedRoadPath> roads)
        {
            if (profile.roadTerrainLayer == null || roads == null || roads.Count == 0) return;
            int roadLayerIndex = Array.IndexOf(data.terrainLayers, profile.roadTerrainLayer);
            if (roadLayerIndex < 0) return;

            int width = data.alphamapWidth;
            int height = data.alphamapHeight;
            int layerCount = data.terrainLayers.Length;
            float[,,] maps = data.GetAlphamaps(0, 0, width, height);
            bool modified = false;
            for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                double wx = originX + (double)x / Math.Max(1, width - 1) * profile.chunkSize;
                double wz = originZ + (double)z / Math.Max(1, height - 1) * profile.chunkSize;
                float weight = WorldRoadPlanner.EvaluateRoadWeight(roads, wx, wz);
                if (weight <= 0.001f) continue;
                for (int layer = 0; layer < layerCount; layer++)
                    maps[z, x, layer] = layer == roadLayerIndex
                        ? Mathf.Lerp(maps[z, x, layer], 1f, weight)
                        : maps[z, x, layer] * (1f - weight);
                NormalizeSplat(maps, z, x, layerCount);
                modified = true;
            }
            if (modified) data.SetAlphamaps(0, 0, maps);
        }

        internal static void CreateRoadMeshes(WorldRegion region, List<BakedRoadPath> roads, Transform parent, string assetFolder)
        {
            if (roads == null || roads.Count == 0) return;
            foreach (BakedRoadPath road in roads)
            {
                if (road == null || road.Samples == null || road.Samples.Count < 2) continue;
                var vertices = new List<Vector3>();
                var uvs = new List<Vector2>();
                var triangles = new List<int>();
                float distAlong = 0f;
                for (int i = 0; i < road.Samples.Count; i++)
                {
                    BakedRoadSample sample = road.Samples[i];
                    if (i > 0)
                    {
                        double dx = sample.X - road.Samples[i - 1].X;
                        double dz = sample.Z - road.Samples[i - 1].Z;
                        distAlong += (float)Math.Sqrt(dx * dx + dz * dz);
                    }
                    BakedRoadSample prev = road.Samples[Math.Max(0, i - 1)];
                    BakedRoadSample next = road.Samples[Math.Min(road.Samples.Count - 1, i + 1)];
                    Vector2 dir = new Vector2((float)(next.X - prev.X), (float)(next.Z - prev.Z));
                    if (dir.sqrMagnitude < 0.0001f) continue;
                    dir.Normalize();
                    Vector2 side = new Vector2(-dir.y, dir.x) * (road.Width * 0.5f);
                    float y = region.origin.y + sample.Elevation + road.CrownOffset;
                    vertices.Add(new Vector3((float)sample.X - side.x, y, (float)sample.Z - side.y));
                    vertices.Add(new Vector3((float)sample.X + side.x, y, (float)sample.Z + side.y));
                    float v = distAlong / Math.Max(1f, road.Width);
                    uvs.Add(new Vector2(0f, v));
                    uvs.Add(new Vector2(1f, v));
                    if (i > 0)
                    {
                        int first = vertices.Count - 4;
                        triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 1);
                        triangles.Add(first + 1); triangles.Add(first + 2); triangles.Add(first + 3);
                    }
                }
                if (vertices.Count < 4) continue;
                var mesh = new Mesh { name = "Generated Road " + road.Id };
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/Road_" + Sanitize(road.Id) + ".asset"));
                var roadObject = new GameObject("Road_" + Sanitize(road.Id));
                Undo.RegisterCreatedObjectUndo(roadObject, "Create generated road");
                roadObject.transform.SetParent(parent, false);
                roadObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = roadObject.AddComponent<MeshRenderer>();
                if (region.profile.roadMaterial != null) renderer.sharedMaterial = region.profile.roadMaterial;
                roadObject.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
        }

        internal static void CreateBuildingPadMarkers(WorldRegion region, List<ResolvedBuildingPad> pads, Transform parent)
        {
            if (pads == null || pads.Count == 0) return;
            foreach (ResolvedBuildingPad pad in pads)
            {
                if (pad == null || !pad.IsValid) continue;
                GameObject markerObj;
                if (region.profile.buildingPadMarkerPrefab != null)
                {
                    markerObj = (GameObject)PrefabUtility.InstantiatePrefab(region.profile.buildingPadMarkerPrefab);
                    Undo.RegisterCreatedObjectUndo(markerObj, "Create building pad marker");
                }
                else
                {
                    markerObj = new GameObject();
                    Undo.RegisterCreatedObjectUndo(markerObj, "Create building pad marker");
                }
                markerObj.name = "BuildingPad_" + Sanitize(pad.Id);
                markerObj.transform.SetParent(parent, false);
                markerObj.transform.position = new Vector3((float)pad.Center.X, region.origin.y + pad.TargetElevation, (float)pad.Center.Z);
                markerObj.transform.rotation = Quaternion.Euler(0f, pad.RotationDegrees, 0f);
            }
        }

        static List<WorldRiverSpec> ToRiverSpecs(List<WorldPolyline> rivers)
        {
            var result = new List<WorldRiverSpec>();
            if (rivers == null) return result;
            foreach (WorldPolyline river in rivers)
            {
                if (river == null || river.points == null) continue;
                var spec = new WorldRiverSpec { Width = river.width, Depth = river.depth };
                foreach (Vector2 p in river.points) spec.Points.Add(new WorldPoint2(p.x, p.y));
                result.Add(spec);
            }
            return result;
        }

        static List<WorldLakeSpec> ToLakeSpecs(List<WorldLake> lakes)
        {
            var result = new List<WorldLakeSpec>();
            if (lakes == null) return result;
            foreach (WorldLake lake in lakes)
            {
                if (lake == null) continue;
                result.Add(new WorldLakeSpec { Center = new WorldPoint2(lake.center.x, lake.center.y), Radius = lake.radius, Depth = lake.depth });
            }
            return result;
        }

        static List<WorldRoadSpec> ToRoadSpecs(List<WorldRoad> roads)
        {
            var result = new List<WorldRoadSpec>();
            if (roads == null) return result;
            foreach (WorldRoad road in roads)
            {
                if (road == null || road.controlPoints == null) continue;
                var spec = new WorldRoadSpec
                {
                    Id = road.id,
                    Width = road.width,
                    BlendWidth = road.blendWidth,
                    MaxSlopeDegrees = road.maxSlopeDegrees,
                    FlattenStrength = road.flattenStrength,
                    SubdivisionsPerSegment = road.subdivisionsPerSegment,
                    CrownOffset = road.crownOffset
                };
                foreach (Vector2 p in road.controlPoints) spec.ControlPoints.Add(new WorldPoint2(p.x, p.y));
                result.Add(spec);
            }
            return result;
        }

        static List<WorldBuildingPadSpec> ToPadSpecs(List<WorldBuildingPad> pads)
        {
            var result = new List<WorldBuildingPadSpec>();
            if (pads == null) return result;
            foreach (WorldBuildingPad pad in pads)
            {
                if (pad == null) continue;
                result.Add(new WorldBuildingPadSpec
                {
                    Id = pad.id,
                    Center = new WorldPoint2(pad.center.x, pad.center.y),
                    WidthX = pad.widthX,
                    DepthZ = pad.depthZ,
                    RotationDegrees = pad.rotationDegrees,
                    BlendWidth = pad.blendWidth,
                    MaxSlopeDegrees = pad.maxSlopeDegrees,
                    HasExplicitHeight = pad.hasExplicitHeight,
                    TargetElevation = pad.targetElevation
                });
            }
            return result;
        }

        static void ApplyBiomeLayers(TerrainData data, WorldBuilderProfile profile, double originX, double originZ)
        {
            List<WorldBiome> biomes = GetUsableBiomes(profile);
            if (biomes.Count == 0 || data.terrainLayers.Length == 0)
                return;

            int width = data.alphamapWidth;
            int height = data.alphamapHeight;
            int layerCount = data.terrainLayers.Length;
            var maps = new float[height, width, layerCount];
            float[,] heights = data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution);
            for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                float nx = (float)x / Mathf.Max(1, width - 1);
                float nz = (float)z / Mathf.Max(1, height - 1);
                float elevation = SampleHeight(heights, nx, nz) * profile.verticalSize;
                double worldX = originX + nx * profile.chunkSize;
                double worldZ = originZ + nz * profile.chunkSize;
                float temperature = Mathf.Clamp01(profile.temperatureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 3.7f, 431) - 0.5f) * 0.8f - elevation / profile.verticalSize * 0.2f);
                float moisture = Mathf.Clamp01(profile.moistureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 2.3f, 947) - 0.5f) * 0.9f);

                float total = 0f;
                for (int i = 0; i < biomes.Count; i++)
                {
                    WorldBiome biome = biomes[i];
                    int layerIndex = Array.IndexOf(data.terrainLayers, biome.terrainLayer);
                    if (layerIndex < 0) continue;
                    float slope = EstimateSlope(heights, nx, nz, profile.verticalSize, profile.chunkSize);
                    float slopeFit = slope <= biome.maximumSlope ? 1f : Mathf.Clamp01(1f - (slope - biome.maximumSlope) / Mathf.Max(1f, 90f - biome.maximumSlope));
                    float score = RangeFit(temperature, biome.minimumTemperature, biome.maximumTemperature)
                        * RangeFit(moisture, biome.minimumMoisture, biome.maximumMoisture)
                        * RangeFit(elevation / profile.verticalSize, biome.minimumElevation, biome.maximumElevation)
                        * slopeFit;
                    score = Mathf.Max(0.0001f, score);
                    maps[z, x, layerIndex] += score;
                    total += score;
                }

                if (total <= 0f)
                    maps[z, x, 0] = 1f;
                else
                    for (int layer = 0; layer < layerCount; layer++)
                        maps[z, x, layer] /= total;
            }
            data.SetAlphamaps(0, 0, maps);
        }

        static void ApplyVegetation(TerrainData data, WorldBuilderProfile profile, double originX, double originZ, int chunkX, int chunkZ)
        {
            if (profile.vegetationDensity <= 0f) return;
            List<WorldBiome> biomes = GetUsableBiomes(profile);
            var prefabs = new List<GameObject>();
            foreach (WorldBiome biome in biomes)
            foreach (GameObject prefab in biome.vegetationPrefabs)
                if (prefab != null && !prefabs.Contains(prefab)) prefabs.Add(prefab);
            if (prefabs.Count == 0) return;

            var prototypes = new TreePrototype[prefabs.Count];
            for (int i = 0; i < prefabs.Count; i++) prototypes[i] = new TreePrototype { prefab = prefabs[i] };
            data.treePrototypes = prototypes;

            float[,] heights = data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution);
            int grid = Mathf.Clamp(Mathf.RoundToInt(12f / profile.vegetationDensity), 2, 64);
            var instances = new List<TreeInstance>();
            int gridX = Mathf.CeilToInt(profile.chunkSize / grid);
            int gridZ = Mathf.CeilToInt(profile.chunkSize / grid);
            for (int gz = 0; gz < gridZ; gz++)
            for (int gx = 0; gx < gridX; gx++)
            {
                long cellX = (long)Math.Floor(originX / grid) + gx;
                long cellZ = (long)Math.Floor(originZ / grid) + gz;
                float jitterX = Hash01(cellX, cellZ, (uint)profile.seed + 17u);
                float jitterZ = Hash01(cellX, cellZ, (uint)profile.seed + 31u);
                float worldOffsetX = (gx * grid + jitterX * grid) / profile.chunkSize;
                float worldOffsetZ = (gz * grid + jitterZ * grid) / profile.chunkSize;
                if (worldOffsetX >= 1f || worldOffsetZ >= 1f) continue;

                double worldX = originX + worldOffsetX * profile.chunkSize;
                double worldZ = originZ + worldOffsetZ * profile.chunkSize;
                float elevation = EvaluateElevation(profile, worldX, worldZ);
                float slope = EstimateSlope(heights, worldOffsetX, worldOffsetZ, profile.verticalSize, profile.chunkSize);
                float temperature = Mathf.Clamp01(profile.temperatureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 3.7f, 431) - 0.5f) * 0.8f - elevation / profile.verticalSize * 0.2f);
                float moisture = Mathf.Clamp01(profile.moistureBias + (Noise(profile, worldX, worldZ, profile.noiseScale * 2.3f, 947) - 0.5f) * 0.9f);
                WorldBiome biome = FindBiome(biomes, temperature, moisture, elevation / profile.verticalSize);
                if (biome == null || biome.vegetationPrefabs.Count == 0 || slope > biome.maximumSlope) continue;
                float density = Mathf.Clamp01(biome.vegetationDensity * profile.vegetationDensity);
                if (Hash01(cellX, cellZ, (uint)profile.seed + 53u) > density) continue;

                float normalizedHeight = Mathf.Clamp01(elevation / profile.verticalSize);
                int prefab = (int)((uint)HashCode(cellX, cellZ, (uint)profile.seed + 71u) % (uint)biome.vegetationPrefabs.Count);
                GameObject selected = biome.vegetationPrefabs[prefab];
                int prototype = prefabs.IndexOf(selected);
                if (prototype < 0) continue;
                instances.Add(new TreeInstance
                {
                    position = new Vector3(worldOffsetX, normalizedHeight, worldOffsetZ),
                    prototypeIndex = prototype,
                    heightScale = 0.8f + Hash01(cellX, cellZ, (uint)profile.seed + 83u) * 0.45f,
                    widthScale = 0.8f + Hash01(cellX, cellZ, (uint)profile.seed + 97u) * 0.45f,
                    color = Color.white,
                    lightmapColor = Color.white
                });
            }
            data.treeInstances = instances.ToArray();
        }

        static float EvaluateElevation(WorldBuilderProfile profile, double worldX, double worldZ) =>
            WorldSampler.EvaluateElevation(profile.ToSamplerProfile(), worldX, worldZ);

        static float CarveRivers(List<WorldPolyline> rivers, double x, double z, float elevation) =>
            WorldSampler.CarveRivers(ToRiverSpecs(rivers), x, z, elevation);

        internal static void CreateRiverMeshes(WorldRegion region, List<WorldPolyline> rivers, List<WorldLake> lakes, Transform parent, List<Terrain> terrains, string assetFolder)
        {
            foreach (WorldPolyline river in rivers)
            {
                if (river.points == null || river.points.Count < 2) continue;
                var vertices = new List<Vector3>();
                var triangles = new List<int>();
                for (int i = 0; i < river.points.Count; i++)
                {
                    Vector2 point = river.points[i];
                    Vector2 direction = i == 0 ? river.points[1] - point : i == river.points.Count - 1 ? point - river.points[i - 1] : river.points[i + 1] - river.points[i - 1];
                    if (direction.sqrMagnitude < 0.0001f) continue;
                    Vector2 side = new Vector2(-direction.normalized.y, direction.normalized.x) * (river.width * 0.5f);
                    float y = SampleTerrainHeight(terrains, point.x, point.y) - river.depth * 0.75f + 0.05f;
                    vertices.Add(new Vector3(point.x - side.x, y, point.y - side.y));
                    vertices.Add(new Vector3(point.x + side.x, y, point.y + side.y));
                    if (i > 0)
                    {
                        int first = vertices.Count - 4;
                        triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
                        triangles.Add(first + 1); triangles.Add(first + 3); triangles.Add(first + 2);
                    }
                }
                if (vertices.Count < 4) continue;
                var mesh = new Mesh { name = "Generated River Surface" };
                mesh.SetVertices(vertices);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/River.asset"));
                var riverObject = new GameObject("River");
                Undo.RegisterCreatedObjectUndo(riverObject, "Create generated river");
                riverObject.transform.SetParent(parent, false);
                riverObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = riverObject.AddComponent<MeshRenderer>();
                if (region.profile.waterMaterial != null) renderer.sharedMaterial = region.profile.waterMaterial;
            }
            foreach (WorldLake lake in lakes)
            {
                if (lake == null || lake.radius <= 0f) continue;
                const int segments = 32;
                float y = SampleTerrainHeight(terrains, lake.center.x, lake.center.y) + lake.depth * 0.65f;
                var vertices = new List<Vector3> { new(lake.center.x, y, lake.center.y) };
                var triangles = new List<int>();
                for (int i = 0; i <= segments; i++)
                {
                    float angle = i * Mathf.PI * 2f / segments;
                    vertices.Add(new Vector3(lake.center.x + Mathf.Cos(angle) * lake.radius, y, lake.center.y + Mathf.Sin(angle) * lake.radius));
                    if (i > 0) { triangles.Add(0); triangles.Add(i + 1); triangles.Add(i); }
                }
                var mesh = new Mesh { name = "Generated Lake Surface" };
                mesh.SetVertices(vertices);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/Lake.asset"));
                var lakeObject = new GameObject("Lake");
                Undo.RegisterCreatedObjectUndo(lakeObject, "Create generated lake");
                lakeObject.transform.SetParent(parent, false);
                lakeObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = lakeObject.AddComponent<MeshRenderer>();
                if (region.profile.waterMaterial != null) renderer.sharedMaterial = region.profile.waterMaterial;
            }
        }

        internal static void CreateOceanSurface(WorldRegion region, WorldBuilderProfile profile, Transform parent, List<Terrain> terrains, string assetFolder)
        {
            if (profile.landform == WorldLandform.Noise || terrains == null || terrains.Count == 0) return;
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach (Terrain terrain in terrains)
            {
                Vector3 position = terrain.transform.position;
                minX = Mathf.Min(minX, position.x);
                minZ = Mathf.Min(minZ, position.z);
                maxX = Mathf.Max(maxX, position.x + terrain.terrainData.size.x);
                maxZ = Mathf.Max(maxZ, position.z + terrain.terrainData.size.z);
            }
            bool hasSelectionMask = region.shape != WorldRegionShape.Polygon
                || (region.inclusionPolygon != null && region.inclusionPolygon.Count >= 3);
            if (hasSelectionMask && region.shape == WorldRegionShape.Polygon)
            {
                minX = minZ = float.MaxValue;
                maxX = maxZ = float.MinValue;
                foreach (Vector2 point in region.inclusionPolygon)
                {
                    minX = Mathf.Min(minX, point.x); minZ = Mathf.Min(minZ, point.y);
                    maxX = Mathf.Max(maxX, point.x); maxZ = Mathf.Max(maxZ, point.y);
                }
            }
            else if (hasSelectionMask && region.shape == WorldRegionShape.Box)
            {
                minX = region.shapeCenter.x - region.shapeSize.x; maxX = region.shapeCenter.x + region.shapeSize.x;
                minZ = region.shapeCenter.y - region.shapeSize.y; maxZ = region.shapeCenter.y + region.shapeSize.y;
            }
            else if (hasSelectionMask)
            {
                minX = region.shapeCenter.x - region.shapeSize.x; maxX = region.shapeCenter.x + region.shapeSize.x;
                minZ = region.shapeCenter.y - region.shapeSize.x; maxZ = region.shapeCenter.y + region.shapeSize.x;
            }
            if (maxX - minX < 0.1f || maxZ - minZ < 0.1f) return;
            float margin = hasSelectionMask ? 0f : profile.islandRadius * (profile.landform == WorldLandform.Archipelago ? 0.65f : 0.25f);
            minX -= margin; minZ -= margin; maxX += margin; maxZ += margin;
            float seaLevel = region.origin.y + profile.baseElevation
                + profile.shorelineHeight * Mathf.Max(0f, profile.verticalSize - profile.baseElevation) + 0.05f;
            var mesh = new Mesh { name = "Generated Ocean Surface" };
            if (hasSelectionMask)
            {
                int resolutionX = Mathf.Clamp(Mathf.CeilToInt(128f * (maxX - minX) / Mathf.Max(maxX - minX, maxZ - minZ)), 8, 256);
                int resolutionZ = Mathf.Clamp(Mathf.CeilToInt(128f * (maxZ - minZ) / Mathf.Max(maxX - minX, maxZ - minZ)), 8, 256);
                var vertices = new List<Vector3>();
                var triangles = new List<int>();
                for (int z = 0; z < resolutionZ; z++)
                for (int x = 0; x < resolutionX; x++)
                {
                    float x0 = Mathf.Lerp(minX, maxX, (float)x / resolutionX);
                    float x1 = Mathf.Lerp(minX, maxX, (float)(x + 1) / resolutionX);
                    float z0 = Mathf.Lerp(minZ, maxZ, (float)z / resolutionZ);
                    float z1 = Mathf.Lerp(minZ, maxZ, (float)(z + 1) / resolutionZ);
                    if (!RegionContains(region, new Vector2(x0, z0))
                        || !RegionContains(region, new Vector2(x1, z0))
                        || !RegionContains(region, new Vector2(x0, z1))
                        || !RegionContains(region, new Vector2(x1, z1))) continue;
                    int first = vertices.Count;
                    vertices.Add(new Vector3(x0, seaLevel, z0)); vertices.Add(new Vector3(x1, seaLevel, z0));
                    vertices.Add(new Vector3(x0, seaLevel, z1)); vertices.Add(new Vector3(x1, seaLevel, z1));
                    triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 1);
                    triangles.Add(first + 2); triangles.Add(first + 3); triangles.Add(first + 1);
                }
                if (triangles.Count == 0) return;
                mesh.SetVertices(vertices);
                mesh.SetTriangles(triangles, 0);
            }
            else
            {
                mesh.vertices = new[]
                {
                    new Vector3(minX, seaLevel, minZ), new Vector3(maxX, seaLevel, minZ),
                    new Vector3(minX, seaLevel, maxZ), new Vector3(maxX, seaLevel, maxZ)
                };
                mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            }
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            string meshPath = AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/OceanSurface.asset");
            AssetDatabase.CreateAsset(mesh, meshPath);

            Material material = profile.waterMaterial;
            if (material == null)
            {
                Shader shader = Shader.Find("HDRP/Lit") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                if (shader == null)
                {
                    Debug.LogWarning("ROH World Builder could not find a render-pipeline shader for the ocean. Assign a water material to the profile.");
                    return;
                }
                material = new Material(shader) { name = "Generated Ocean Material", color = new Color(0.06f, 0.28f, 0.42f, 1f) };
                string materialPath = AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/OceanMaterial.mat");
                AssetDatabase.CreateAsset(material, materialPath);
            }

            var ocean = new GameObject("Ocean Surface");
            Undo.RegisterCreatedObjectUndo(ocean, "Create generated ocean surface");
            ocean.transform.SetParent(parent, false);
            ocean.AddComponent<MeshFilter>().sharedMesh = mesh;
            ocean.AddComponent<MeshRenderer>().sharedMaterial = material;
        }

        internal static Material GetCaveMaterial(WorldBuilderProfile profile)
        {
            if (profile.biomes == null) return null;
            foreach (WorldBiome biome in profile.biomes)
                if (biome != null && biome.caveMaterial != null)
                    return biome.caveMaterial;
            return null;
        }

        internal static void CreateCaveMeshes(List<WorldPolyline3D> caves, Transform parent, string assetFolder, Material caveMaterial)
        {
            foreach (WorldPolyline3D cave in caves)
            {
                if (cave.points == null || cave.points.Count < 2) continue;
                int radial = Mathf.Clamp(cave.radialSegments, 4, 24);
                var vertices = new List<Vector3>();
                var triangles = new List<int>();
                for (int i = 0; i < cave.points.Count; i++)
                {
                    Vector3 tangent = (cave.points[Mathf.Min(i + 1, cave.points.Count - 1)] - cave.points[Mathf.Max(0, i - 1)]).normalized;
                    if (tangent.sqrMagnitude < 0.001f) tangent = Vector3.forward;
                    Vector3 axisA = Vector3.Cross(tangent, Mathf.Abs(Vector3.Dot(tangent, Vector3.up)) > 0.95f ? Vector3.right : Vector3.up).normalized;
                    Vector3 axisB = Vector3.Cross(tangent, axisA).normalized;
                    for (int side = 0; side < radial; side++)
                    {
                        float angle = side * Mathf.PI * 2f / radial;
                        Vector3 offset = (axisA * Mathf.Cos(angle) + axisB * Mathf.Sin(angle)) * cave.radius;
                        vertices.Add(cave.points[i] + offset);
                        if (i == 0) continue;
                        int a = (i - 1) * radial + side;
                        int b = (i - 1) * radial + (side + 1) % radial;
                        int c = i * radial + side;
                        int d = i * radial + (side + 1) % radial;
                        triangles.Add(a); triangles.Add(c); triangles.Add(b);
                        triangles.Add(b); triangles.Add(c); triangles.Add(d);
                    }
                }
                var mesh = new Mesh { name = "Generated Cave Tunnel" };
                if (vertices.Count > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(vertices);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/CaveTunnel.asset"));
                var tunnel = new GameObject("Cave Tunnel");
                Undo.RegisterCreatedObjectUndo(tunnel, "Create generated cave tunnel");
                tunnel.transform.SetParent(parent, false);
                tunnel.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer renderer = tunnel.AddComponent<MeshRenderer>();
                if (caveMaterial != null) renderer.sharedMaterial = caveMaterial;
                tunnel.AddComponent<MeshCollider>().sharedMesh = mesh;
                CreateCaveFloor(cave, tunnel.transform, assetFolder, caveMaterial);
            }
        }

        static void CreateCaveFloor(WorldPolyline3D cave, Transform parent, string assetFolder, Material caveMaterial)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int i = 0; i < cave.points.Count; i++)
            {
                Vector3 tangent = (cave.points[Mathf.Min(i + 1, cave.points.Count - 1)] - cave.points[Mathf.Max(0, i - 1)]).normalized;
                Vector3 side = Vector3.Cross(Vector3.up, tangent).normalized * cave.radius * 0.8f;
                Vector3 floorCenter = cave.points[i] + Vector3.down * cave.radius * 0.82f;
                vertices.Add(floorCenter - side);
                vertices.Add(floorCenter + side);
                if (i == 0) continue;
                int a = (i - 1) * 2;
                triangles.Add(a); triangles.Add(a + 2); triangles.Add(a + 1);
                triangles.Add(a + 1); triangles.Add(a + 2); triangles.Add(a + 3);
            }
            var mesh = new Mesh { name = "Generated Cave Walkable Floor" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(assetFolder + "/CaveFloor.asset"));
            var floor = new GameObject("Walkable Cave Floor");
            Undo.RegisterCreatedObjectUndo(floor, "Create cave floor");
            floor.transform.SetParent(parent, false);
            floor.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = floor.AddComponent<MeshRenderer>();
            if (caveMaterial != null) renderer.sharedMaterial = caveMaterial;
            floor.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        static List<WorldPolyline3D> BuildCaveNetwork(WorldRegion region, WorldBuilderProfile profile)
        {
            var caves = new List<WorldPolyline3D>();
            if (region.caveTunnels != null) caves.AddRange(region.caveTunnels);
            if (profile.caveAmount <= 0f) return caves;

            var systems = new HashSet<Vector2Int>();
            for (int z = 0; z < region.chunksZ; z++)
            for (int x = 0; x < region.chunksX; x++)
            {
                int chunkX = region.firstChunk.x + x, chunkZ = region.firstChunk.y + z;
                systems.Add(new Vector2Int(FloorDiv(chunkX, 2), FloorDiv(chunkZ, 2)));
            }

            foreach (Vector2Int system in systems)
            {
                float entranceX = region.origin.x + system.x * 2f * profile.chunkSize;
                float entranceZ = region.origin.z + system.y * 2f * profile.chunkSize;
                double hubX = entranceX + profile.chunkSize;
                double hubZ = entranceZ + profile.chunkSize;
                WorldBiome biome = BiomeAt(profile, hubX, hubZ);
                float caveWeight = biome == null ? 1f : biome.caveWeight;
                float chance = profile.caveAmount * caveWeight;
                if (Hash01(system.x, system.y, (uint)profile.seed + 301u) > chance) continue;

                float radius = 3.5f + Hash01(system.x, system.y, (uint)profile.seed + 331u) * 4f;
                float depth = 18f + Hash01(system.x, system.y, (uint)profile.seed + 359u) * 42f;
                float hubSurface = EvaluateElevation(profile, hubX, hubZ) + region.origin.y;
                Vector3 hub = new((float)hubX, hubSurface - depth, (float)hubZ);
                Vector2[] entrances =
                {
                    new(entranceX + profile.chunkSize * 0.25f, entranceZ + profile.chunkSize * 0.12f),
                    new(entranceX + profile.chunkSize * 1.82f, entranceZ + profile.chunkSize * 0.35f),
                    new(entranceX + profile.chunkSize * 0.64f, entranceZ + profile.chunkSize * 1.86f)
                };
                foreach (Vector2 entrance in entrances)
                {
                    float surface = EvaluateElevation(profile, entrance.x, entrance.y) + region.origin.y;
                    var tunnel = new WorldPolyline3D { radius = radius, radialSegments = 12 };
                    tunnel.points.Add(new Vector3(entrance.x, surface + radius * 0.82f, entrance.y));
                    for (int step = 1; step < 5; step++)
                    {
                        float t = step / 5f;
                        float x = Mathf.Lerp(entrance.x, hub.x, t);
                        float z = Mathf.Lerp(entrance.y, hub.z, t);
                        float ground = EvaluateElevation(profile, x, z) + region.origin.y;
                        float depthAtPoint = Mathf.Lerp(0f, depth, Mathf.Sin(t * Mathf.PI * 0.5f));
                        tunnel.points.Add(new Vector3(x, ground - depthAtPoint, z));
                    }
                    tunnel.points.Add(hub);
                    caves.Add(tunnel);
                }
            }
            return caves;
        }

        static void ApplyCaveEntrances(TerrainData data, WorldRegion region, List<WorldPolyline3D> caves, double originX, double originZ)
        {
            if (caves == null || caves.Count == 0) return;
            int resolution = data.holesResolution;
            if (resolution <= 0) return;
            var holes = new bool[resolution, resolution];
            for (int z = 0; z < resolution; z++)
            for (int x = 0; x < resolution; x++) holes[z, x] = true;
            bool changed = false;
            foreach (WorldPolyline3D cave in caves)
            {
                if (cave.points == null || cave.points.Count < 2) continue;
                CarveEntrance(cave.points[0], cave.radius);
                CarveEntrance(cave.points[cave.points.Count - 1], cave.radius);
            }
            if (changed) data.SetHoles(0, 0, holes);

            void CarveEntrance(Vector3 point, float radius)
            {
                if (RegionWeight(region, point.x, point.z) <= 0f) return;
                float surface = region.origin.y + EvaluateElevation(region.profile, point.x, point.z);
                if (Mathf.Abs(surface - point.y) > radius * 1.5f) return;
                float nx = (float)((point.x - originX) / region.profile.chunkSize);
                float nz = (float)((point.z - originZ) / region.profile.chunkSize);
                if (nx < 0f || nx > 1f || nz < 0f || nz > 1f) return;
                float radiusX = radius / region.profile.chunkSize * (resolution - 1);
                float radiusZ = radius / region.profile.chunkSize * (resolution - 1);
                int cx = Mathf.RoundToInt(nx * (resolution - 1));
                int cz = Mathf.RoundToInt(nz * (resolution - 1));
                int rx = Mathf.CeilToInt(radiusX), rz = Mathf.CeilToInt(radiusZ);
                for (int z = Mathf.Max(0, cz - rz); z <= Mathf.Min(resolution - 1, cz + rz); z++)
                for (int x = Mathf.Max(0, cx - rx); x <= Mathf.Min(resolution - 1, cx + rx); x++)
                {
                    float dx = (x - cx) / Mathf.Max(1f, radiusX);
                    float dz = (z - cz) / Mathf.Max(1f, radiusZ);
                    if (dx * dx + dz * dz <= 1f) { holes[z, x] = false; changed = true; }
                }
            }
        }

        static WorldBiome BiomeAt(WorldBuilderProfile profile, double x, double z)
        {
            List<WorldBiome> biomes = GetUsableBiomes(profile);
            if (biomes.Count == 0) return null;
            float elevation = EvaluateElevation(profile, x, z);
            float temperature = Mathf.Clamp01(profile.temperatureBias + (Noise(profile, x, z, profile.noiseScale * 3.7f, 431) - 0.5f) * 0.8f - elevation / profile.verticalSize * 0.2f);
            float moisture = Mathf.Clamp01(profile.moistureBias + (Noise(profile, x, z, profile.noiseScale * 2.3f, 947) - 0.5f) * 0.9f);
            return FindBiome(biomes, temperature, moisture, elevation / profile.verticalSize);
        }

        static int FloorDiv(int value, int divisor) => WorldSampler.FloorDiv(value, divisor);

        internal static void ConnectNeighbors(List<Terrain> terrains)
        {
            for (int i = 0; i < terrains.Count; i++)
            {
                Terrain left = null, top = null, right = null, bottom = null;
                Vector3 p = terrains[i].transform.position;
                foreach (Terrain other in terrains)
                {
                    if (other == terrains[i]) continue;
                    Vector3 q = other.transform.position;
                    if (Mathf.Approximately(p.z, q.z) && Mathf.Approximately(q.x + other.terrainData.size.x, p.x)) left = other;
                    if (Mathf.Approximately(p.x, q.x) && Mathf.Approximately(q.z + other.terrainData.size.z, p.z)) bottom = other;
                    if (Mathf.Approximately(p.z, q.z) && Mathf.Approximately(p.x + terrains[i].terrainData.size.x, q.x)) right = other;
                    if (Mathf.Approximately(p.x, q.x) && Mathf.Approximately(p.z + terrains[i].terrainData.size.z, q.z)) top = other;
                }
                terrains[i].SetNeighbors(left, top, right, bottom);
            }
        }

        static List<TerrainLayer> GetLayers(WorldBuilderProfile profile)
        {
            var layers = new List<TerrainLayer>();
            foreach (WorldBiome biome in GetUsableBiomes(profile))
                if (biome.terrainLayer != null && !layers.Contains(biome.terrainLayer)) layers.Add(biome.terrainLayer);
            return layers;
        }

        static List<WorldBiome> GetUsableBiomes(WorldBuilderProfile profile)
        {
            var result = new List<WorldBiome>();
            if (profile.biomes != null)
                foreach (WorldBiome biome in profile.biomes)
                    if (biome != null && biome.terrainLayer != null) result.Add(biome);
            return result;
        }

        static WorldBiome FindBiome(List<WorldBiome> biomes, float temperature, float moisture, float elevation)
        {
            WorldBiome best = null;
            float bestScore = -1f;
            foreach (WorldBiome biome in biomes)
            {
                float score = RangeFit(temperature, biome.minimumTemperature, biome.maximumTemperature)
                    * RangeFit(moisture, biome.minimumMoisture, biome.maximumMoisture)
                    * RangeFit(elevation, biome.minimumElevation, biome.maximumElevation);
                if (score > bestScore) { best = biome; bestScore = score; }
            }
            return best;
        }

        static float RangeFit(float value, float min, float max)
        {
            if (max < min) (min, max) = (max, min);
            if (value >= min && value <= max) return 1f;
            float width = Mathf.Max(0.05f, max - min);
            return Mathf.Clamp01(1f - (value < min ? min - value : value - max) / width);
        }

        static float SampleHeight(float[,] map, float x, float z)
        {
            int maxZ = map.GetLength(0) - 1, maxX = map.GetLength(1) - 1;
            return map[Mathf.RoundToInt(z * maxZ), Mathf.RoundToInt(x * maxX)];
        }

        static float SampleTerrainHeight(List<Terrain> terrains, float x, float z)
        {
            foreach (Terrain terrain in terrains)
            {
                Vector3 origin = terrain.transform.position;
                if (x >= origin.x && x <= origin.x + terrain.terrainData.size.x && z >= origin.z && z <= origin.z + terrain.terrainData.size.z)
                    return origin.y + terrain.SampleHeight(new Vector3(x, origin.y, z));
            }
            return 0f;
        }

        static float DistanceToPolyline(List<Vector2> points, float x, float z)
        {
            if (points == null || points.Count == 0) return float.MaxValue;
            Vector2 p = new Vector2(x, z);
            if (points.Count == 1) return Vector2.Distance(p, points[0]);
            float best = float.MaxValue;
            for (int i = 1; i < points.Count; i++)
            {
                Vector2 a = points[i - 1], delta = points[i] - a;
                float t = delta.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, delta) / delta.sqrMagnitude) : 0f;
                best = Mathf.Min(best, Vector2.Distance(p, a + delta * t));
            }
            return best;
        }

        static List<WorldPolyline> BuildRiverNetwork(WorldRegion region, WorldBuilderProfile profile, out List<WorldLake> lakes)
        {
            var rivers = new List<WorldPolyline>();
            lakes = new List<WorldLake>();
            if (region.rivers != null) rivers.AddRange(region.rivers);
            if (region.lakes != null) lakes.AddRange(region.lakes);
            if (profile.waterAmount <= 0f) return rivers;

            var systems = new HashSet<Vector2Int>();
            for (int z = 0; z < region.chunksZ; z++)
            for (int x = 0; x < region.chunksX; x++)
            {
                int chunkX = region.firstChunk.x + x, chunkZ = region.firstChunk.y + z;
                systems.Add(new Vector2Int(FloorDiv(chunkX, 4), FloorDiv(chunkZ, 4)));
            }

            foreach (Vector2Int system in systems)
            {
                if (Hash01(system.x, system.y, (uint)profile.seed + 401u) > profile.waterAmount) continue;
                double minX = region.origin.x + system.x * 4d * profile.chunkSize;
                double minZ = region.origin.z + system.y * 4d * profile.chunkSize;
                double maxX = minX + profile.chunkSize * 4d;
                double maxZ = minZ + profile.chunkSize * 4d;
                double step = profile.chunkSize / 8d;
                double x = minX, z = minZ;
                float highest = float.MinValue;
                for (int sz = 0; sz <= 4; sz++)
                for (int sx = 0; sx <= 4; sx++)
                {
                    double sampleX = minX + (maxX - minX) * sx / 4d;
                    double sampleZ = minZ + (maxZ - minZ) * sz / 4d;
                    float elevation = EvaluateElevation(profile, sampleX, sampleZ);
                    if (elevation > highest) { highest = elevation; x = sampleX; z = sampleZ; }
                }

                var path = new WorldPolyline
                {
                    width = Mathf.Lerp(8f, 28f, profile.waterAmount),
                    depth = Mathf.Lerp(2f, 7f, profile.waterAmount)
                };
                path.points.Add(new Vector2((float)x, (float)z));
                for (int iteration = 0; iteration < 96; iteration++)
                {
                    double bestX = x, bestZ = z;
                    float best = EvaluateElevation(profile, x, z);
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        double candidateX = Math.Max(minX, Math.Min(maxX, x + dx * step));
                        double candidateZ = Math.Max(minZ, Math.Min(maxZ, z + dz * step));
                        if (Math.Abs(candidateX - x) + Math.Abs(candidateZ - z) < 0.001d) continue;
                        float elevation = EvaluateElevation(profile, candidateX, candidateZ);
                        if (elevation < best) { best = elevation; bestX = candidateX; bestZ = candidateZ; }
                    }
                    if (bestX == x && bestZ == z) break;
                    x = bestX; z = bestZ;
                    path.points.Add(new Vector2((float)x, (float)z));
                }
                if (path.points.Count > 2) rivers.Add(path);

                float lakeChance = Mathf.Clamp01((profile.waterAmount - 0.35f) / 0.65f);
                if (lakeChance > 0f && Hash01(system.x, system.y, (uint)profile.seed + 499u) < lakeChance)
                {
                    Vector2 center = path.points[path.points.Count - 1];
                    lakes.Add(new WorldLake
                    {
                        center = center,
                        radius = Mathf.Lerp(35f, 110f, profile.waterAmount) * (0.75f + Hash01(system.x, system.y, (uint)profile.seed + 503u) * 0.5f),
                        depth = Mathf.Lerp(2f, 8f, profile.waterAmount)
                    });
                }
            }
            return rivers;
        }

        static float CarveLakes(List<WorldLake> lakes, double x, double z, float elevation) =>
            WorldSampler.CarveLakes(ToLakeSpecs(lakes), x, z, elevation);

        static float EstimateSlope(float[,] heights, float x, float z, float verticalSize, float horizontalSize)
        {
            float left = SampleHeight(heights, Mathf.Clamp01(x - 1f / Mathf.Max(1, heights.GetLength(1) - 1)), z);
            float right = SampleHeight(heights, Mathf.Clamp01(x + 1f / Mathf.Max(1, heights.GetLength(1) - 1)), z);
            float down = SampleHeight(heights, x, Mathf.Clamp01(z - 1f / Mathf.Max(1, heights.GetLength(0) - 1)));
            float up = SampleHeight(heights, x, Mathf.Clamp01(z + 1f / Mathf.Max(1, heights.GetLength(0) - 1)));
            float verticalStepX = (right - left) * verticalSize * 0.5f;
            float verticalStepZ = (up - down) * verticalSize * 0.5f;
            float horizontalStep = horizontalSize / Mathf.Max(1, heights.GetLength(1) - 1);
            return Mathf.Atan(Mathf.Sqrt(verticalStepX * verticalStepX + verticalStepZ * verticalStepZ) / Mathf.Max(0.001f, horizontalStep)) * Mathf.Rad2Deg;
        }

        static bool ChunkIntersectsPolygon(WorldRegion region, int chunkX, int chunkZ, float size)
        {
            float minX = region.origin.x + chunkX * size, maxX = minX + size;
            float minZ = region.origin.z + chunkZ * size, maxZ = minZ + size;
            if (region.shape == WorldRegionShape.Box)
                return maxX >= region.shapeCenter.x - region.shapeSize.x && minX <= region.shapeCenter.x + region.shapeSize.x
                    && maxZ >= region.shapeCenter.y - region.shapeSize.y && minZ <= region.shapeCenter.y + region.shapeSize.y;
            if (region.shape == WorldRegionShape.Sphere || region.shape == WorldRegionShape.Cylinder)
            {
                float closestX = Mathf.Clamp(region.shapeCenter.x, minX, maxX);
                float closestZ = Mathf.Clamp(region.shapeCenter.y, minZ, maxZ);
                return Vector2.Distance(new Vector2(closestX, closestZ), region.shapeCenter) <= region.shapeSize.x;
            }
            if (region.inclusionPolygon == null || region.inclusionPolygon.Count < 3) return true;
            Vector2 center = new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f);
            if (PointInPolygon(region.inclusionPolygon, center)) return true;
            foreach (Vector2 point in region.inclusionPolygon)
                if (point.x >= minX && point.x <= maxX && point.y >= minZ && point.y <= maxZ) return true;
            Vector2[] corners =
            {
                new(minX, minZ), new(minX, maxZ), new(maxX, minZ), new(maxX, maxZ)
            };
            foreach (Vector2 corner in corners)
                if (PointInPolygon(region.inclusionPolygon, corner)) return true;
            for (int i = 0; i < region.inclusionPolygon.Count; i++)
            {
                Vector2 a = region.inclusionPolygon[i], b = region.inclusionPolygon[(i + 1) % region.inclusionPolygon.Count];
                if (SegmentIntersectsRect(a, b, minX, minZ, maxX, maxZ)) return true;
            }
            return false;
        }

        static bool SegmentIntersectsRect(Vector2 a, Vector2 b, float minX, float minZ, float maxX, float maxZ)
        {
            Vector2 bl = new(minX, minZ), br = new(maxX, minZ), tl = new(minX, maxZ), tr = new(maxX, maxZ);
            return SegmentsIntersect(a, b, bl, br) || SegmentsIntersect(a, b, br, tr)
                || SegmentsIntersect(a, b, tr, tl) || SegmentsIntersect(a, b, tl, bl);
        }

        static bool SegmentsIntersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float abC = Cross(b - a, c - a), abD = Cross(b - a, d - a);
            float cdA = Cross(d - c, a - c), cdB = Cross(d - c, b - c);
            return abC * abD <= 0f && cdA * cdB <= 0f;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        static bool PointInPolygon(List<Vector2> polygon, Vector2 point)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                Vector2 a = polygon[i], b = polygon[j];
                if (((a.y > point.y) != (b.y > point.y)) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        static float Noise(WorldBuilderProfile profile, double x, double z, double scale, uint salt) =>
            WorldSampler.Noise(profile.ToSamplerProfile(), x, z, scale, salt);

        static float Hash01(long x, long z, uint seed) => WorldSampler.Hash01(x, z, seed);

        static int HashCode(long x, long z, uint seed) => WorldSampler.HashCode(x, z, seed);

        static void ValidateProfile(WorldBuilderProfile profile)
        {
            if (Array.IndexOf(WorldBuilderProfile.SupportedHeightmapResolutions, profile.heightmapResolution) < 0)
                throw new ArgumentException("Choose a supported heightmap resolution (33, 65, 129, 257, 513, 1025, or 2049).");
            if (profile.chunkSize <= 0 || profile.verticalSize <= 0) throw new ArgumentException("Chunk size and vertical size must be positive.");
            if (profile.baseElevation > profile.verticalSize) throw new ArgumentException("Base elevation must be below the profile's vertical size.");
            if (profile.noiseScale <= 0f || profile.noiseOctaves < 1 || profile.lacunarity < 1f)
                throw new ArgumentException("Noise scale, octave count, and lacunarity must be positive.");
            if (GetUsableBiomes(profile).Count == 0) throw new ArgumentException("Add at least one biome with a Terrain Layer.");
            if (GetLayers(profile).Count > 16) throw new ArgumentException("Use no more than 16 distinct Terrain Layers per profile.");
        }

        static void ValidateRegion(WorldRegion region)
        {
            if (region.chunksX < 1 || region.chunksZ < 1) throw new ArgumentException("Region chunk counts must be at least 1.");
            if (region.generationStrength < 0f) throw new ArgumentException("Generation strength cannot be negative.");
        }

        static string Sanitize(string value)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
            return string.IsNullOrWhiteSpace(value) ? "WorldRegion" : value;
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/');
            string name = System.IO.Path.GetFileName(path);
            if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
