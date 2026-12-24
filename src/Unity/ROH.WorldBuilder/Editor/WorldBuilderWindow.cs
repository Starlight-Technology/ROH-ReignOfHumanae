using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace ROH.WorldBuilder.Editor
{
    public sealed class WorldBuilderWindow : EditorWindow
    {
        WorldRegion region;
        WorldRegion inspectedRegion;
        UnityEditor.Editor regionEditor;
        readonly List<Terrain> existingTerrains = new();
        readonly List<string> report = new();
        Vector2 windowScroll;
        bool drawingPolygon;
        bool drawingShape;
        bool hasShapeDragStart;
        Vector3 shapeDragStart;
        Vector3 shapeDragCurrent;

        void OnEnable() => SceneView.duringSceneGui += OnSceneGUI;

        [MenuItem("Tools/ROH World Builder/Open Window")]
        static void Open() => GetWindow<WorldBuilderWindow>("ROH World Builder");

        [MenuItem("Assets/Create/ROH/World Builder Profile")]
        static void CreateProfile()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create World Builder Profile", "WorldBuilderProfile", "asset", "Choose where to save the profile.");
            if (string.IsNullOrEmpty(path)) return;
            var profile = CreateInstance<WorldBuilderProfile>();
            AssetDatabase.CreateAsset(profile, path);
            AssetDatabase.SaveAssets();
            Selection.activeObject = profile;
        }

        [MenuItem("Assets/Create/ROH/World Region")]
        static void CreateRegion()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create World Region", "WorldRegion", "asset", "Choose where to save the region definition.");
            if (string.IsNullOrEmpty(path)) return;
            var asset = CreateInstance<WorldRegion>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            Selection.activeObject = asset;
        }

        void OnGUI()
        {
            windowScroll = EditorGUILayout.BeginScrollView(windowScroll);
            EditorGUILayout.LabelField("ROH World Builder", EditorStyles.largeLabel);
            EditorGUILayout.HelpBox("Reusable Unity package for seeded world generation. Generate new chunks beside an existing map, or clone and complete selected Terrain assets inside a masked region.", MessageType.Info);
            region = (WorldRegion)EditorGUILayout.ObjectField("Region", region, typeof(WorldRegion), false);
            if (region == null)
            {
                EditorGUILayout.HelpBox("Create or select a World Region asset to configure the generation area.", MessageType.None);
                EditorGUILayout.EndScrollView();
                return;
            }

            if (inspectedRegion != region)
            {
                if (regionEditor != null) DestroyImmediate(regionEditor);
                inspectedRegion = region;
                regionEditor = UnityEditor.Editor.CreateEditor(region);
            }
            regionEditor.OnInspectorGUI();
            EditorGUI.BeginChangeCheck();
            WorldRegionShape selectedShape = (WorldRegionShape)EditorGUILayout.EnumPopup("Scene region shape", region.shape);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(region, "Choose world region shape");
                region.shape = selectedShape;
                EditorUtility.SetDirty(region);
            }
            if (region.profile != null)
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Set island center from region"))
                {
                    Undo.RecordObject(region.profile, "Set island center");
                    region.profile.islandCenter = new Vector2(
                        region.origin.x + (region.firstChunk.x + region.chunksX * 0.5f) * region.profile.chunkSize,
                        region.origin.z + (region.firstChunk.y + region.chunksZ * 0.5f) * region.profile.chunkSize);
                    EditorUtility.SetDirty(region.profile);
                }
                EditorGUILayout.EndHorizontal();
            }
            if (GUILayout.Button("Apply selected biome preset"))
            {
                if (region.profile == null) report.Add("Assign a World Builder Profile before applying a preset.");
                else
                {
                    Undo.RecordObject(region.profile, "Apply ROH World Builder preset");
                    ApplyPreset(region.profile);
                    EditorUtility.SetDirty(region.profile);
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Existing map terrain targets", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Terrain completion clones each selected TerrainData asset, then blends generated height, biome layers, vegetation, rivers, and cave entrances inside the configured region mask.", MessageType.Info);
            for (int i = 0; i < existingTerrains.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                existingTerrains[i] = (Terrain)EditorGUILayout.ObjectField($"Terrain {i + 1}", existingTerrains[i], typeof(Terrain), true);
                if (GUILayout.Button("−", GUILayout.Width(24))) { existingTerrains.RemoveAt(i); i--; }
                EditorGUILayout.EndHorizontal();
            }
            if (GUILayout.Button("Add Terrain target")) existingTerrains.Add(null);
            if (GUILayout.Button("Add selected Terrain objects")) AddSelectedTerrains();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(drawingShape ? "Finish shape" : "Draw shape in Scene View"))
            {
                drawingShape = !drawingShape;
                drawingPolygon = false;
                if (drawingShape && region.shape == WorldRegionShape.Polygon)
                {
                    Undo.RecordObject(region, "Choose box world region");
                    region.shape = WorldRegionShape.Box;
                    EditorUtility.SetDirty(region);
                }
                SceneView.lastActiveSceneView?.ShowNotification(new GUIContent(drawingShape
                    ? "Drag in the Scene View to set the region bounds."
                    : "Region drawing finished."));
            }
            if (GUILayout.Button(drawingPolygon ? "Finish polygon" : "Draw polygon"))
            {
                drawingPolygon = !drawingPolygon;
                drawingShape = false;
                hasShapeDragStart = false;
                if (drawingPolygon)
                {
                    Undo.RecordObject(region, "Choose polygon world region");
                    region.shape = WorldRegionShape.Polygon;
                    EditorUtility.SetDirty(region);
                }
                SceneView.lastActiveSceneView?.ShowNotification(new GUIContent(drawingPolygon
                    ? "Click terrain to add polygon points. Press Enter or Finish when done."
                    : "Polygon drawing finished."));
            }
            if (GUILayout.Button("Clear polygon"))
            {
                Undo.RecordObject(region, "Clear world region polygon");
                if (region.inclusionPolygon == null) region.inclusionPolygon = new List<Vector2>();
                region.inclusionPolygon.Clear();
                EditorUtility.SetDirty(region);
            }
            EditorGUILayout.EndHorizontal();
            if (drawingShape || drawingPolygon)
                EditorGUILayout.HelpBox(drawingPolygon
                    ? "Scene View: left-click to add polygon points, Enter to finish, Escape to cancel."
                    : "Scene View: click and drag on terrain to draw the selected Box, Sphere, or Cylinder region. Escape cancels the current shape.", MessageType.Info);

            using (new EditorGUI.DisabledScope(region.profile == null))
            {
                if (GUILayout.Button("Preview region (dry-run)"))
                {
                    try
                    {
                        var preview = WorldBuilderGenerator.PreviewRegion(region);
                        report.Clear();
                        report.Add($"PASS Preview: {preview.TotalChunks} chunks, elevation {preview.MinElevation:0.0}..{preview.MaxElevation:0.0} m, " +
                                   $"roads {preview.TotalRoads} ({preview.UnwalkableRoadCount} steep), pads {preview.ValidPadCount} valid / {preview.RejectedPadCount} rejected.");
                        foreach (string warning in preview.Warnings) report.Add(warning);
                    }
                    catch (System.Exception exception)
                    {
                        Debug.LogException(exception);
                        report.Clear();
                        report.Add("Preview failed: " + exception.Message);
                    }
                }

                if (GUILayout.Button("Generate region chunks", GUILayout.Height(32)))
                {
                    try
                    {
                        GameObject root = WorldBuilderGenerator.Generate(region);
                        report.Clear();
                        report.Add("Generated: " + root.name);
                    }
                    catch (System.Exception exception)
                    {
                        Debug.LogException(exception);
                        report.Add("Generation failed: " + exception.Message);
                    }
                }

                if (GUILayout.Button($"Generate region incrementally ({Mathf.Max(1, region.chunksPerBatch)} chunk/step)"))
                {
                    try
                    {
                        var session = WorldBuilderGenerator.StartIncremental(region, Mathf.Max(1, region.chunksPerBatch));
                        int batches = 0;
                        while (!session.IsComplete)
                        {
                            session.GenerateNextBatch();
                            batches++;
                        }
                        GameObject root = session.FinalizeGeneration();
                        report.Clear();
                        report.Add($"PASS Generated incrementally in {batches} batch(es): {root.name}");
                    }
                    catch (System.Exception exception)
                    {
                        Debug.LogException(exception);
                        report.Clear();
                        report.Add("Incremental generation failed: " + exception.Message);
                    }
                }

                using (new EditorGUI.DisabledScope(existingTerrains.TrueForAll(terrain => terrain == null)))
                {
                    if (GUILayout.Button("Complete selected existing terrain"))
                    {
                        try
                        {
                            GameObject root = WorldBuilderGenerator.ApplyToExistingTerrains(region, existingTerrains.ToArray());
                            report.Clear();
                            report.Add("Applied a reversible TerrainData clone: " + root.name);
                        }
                        catch (System.Exception exception)
                        {
                            Debug.LogException(exception);
                            report.Add("Terrain completion failed: " + exception.Message);
                        }
                    }
                }

                if (GUILayout.Button("Rebuild NavMesh and validate configured paths"))
                    ValidatePaths(true);
                if (GUILayout.Button("Validate paths using current NavMesh"))
                    ValidatePaths(false);
            }

            if (report.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Validation report", EditorStyles.boldLabel);
                foreach (string line in report) EditorGUILayout.HelpBox(line, line.StartsWith("PASS") ? MessageType.Info : MessageType.Warning);
            }

            EditorGUILayout.EndScrollView();
        }

        void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            drawingPolygon = false;
            drawingShape = false;
            if (regionEditor != null) DestroyImmediate(regionEditor);
        }

        void AddSelectedTerrains()
        {
            int added = 0;
            foreach (GameObject selected in Selection.gameObjects)
            {
                Terrain terrain = selected.GetComponent<Terrain>();
                if (terrain == null || existingTerrains.Contains(terrain)) continue;
                existingTerrains.Add(terrain);
                added++;
            }
            report.Clear();
            report.Add(added == 0 ? "Select one or more GameObjects with Terrain components." : $"Added {added} Terrain target(s).");
        }

        void OnSceneGUI(SceneView sceneView)
        {
            if (region == null) return;
            if (region.inclusionPolygon == null) region.inclusionPolygon = new List<Vector2>();
            List<Vector2> points = region.inclusionPolygon;
            Handles.color = new Color(0.2f, 0.85f, 1f, 0.95f);
            for (int i = 0; i < points.Count; i++)
            {
                Vector3 a = new Vector3(points[i].x, region.origin.y, points[i].y);
                Handles.SphereHandleCap(0, a, Quaternion.identity, HandleUtility.GetHandleSize(a) * 0.08f, EventType.Repaint);
                if (i > 0)
                    Handles.DrawAAPolyLine(3f, new Vector3(points[i - 1].x, region.origin.y, points[i - 1].y), a);
            }
            if (points.Count >= 3)
                Handles.DrawAAPolyLine(2f, new Vector3(points[points.Count - 1].x, region.origin.y, points[points.Count - 1].y), new Vector3(points[0].x, region.origin.y, points[0].y));
            DrawPrimitiveRegion();

            Event current = Event.current;
            Vector3 pointerWorld = default;
            bool hasPointerWorld = TryGetScenePoint(HandleUtility.GUIPointToWorldRay(current.mousePosition), out pointerWorld);
            Handles.BeginGUI();
            GUILayout.BeginArea(new Rect(12f, sceneView.position.height - 42f, 330f, 28f), EditorStyles.helpBox);
            GUILayout.Label(hasPointerWorld
                ? $"World position: X {pointerWorld.x:0.00}   Y {pointerWorld.y:0.00}   Z {pointerWorld.z:0.00}"
                : "World position: move the pointer over the scene");
            GUILayout.EndArea();
            Handles.EndGUI();

            if (!drawingPolygon && !drawingShape) return;

            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (current.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (current.type == EventType.KeyDown && current.keyCode == KeyCode.Return)
            {
                drawingPolygon = false;
                drawingShape = false;
                hasShapeDragStart = false;
                current.Use();
                sceneView.Repaint();
                return;
            }
            if (current.type == EventType.KeyDown && current.keyCode == KeyCode.Escape)
            {
                drawingPolygon = false;
                drawingShape = false;
                hasShapeDragStart = false;
                current.Use();
                sceneView.Repaint();
                return;
            }
            if (drawingShape)
            {
                if (current.alt || !hasPointerWorld) return;
                if (current.type == EventType.MouseDown && current.button == 0)
                {
                    Undo.RecordObject(region, "Draw world region shape");
                    shapeDragStart = shapeDragCurrent = pointerWorld;
                    region.origin.y = pointerWorld.y;
                    hasShapeDragStart = true;
                    current.Use();
                }
                else if (current.type == EventType.MouseDrag && hasShapeDragStart && current.button == 0)
                {
                    shapeDragCurrent = pointerWorld;
                    UpdateRegionShapeFromDrag();
                    EditorUtility.SetDirty(region);
                    current.Use();
                    sceneView.Repaint();
                }
                else if (current.type == EventType.MouseUp && hasShapeDragStart && current.button == 0)
                {
                    shapeDragCurrent = pointerWorld;
                    UpdateRegionShapeFromDrag();
                    EditorUtility.SetDirty(region);
                    hasShapeDragStart = false;
                    current.Use();
                    sceneView.Repaint();
                }
                else if (hasShapeDragStart && current.type == EventType.Repaint)
                {
                    DrawShapePreview(shapeDragStart, hasPointerWorld ? pointerWorld : shapeDragCurrent);
                }
                return;
            }

            if (current.type != EventType.MouseDown || current.button != 0 || current.alt || !hasPointerWorld) return;
            Undo.RecordObject(region, "Draw world region polygon");
            if (points.Count == 0) region.origin.y = pointerWorld.y;
            points.Add(new Vector2(pointerWorld.x, pointerWorld.z));
            EditorUtility.SetDirty(region);
            current.Use();
            sceneView.Repaint();
        }

        void DrawPrimitiveRegion()
        {
            float height = region.profile != null ? region.profile.verticalSize : 100f;
            Vector3 center = new Vector3(region.shapeCenter.x, region.origin.y, region.shapeCenter.y);
            Handles.color = new Color(1f, 0.72f, 0.16f, 0.95f);
            switch (region.shape)
            {
                case WorldRegionShape.Box:
                    Handles.DrawWireCube(center + Vector3.up * height * 0.5f,
                        new Vector3(region.shapeSize.x * 2f, height, region.shapeSize.y * 2f));
                    break;
                case WorldRegionShape.Sphere:
                    DrawWireSphere(center + Vector3.up * region.shapeSize.x, Mathf.Max(0.1f, region.shapeSize.x));
                    break;
                case WorldRegionShape.Cylinder:
                    float radius = Mathf.Max(0.1f, region.shapeSize.x);
                    Handles.DrawWireDisc(center, Vector3.up, radius);
                    Handles.DrawWireDisc(center + Vector3.up * height, Vector3.up, radius);
                    for (int i = 0; i < 4; i++)
                    {
                        float angle = i * Mathf.PI * 0.5f;
                        Vector3 offset = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                        Handles.DrawLine(center + offset, center + offset + Vector3.up * height);
                    }
                    break;
            }

            if (region.shape == WorldRegionShape.Polygon || drawingShape || drawingPolygon) return;
            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.PositionHandle(center, Quaternion.identity);
            Vector3 scaleAnchor = region.shape == WorldRegionShape.Sphere
                ? center + Vector3.up * region.shapeSize.x
                : center;
            if (region.shape == WorldRegionShape.Box)
            {
                Vector3 size = Handles.ScaleHandle(new Vector3(region.shapeSize.x * 2f, 1f, region.shapeSize.y * 2f),
                    scaleAnchor, Quaternion.identity, HandleUtility.GetHandleSize(scaleAnchor));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(region, "Resize world region box");
                    region.shapeSize = new Vector2(Mathf.Max(0.5f, size.x * 0.5f), Mathf.Max(0.5f, size.z * 0.5f));
                    region.shapeCenter = new Vector2(moved.x, moved.z);
                    EditorUtility.SetDirty(region);
                }
            }
            else
            {
                float radius = Handles.RadiusHandle(Quaternion.identity, scaleAnchor, region.shapeSize.x);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(region, "Resize world region radius");
                    region.shapeSize = new Vector2(Mathf.Max(0.5f, radius), Mathf.Max(0.5f, radius));
                    region.shapeCenter = new Vector2(moved.x, moved.z);
                    EditorUtility.SetDirty(region);
                }
            }
        }

        static void DrawWireSphere(Vector3 center, float radius)
        {
            Handles.DrawWireDisc(center, Vector3.up, radius);
            Handles.DrawWireDisc(center, Vector3.right, radius);
            Handles.DrawWireDisc(center, Vector3.forward, radius);
        }

        void DrawShapePreview(Vector3 start, Vector3 end)
        {
            float minX = Mathf.Min(start.x, end.x), maxX = Mathf.Max(start.x, end.x);
            float minZ = Mathf.Min(start.z, end.z), maxZ = Mathf.Max(start.z, end.z);
            Vector3 center = new Vector3((start.x + end.x) * 0.5f, region.origin.y, (start.z + end.z) * 0.5f);
            float height = region.profile != null ? region.profile.verticalSize : 100f;
            Handles.color = Color.yellow;
            if (region.shape == WorldRegionShape.Box)
                Handles.DrawWireCube(center + Vector3.up * height * 0.5f, new Vector3(maxX - minX, height, maxZ - minZ));
            else
            {
                float radius = Mathf.Max(maxX - minX, maxZ - minZ) * 0.5f;
                if (region.shape == WorldRegionShape.Sphere) DrawWireSphere(center + Vector3.up * radius, radius);
                else
                {
                    Handles.DrawWireDisc(center, Vector3.up, radius);
                    Handles.DrawWireDisc(center + Vector3.up * height, Vector3.up, radius);
                }
            }
        }

        void UpdateRegionShapeFromDrag()
        {
            float width = Mathf.Abs(shapeDragCurrent.x - shapeDragStart.x) * 0.5f;
            float depth = Mathf.Abs(shapeDragCurrent.z - shapeDragStart.z) * 0.5f;
            region.shapeCenter = new Vector2((shapeDragStart.x + shapeDragCurrent.x) * 0.5f,
                (shapeDragStart.z + shapeDragCurrent.z) * 0.5f);
            region.origin.y = shapeDragStart.y;
            region.shapeSize = region.shape == WorldRegionShape.Box
                ? new Vector2(Mathf.Max(0.5f, width), Mathf.Max(0.5f, depth))
                : new Vector2(Mathf.Max(0.5f, Mathf.Max(width, depth)), Mathf.Max(0.5f, Mathf.Max(width, depth)));
        }

        bool TryGetScenePoint(Ray ray, out Vector3 point)
        {
            RaycastHit[] hits = Physics.RaycastAll(ray, 100000f);
            if (hits.Length > 0)
            {
                System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                foreach (RaycastHit hit in hits)
                {
                    if (hit.collider.GetComponent<Terrain>() != null)
                    {
                        point = hit.point;
                        return true;
                    }
                }
                point = hits[0].point;
                return true;
            }
            Plane plane = new Plane(Vector3.up, new Vector3(0f, region.origin.y, 0f));
            if (plane.Raycast(ray, out float enter))
            {
                point = ray.GetPoint(enter);
                return true;
            }
            point = default;
            return false;
        }

        static void ApplyPreset(WorldBuilderProfile profile)
        {
            WorldBiome Previous(string biomeName) => profile.biomes?.Find(biome => biome.name == biomeName);
            WorldBiome Build(string biomeName, float minTemperature, float maxTemperature, float minMoisture, float maxMoisture,
                float minElevation, float maxElevation, float maxSlope, float vegetation, float caves)
            {
                WorldBiome previous = Previous(biomeName);
                TerrainLayer fallbackLayer = profile.biomes?.Find(biome => biome != null && biome.terrainLayer != null)?.terrainLayer;
                return new WorldBiome
                {
                    name = biomeName,
                    minimumTemperature = minTemperature,
                    maximumTemperature = maxTemperature,
                    minimumMoisture = minMoisture,
                    maximumMoisture = maxMoisture,
                    minimumElevation = minElevation,
                    maximumElevation = maxElevation,
                    maximumSlope = maxSlope,
                    vegetationDensity = vegetation,
                    caveWeight = caves,
                    terrainLayer = previous?.terrainLayer != null ? previous.terrainLayer : fallbackLayer,
                    vegetationPrefabs = previous?.vegetationPrefabs ?? new List<GameObject>(),
                    caveMaterial = previous?.caveMaterial
                };
            }

            switch (profile.preset)
            {
                case WorldBuilderPreset.MountainDesert:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 240f;
                    profile.baseElevation = 8f;
                    profile.noiseScale = 680f;
                    profile.mountainRidge = 0.82f;
                    profile.landformDetail = 0.24f;
                    profile.temperatureBias = 0.82f;
                    profile.moistureBias = 0.18f;
                    profile.waterAmount = 0.05f;
                    profile.caveAmount = 0.95f;
                    profile.vegetationDensity = 0.7f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Arid Basin", 0.55f, 1f, 0f, 0.45f, 0f, 0.65f, 50f, 0.08f, 0.8f),
                        Build("Desert Mountains", 0.2f, 1f, 0f, 0.55f, 0.35f, 1f, 90f, 0.025f, 1f)
                    };
                    break;

                case WorldBuilderPreset.RiverForest:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 150f;
                    profile.baseElevation = 6f;
                    profile.noiseScale = 1200f;
                    profile.mountainRidge = 0.22f;
                    profile.landformDetail = 0.12f;
                    profile.temperatureBias = 0.62f;
                    profile.moistureBias = 0.78f;
                    profile.waterAmount = 0.86f;
                    profile.caveAmount = 0.16f;
                    profile.vegetationDensity = 1f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("River Lowlands", 0.35f, 1f, 0.6f, 1f, 0f, 0.62f, 36f, 0.8f, 0.15f),
                        Build("Forest Hills", 0.25f, 0.9f, 0.4f, 1f, 0.3f, 1f, 76f, 0.95f, 0.22f)
                    };
                    break;

                case WorldBuilderPreset.TropicalRainforest:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 190f; profile.baseElevation = 8f; profile.noiseScale = 900f;
                    profile.mountainRidge = 0.28f; profile.landformDetail = 0.2f;
                    profile.temperatureBias = 0.9f; profile.moistureBias = 0.96f;
                    profile.waterAmount = 0.78f; profile.caveAmount = 0.28f; profile.vegetationDensity = 1.25f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Rainforest Floor", 0.55f, 1f, 0.7f, 1f, 0f, 0.45f, 45f, 1f, 0.25f),
                        Build("Tropical Highlands", 0.25f, 0.85f, 0.65f, 1f, 0.35f, 1f, 78f, 0.85f, 0.4f)
                    };
                    break;
                case WorldBuilderPreset.Wetlands:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 90f; profile.baseElevation = 4f; profile.noiseScale = 1500f;
                    profile.mountainRidge = 0.08f; profile.temperatureBias = 0.68f; profile.moistureBias = 0.95f;
                    profile.waterAmount = 1f; profile.caveAmount = 0.04f; profile.vegetationDensity = 0.85f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Marsh", 0.3f, 1f, 0.78f, 1f, 0f, 0.35f, 22f, 0.7f, 0.02f),
                        Build("Floodplain", 0.25f, 1f, 0.55f, 1f, 0.15f, 0.8f, 42f, 0.9f, 0.05f)
                    };
                    break;
                case WorldBuilderPreset.Alpine:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 420f; profile.baseElevation = 12f; profile.noiseScale = 620f;
                    profile.mountainRidge = 0.9f; profile.landformDetail = 0.28f;
                    profile.temperatureBias = 0.28f; profile.moistureBias = 0.48f;
                    profile.waterAmount = 0.32f; profile.caveAmount = 0.35f; profile.vegetationDensity = 0.55f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Alpine Meadow", 0.18f, 0.52f, 0.35f, 0.8f, 0f, 0.55f, 38f, 0.65f, 0.18f),
                        Build("Rocky Peaks", 0f, 0.45f, 0.1f, 0.7f, 0.38f, 1f, 90f, 0.08f, 0.55f)
                    };
                    break;
                case WorldBuilderPreset.Tundra:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 130f; profile.baseElevation = 5f; profile.noiseScale = 1100f;
                    profile.mountainRidge = 0.26f; profile.temperatureBias = 0.08f; profile.moistureBias = 0.38f;
                    profile.waterAmount = 0.45f; profile.caveAmount = 0.12f; profile.vegetationDensity = 0.2f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Frozen Lowlands", 0f, 0.24f, 0.2f, 0.72f, 0f, 0.48f, 28f, 0.08f, 0.05f),
                        Build("Permafrost Hills", 0f, 0.3f, 0.05f, 0.55f, 0.3f, 1f, 64f, 0.12f, 0.18f)
                    };
                    break;
                case WorldBuilderPreset.Savanna:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 145f; profile.baseElevation = 7f; profile.noiseScale = 1250f;
                    profile.mountainRidge = 0.18f; profile.temperatureBias = 0.82f; profile.moistureBias = 0.38f;
                    profile.waterAmount = 0.3f; profile.caveAmount = 0.14f; profile.vegetationDensity = 0.58f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Dry Grassland", 0.58f, 1f, 0.15f, 0.48f, 0f, 0.55f, 32f, 0.42f, 0.08f),
                        Build("Acacia Uplands", 0.48f, 0.92f, 0.32f, 0.7f, 0.28f, 1f, 58f, 0.65f, 0.18f)
                    };
                    break;
                case WorldBuilderPreset.Volcanic:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 360f; profile.baseElevation = 10f; profile.noiseScale = 520f;
                    profile.mountainRidge = 0.95f; profile.landformDetail = 0.42f;
                    profile.temperatureBias = 0.62f; profile.moistureBias = 0.22f;
                    profile.waterAmount = 0.12f; profile.caveAmount = 0.9f; profile.vegetationDensity = 0.2f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Lava Fields", 0.42f, 1f, 0f, 0.35f, 0f, 0.55f, 65f, 0.03f, 0.9f),
                        Build("Volcanic Slopes", 0.2f, 0.85f, 0.08f, 0.5f, 0.35f, 1f, 90f, 0.12f, 0.8f)
                    };
                    break;
                case WorldBuilderPreset.Canyon:
                    profile.landform = WorldLandform.Noise;
                    profile.verticalSize = 260f; profile.baseElevation = 16f; profile.noiseScale = 760f;
                    profile.mountainRidge = 0.62f; profile.landformDetail = 0.5f;
                    profile.temperatureBias = 0.79f; profile.moistureBias = 0.19f;
                    profile.waterAmount = 0.42f; profile.caveAmount = 0.4f; profile.vegetationDensity = 0.18f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Canyon Floor", 0.5f, 1f, 0.05f, 0.4f, 0f, 0.38f, 28f, 0.1f, 0.25f),
                        Build("Canyon Walls", 0.25f, 0.9f, 0f, 0.42f, 0.25f, 1f, 90f, 0.04f, 0.48f)
                    };
                    break;
                case WorldBuilderPreset.Islands:
                case WorldBuilderPreset.Archipelago:
                    profile.landform = profile.preset == WorldBuilderPreset.Islands ? WorldLandform.Island : WorldLandform.Archipelago;
                    profile.islandRadius = Mathf.Max(profile.chunkSize * 0.7f, 250f);
                    profile.shorelineHeight = 0.08f;
                    profile.verticalSize = 180f; profile.baseElevation = 3f; profile.noiseScale = 520f;
                    profile.mountainRidge = 0.22f; profile.landformDetail = 0.16f;
                    profile.temperatureBias = 0.76f; profile.moistureBias = 0.72f;
                    profile.waterAmount = 0.82f; profile.caveAmount = 0.2f; profile.vegetationDensity = 0.85f;
                    profile.biomes = new List<WorldBiome>
                    {
                        Build("Tropical Beach", 0.55f, 1f, 0.45f, 1f, 0f, 0.22f, 18f, 0.25f, 0.02f),
                        Build("Island Forest", 0.4f, 1f, 0.5f, 1f, 0.12f, 0.75f, 58f, 0.9f, 0.2f),
                        Build("Island Highlands", 0.18f, 0.78f, 0.35f, 0.9f, 0.5f, 1f, 88f, 0.35f, 0.45f)
                    };
                    break;
            }
        }

        void ValidatePaths(bool rebuild)
        {
            report.Clear();
            if (region.pathTestStarts.Count == 0 || region.pathTestGoals.Count == 0)
            {
                report.Add("Add at least one start and one goal position to the region asset.");
                return;
            }

            NavMeshSurface[] surfaces = Object.FindObjectsByType<NavMeshSurface>();
            if (rebuild)
            {
                foreach (NavMeshSurface surface in surfaces)
                    if (surface.isActiveAndEnabled) surface.BuildNavMesh();
            }

            if (surfaces.Length == 0)
            {
                report.Add("No active NavMeshSurface components were found in the open scene.");
                return;
            }

            int agentType = region.profile != null ? region.profile.navMeshAgentTypeId : surfaces[0].agentTypeID;
            var filter = new NavMeshQueryFilter { agentTypeID = agentType, areaMask = NavMesh.AllAreas };
            int pass = 0, fail = 0;
            foreach (Vector3 start in region.pathTestStarts)
            foreach (Vector3 goal in region.pathTestGoals)
            {
                bool startFound = NavMesh.SamplePosition(start, out NavMeshHit startHit, region.pathSnapDistance, filter);
                bool goalFound = NavMesh.SamplePosition(goal, out NavMeshHit goalHit, region.pathSnapDistance, filter);
                if (!startFound || !goalFound)
                {
                    fail++;
                    report.Add($"FAIL {start} → {goal}: {(startFound ? "goal" : "start")} is not on the NavMesh within {region.pathSnapDistance:0.##} m.");
                    continue;
                }

                var path = new NavMeshPath();
                bool found = NavMesh.CalculatePath(startHit.position, goalHit.position, filter, path);
                if (found && path.status == NavMeshPathStatus.PathComplete)
                {
                    pass++;
                    report.Add($"PASS {start} → {goal}: complete path, {path.corners.Length} corners.");
                }
                else
                {
                    fail++;
                    report.Add($"FAIL {start} → {goal}: path status is {path.status}.");
                }
            }
            report.Insert(0, $"Path validation: {pass} pass, {fail} fail (agent type {agentType}).");
        }
    }
}
