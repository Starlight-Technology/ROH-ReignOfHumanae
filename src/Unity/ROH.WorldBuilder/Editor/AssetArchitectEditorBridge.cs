using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ROH.WorldBuilder.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ROH.WorldBuilder.Editor
{
    /// <summary>
    /// Unity Editor batchmode bridge for the ROH Asset Architect. Exposes
    /// allow-listed actions only: scanning existing Unity assets into a semantic
    /// manifest, generating deterministic procedural assets as real Unity
    /// mesh/texture/material/prefab assets, and an explicit compile check.
    /// Never executes arbitrary scripts or shell commands.
    /// </summary>
    public static class AssetArchitectEditorBridge
    {
        private const string GeneratedRoot = "Assets/ROH/Generated/Procedural";

        [Serializable]
        public sealed class ManifestDto
        {
            public int SchemaVersion = 1;
            public string UnityVersion = string.Empty;
            public string GeneratedUtc = string.Empty;
            public EntryDto[] Entries = Array.Empty<EntryDto>();
        }

        [Serializable]
        public sealed class EntryDto
        {
            public string AssetId;
            public string Name;
            public string Description;
            public string Path;
            public string Category;
            public string Subcategory;
            public string[] Tags;
            public string[] Biomes;
            public string[] Races;
            public string[] Styles;
            public float Width;
            public float Height;
            public float Depth;
            public int Triangles;
            public MaterialDto[] Materials;
            public TextureDto[] Textures;
            public int[] LodTriangles;
            public bool HasColliders;
            public string[] Dependencies;
            public string Origin;
            public string LicenseId;
            public string Attribution;
            public bool RedistributionAllowed;
            public string Version = "1.0.0";
            public string AddressableAddress;
            public bool HasValidNormals;
            public bool HasValidUvs;
            public string Sha256;
            public long FileSize;
            public string[] ContentFiles;
            public bool HasEmbeddedScripts;
        }

        [Serializable]
        public sealed class MaterialDto
        {
            public string Name;
            public string Shader;
            public string BaseColorHex = "#808080";
            public float Metallic;
            public float Smoothness = 0.35f;
            public string EmissionColorHex = "#000000";
            public float EmissionIntensity;
            public bool DoubleSided;
            public int TextureResolution;
            public string Compression = "BC7";
        }

        [Serializable]
        public sealed class TextureDto
        {
            public string Name;
            public int Width;
            public int Height;
            public string Format = "RGBA32";
            public string Compression = "BC7";
            public string Hash;
        }

        [Serializable]
        private sealed class ScanSummary
        {
            public string action;
            public string outputPath;
            public int scannedPrefabs;
            public int scannedMaterials;
            public int entries;
            public int skipped;
            public string unityVersion;
        }

        [Serializable]
        public sealed class BundleManifestDto
        {
            public int SchemaVersion = 1;
            public string Platform = string.Empty;
            public string UnityVersion = string.Empty;
            public string GeneratedUtc = string.Empty;
            public BundleEntryDto[] Bundles = Array.Empty<BundleEntryDto>();
        }

        [Serializable]
        public sealed class BundleEntryDto
        {
            public string BundleId;
            public string AssetId;
            public string AssetVersion;
            public string Platform;
            public string Category;
            public string BundleHash;
            public long ByteSize;
            public string[] Dependencies;
            public string RemoteUrl;
            public bool IsPlaceholder;
        }

        [Serializable]
        private sealed class BundleSummary
        {
            public string action;
            public string platform;
            public string bundleFolder;
            public int bundles;
            public string manifestPath;
        }

        [Serializable]
        private sealed class GenerateSummary
        {
            public string action;
            public string assetId;
            public string prefabPath;
            public string meshFolder;
            public int triangles;
            public int lodCount;
            public int textureCount;
            public string materialPath;
            public string colliderKind;
            public string addressableAddress;
        }

        public static void CompileCheck()
        {
            Debug.Log("[ROH AssetArchitect] Compile check completed.");
        }

        public static void ExecuteFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            string action = GetArg(args, "-rohAssetAction") ?? "asset.scan";
            string outputPath = GetArg(args, "-rohOutput") ?? string.Empty;
            switch (action)
            {
                case "asset.scan":
                    RunScan(args, outputPath);
                    break;
                case "asset.generateProcedural":
                    RunGenerateProcedural(args, outputPath);
                    break;
                case "asset.buildBundles":
                    RunBuildBundles(args, outputPath);
                    break;
                default:
                    throw new ArgumentException(
                        $"Unsupported Asset Architect action '{action}'. Allowed: asset.scan, asset.generateProcedural, asset.buildBundles.");
            }
        }

        private static void RunScan(string[] args, string outputPath)
        {
            string scanRoot = GetArg(args, "-rohScanRoot") ?? "Assets";
            string scanKind = GetArg(args, "-rohScanKind") ?? "all";
            int maxEntries = ParseInt(GetArg(args, "-rohMaxEntries"), 4000);
            if (!IsSafeDirectory(scanRoot))
                throw new ArgumentException("'-rohScanRoot' must be an Assets/-relative folder without '..'.");

            var entries = new List<EntryDto>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int skipped = 0;
            int prefabs = 0;
            int materials = 0;
            var licenseCache = new Dictionary<string, PackLicense>(StringComparer.Ordinal);

            if (scanKind == "all" || scanKind == "prefab")
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { scanRoot }))
                {
                    if (entries.Count >= maxEntries) break;
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!IsScannablePath(path)) { skipped++; continue; }
                    prefabs++;
                    EntryDto entry = ScanPrefab(path, licenseCache);
                    if (entry == null || !seen.Add(entry.AssetId)) { skipped++; continue; }
                    entries.Add(entry);
                }
            }
            if (scanKind == "all" || scanKind == "material")
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { scanRoot }))
                {
                    if (entries.Count >= maxEntries) break;
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!IsScannablePath(path)) { skipped++; continue; }
                    materials++;
                    EntryDto entry = ScanMaterial(path, licenseCache);
                    if (entry == null || !seen.Add(entry.AssetId)) { skipped++; continue; }
                    entries.Add(entry);
                }
            }

            entries.Sort((a, b) => string.CompareOrdinal(a.AssetId, b.AssetId));
            var manifest = new ManifestDto
            {
                SchemaVersion = 1,
                UnityVersion = Application.unityVersion,
                GeneratedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Entries = entries.ToArray()
            };
            string json = JsonUtility.ToJson(manifest, true);
            WriteSafeOutput(outputPath, json);
            var summary = new ScanSummary
            {
                action = "asset.scan",
                outputPath = outputPath,
                scannedPrefabs = prefabs,
                scannedMaterials = materials,
                entries = entries.Count,
                skipped = skipped,
                unityVersion = Application.unityVersion
            };
            Debug.Log("[ROH AssetArchitect] " + JsonUtility.ToJson(summary));
        }

        private static void RunGenerateProcedural(string[] args, string outputPath)
        {
            string kindToken = GetArg(args, "-rohKind") ?? "rock";
            ProceduralAssetKind? parsed = ProceduralAssetFactory.ParseKind(kindToken);
            if (!parsed.HasValue) throw new ArgumentException("Unknown procedural kind '" + kindToken + "'.");
            ProceduralAssetKind kind = parsed.Value;
            int seed = ParseInt(GetArg(args, "-rohSeed"), 1);
            float width = ParseFloat(GetArg(args, "-rohWidth"), 0f);
            float height = ParseFloat(GetArg(args, "-rohHeight"), 0f);
            float depth = ParseFloat(GetArg(args, "-rohDepth"), 0f);
            if (width <= 0f || height <= 0f || depth <= 0f)
            {
                (float w, float h, float d) = DefaultDimensions(kind);
                if (width <= 0f) width = w;
                if (height <= 0f) height = h;
                if (depth <= 0f) depth = d;
            }
            ProceduralAssetOutput output = ProceduralAssetFactory.Generate(new ProceduralAssetSpec
            {
                Kind = kind,
                Biome = GetArg(args, "-rohBiome") ?? "volcanic",
                Race = GetArg(args, "-rohRace") ?? "demon",
                Style = GetArg(args, "-rohStyle") ?? "default",
                Seed = seed,
                Width = width,
                Height = height,
                Depth = depth,
                Complexity = ParseFloat(GetArg(args, "-rohComplexity"), 0.5f),
                LodCount = Mathf.Clamp(ParseInt(GetArg(args, "-rohLods"), 2), 1, 4),
                TextureResolution = Mathf.Clamp(ParseInt(GetArg(args, "-rohTextureResolution"), 64), 8, 256)
            });

            EnsureFolder("Assets/ROH");
            EnsureFolder("Assets/ROH/Generated");
            EnsureFolder(GeneratedRoot);
            string folder = GeneratedRoot + "/" + output.AssetId;
            EnsureFolder(folder);

            // Textures.
            var textureAssets = new List<Texture2D>();
            foreach (ProceduralTextureData tex in output.Textures)
            {
                var texture = new Texture2D(tex.Width, tex.Height, TextureFormat.RGBA32, false);
                texture.name = tex.Name;
                var colors = new Color32[tex.Width * tex.Height];
                for (int i = 0; i < colors.Length; i++)
                {
                    int offset = i * 4;
                    colors[i] = new Color32(tex.Rgba[offset], tex.Rgba[offset + 1], tex.Rgba[offset + 2], tex.Rgba[offset + 3]);
                }
                texture.SetPixels32(colors);
                texture.Apply(false, false);
                string pngPath = folder + "/" + Sanitize(tex.Name) + ".png";
                string fullPngPath = AssetFullPath(pngPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPngPath));
                File.WriteAllBytes(fullPngPath, texture.EncodeToPNG());
                AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceSynchronousImport);
                Texture2D imported = AssetDatabase.LoadAssetAtPath<Texture2D>(pngPath);
                if (imported != null) textureAssets.Add(imported);
                UnityEngine.Object.DestroyImmediate(texture);
            }

            // Material.
            ProceduralMaterialData matData = output.Materials[0];
            Shader shader = Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
            var material = new Material(shader);
            material.name = output.AssetId + "_mat";
            Color baseColor = ParseColor(matData.BaseColorHex);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", baseColor);
            if (material.HasProperty("_Color")) material.SetColor("_Color", baseColor);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", matData.Metallic);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", matData.Smoothness);
            if (matData.EmissionIntensity > 0f)
            {
                Color emission = ParseColor(matData.EmissionColorHex) * matData.EmissionIntensity;
                if (material.HasProperty("_EmissiveColor")) material.SetColor("_EmissiveColor", emission);
                if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", emission);
                material.EnableKeyword("_EMISSION");
                material.EnableKeyword("_EMISSIVE_COLOR");
                material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            if (textureAssets.Count > 0)
            {
                if (material.HasProperty("_BaseColorMap")) material.SetTexture("_BaseColorMap", textureAssets[0]);
                if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", textureAssets[0]);
            }
            if (matData.DoubleSided) material.SetFloat("_DoubleSidedEnable", 1f);
            string materialPath = folder + "/" + output.AssetId + "_mat.mat";
            AssetDatabase.CreateAsset(material, materialPath);

            // Meshes + prefab with LOD group.
            var lodEntries = new List<LOD>();
            var root = new GameObject(output.AssetId);
            for (int level = 0; level < output.Lods.Count; level++)
            {
                ProceduralMeshData src = output.Lods[level];
                Mesh mesh = ToUnityMesh(src, output.AssetId + "_lod" + level);
                string meshPath = folder + "/" + Sanitize(src.Name) + ".asset";
                AssetDatabase.CreateAsset(mesh, meshPath);

                var child = new GameObject("LOD" + level);
                child.transform.SetParent(root.transform, false);
                var filter = child.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                if (level == 0 && output.Collider != null)
                {
                    AddCollider(child, mesh, output.Collider.Kind);
                }
                float transition = level == 0 ? 0.6f : (level == 1 ? 0.18f : (level == 2 ? 0.06f : 0.02f));
                lodEntries.Add(new LOD(transition, new Renderer[] { renderer }));
            }
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(lodEntries.ToArray());
            group.RecalculateBounds();
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, folder + "/" + output.AssetId + ".prefab");
            UnityEngine.Object.DestroyImmediate(root);
            if (prefab == null) throw new InvalidOperationException("Failed to save procedural prefab.");
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            string prefabPath = folder + "/" + output.AssetId + ".prefab";
            var summary = new GenerateSummary
            {
                action = "asset.generateProcedural",
                assetId = output.AssetId,
                prefabPath = prefabPath,
                meshFolder = folder,
                triangles = output.TriangleCount,
                lodCount = output.Lods.Count,
                textureCount = output.Textures.Count,
                materialPath = materialPath,
                colliderKind = output.Collider != null ? output.Collider.Kind : "None",
                addressableAddress = "assets/procedural/" + output.AssetId
            };
            if (!string.IsNullOrEmpty(outputPath))
                WriteSafeOutput(outputPath, JsonUtility.ToJson(summary));
            Debug.Log("[ROH AssetArchitect] " + JsonUtility.ToJson(summary));
        }

        private static void RunBuildBundles(string[] args, string outputPath)
        {
            string platformToken = GetArg(args, "-rohPlatform") ?? PlatformToken(EditorUserBuildSettings.activeBuildTarget);
            BuildTarget target = ParseBuildTarget(platformToken);
            string normalizedPlatform = NormalizeToken(platformToken, "standalone");
            string bundleFolderArg = GetArg(args, "-rohBundleFolder") ?? ("AssetBundles/" + normalizedPlatform);
            string bundleFolder = bundleFolderArg.Replace('\\', '/').TrimEnd('/');
            if (bundleFolder.Contains("..") || bundleFolder.StartsWith("/", StringComparison.Ordinal) ||
                bundleFolder.StartsWith("Assets", StringComparison.Ordinal))
                throw new ArgumentException("'-rohBundleFolder' must be a safe project-relative folder outside Assets/.");

            string generatedRootFull = AssetFullPath(GeneratedRoot);
            if (!Directory.Exists(generatedRootFull))
                throw new InvalidOperationException("No generated procedural assets found under " + GeneratedRoot + ".");
            var builds = new List<AssetBundleBuild>();
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string directory in Directory.GetDirectories(generatedRootFull))
            {
                string assetId = Path.GetFileName(directory);
                // Generated prefabs keep their asset id in the prefab file name.
                string prefabPath = GeneratedRoot + "/" + assetId + "/" + assetId + ".prefab";
                if (!File.Exists(AssetFullPath(prefabPath))) continue;
                string version = "1.0.0";
                string bundleId = "bundle-" + normalizedPlatform + "-" + NormalizeToken(assetId, "asset") + "-" +
                                  NormalizeToken(version, "0");
                builds.Add(new AssetBundleBuild
                {
                    assetBundleName = bundleId + ".bundle",
                    assetNames = new[] { prefabPath }
                });
                metadata[bundleId + ".bundle"] = assetId + "|" + version + "|" + CategoryForAssetId(assetId);
            }
            if (builds.Count == 0)
                throw new InvalidOperationException("No generated procedural prefabs found under " + GeneratedRoot + ".");

            string fullBundleFolder = Path.Combine(ProjectRoot(), bundleFolder);
            Directory.CreateDirectory(fullBundleFolder);
            AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
                fullBundleFolder,
                builds.ToArray(),
                BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.ChunkBasedCompression,
                target);
            if (manifest == null) throw new InvalidOperationException("AssetBundle build failed.");

            var entries = new List<BundleEntryDto>();
            foreach (AssetBundleBuild build in builds)
            {
                string filePath = Path.Combine(fullBundleFolder, build.assetBundleName);
                if (!File.Exists(filePath))
                    throw new InvalidOperationException("Built bundle missing: " + build.assetBundleName);
                string bundleId = build.assetBundleName.Substring(0, build.assetBundleName.Length - ".bundle".Length);
                string[] parts = metadata[build.assetBundleName].Split('|');
                string[] dependencies = manifest.GetAllDependencies(build.assetBundleName);
                for (int i = 0; i < dependencies.Length; i++)
                {
                    if (dependencies[i].EndsWith(".bundle", StringComparison.Ordinal))
                        dependencies[i] = dependencies[i].Substring(0, dependencies[i].Length - ".bundle".Length);
                }
                FileInfo info = new FileInfo(filePath);
                entries.Add(new BundleEntryDto
                {
                    BundleId = bundleId,
                    AssetId = parts[0],
                    AssetVersion = parts[1],
                    Platform = normalizedPlatform,
                    Category = parts[2],
                    BundleHash = Sha256File(filePath),
                    ByteSize = info.Length,
                    Dependencies = dependencies,
                    RemoteUrl = string.Empty,
                    IsPlaceholder = false
                });
            }
            entries.Sort((a, b) => string.CompareOrdinal(a.BundleId, b.BundleId));
            var bundleManifest = new BundleManifestDto
            {
                SchemaVersion = 1,
                Platform = normalizedPlatform,
                UnityVersion = Application.unityVersion,
                GeneratedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Bundles = entries.ToArray()
            };
            string manifestJson = JsonUtility.ToJson(bundleManifest, true);
            string manifestPath = bundleFolder + "/manifest.json";
            WriteSafeOutput(Path.Combine(fullBundleFolder, "manifest.json"), manifestJson);
            if (!string.IsNullOrWhiteSpace(outputPath))
                WriteSafeOutput(outputPath, JsonUtility.ToJson(new BundleSummary
                {
                    action = "asset.buildBundles",
                    platform = normalizedPlatform,
                    bundleFolder = bundleFolder,
                    bundles = entries.Count,
                    manifestPath = manifestPath
                }));
            Debug.Log("[ROH AssetArchitect] " + JsonUtility.ToJson(new BundleSummary
            {
                action = "asset.buildBundles",
                platform = normalizedPlatform,
                bundleFolder = bundleFolder,
                bundles = entries.Count,
                manifestPath = manifestPath
            }));
        }

        private static string PlatformToken(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows64:
                case BuildTarget.StandaloneWindows: return "Windows64";
                case BuildTarget.StandaloneLinux64: return "Linux64";
                case BuildTarget.StandaloneOSX: return "macOS";
                case BuildTarget.Android: return "Android";
                case BuildTarget.iOS: return "iOS";
                case BuildTarget.WebGL: return "WebGL";
                default: return target.ToString();
            }
        }

        private static BuildTarget ParseBuildTarget(string token)
        {
            string normalized = NormalizeToken(token, "linux64");
            switch (normalized)
            {
                case "windows64":
                case "windows":
                case "standalone-windows64": return BuildTarget.StandaloneWindows64;
                case "linux64":
                case "linux":
                case "linux-server":
                case "standalone-linux64": return BuildTarget.StandaloneLinux64;
                case "macos":
                case "osx":
                case "standalone-osx": return BuildTarget.StandaloneOSX;
                case "android": return BuildTarget.Android;
                case "ios": return BuildTarget.iOS;
                case "webgl": return BuildTarget.WebGL;
                default:
                    throw new ArgumentException("Unsupported target platform '" + token + "'.");
            }
        }

        private static string CategoryForAssetId(string assetId)
        {
            string prefix = "roh-proc-";
            if (!assetId.StartsWith(prefix, StringComparison.Ordinal)) return "asset";
            foreach (ProceduralAssetKind kind in Enum.GetValues(typeof(ProceduralAssetKind)))
            {
                string token = ProceduralAssetFactory.KindToken(kind);
                if (assetId.StartsWith(prefix + token + "-", StringComparison.Ordinal))
                    return ProceduralAssetFactory.CategoryFor(kind);
            }
            return "asset";
        }

        private static string NormalizeToken(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            var sb = new StringBuilder();
            bool lastDash = false;
            foreach (char c in value.Trim().ToLowerInvariant())
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (ok) { sb.Append(c); lastDash = false; }
                else if (!lastDash && sb.Length > 0) { sb.Append('-'); lastDash = true; }
            }
            string result = sb.ToString().Trim('-');
            return result.Length == 0 ? fallback : result;
        }

        private static string ProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }

        private static Mesh ToUnityMesh(ProceduralMeshData source, string name)
        {
            var vertices = new List<Vector3>(source.Vertices.Count);
            for (int i = 0; i < source.Vertices.Count; i++)
            {
                ProceduralVector3 v = source.Vertices[i];
                vertices.Add(new Vector3(v.X, v.Y, v.Z));
            }
            var normals = new List<Vector3>(source.Normals.Count);
            for (int i = 0; i < source.Normals.Count; i++)
            {
                ProceduralVector3 n = source.Normals[i];
                normals.Add(new Vector3(n.X, n.Y, n.Z));
            }
            var uvs = new List<Vector2>(source.Uvs.Count);
            for (int i = 0; i < source.Uvs.Count; i++)
            {
                ProceduralVector2 uv = source.Uvs[i];
                uvs.Add(new Vector2(uv.X, uv.Y));
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(source.Triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddCollider(GameObject target, Mesh mesh, string kind)
        {
            if (string.IsNullOrEmpty(kind) || string.Equals(kind, "None", StringComparison.OrdinalIgnoreCase)) return;
            if (string.Equals(kind, "Box", StringComparison.OrdinalIgnoreCase))
            {
                var box = target.AddComponent<BoxCollider>();
                box.center = mesh.bounds.center;
                box.size = mesh.bounds.size;
                return;
            }
            var collider = target.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            collider.convex = string.Equals(kind, "Convex", StringComparison.OrdinalIgnoreCase);
        }

        private static EntryDto ScanPrefab(string path, Dictionary<string, PackLicense> licenseCache)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) return null;
            Renderer[] renderers = prefab.GetComponentsInChildren<Renderer>(true);
            var meshes = new List<Mesh>();
            var materials = new List<Material>();
            var textures = new List<Texture2D>();
            var materialDtos = new List<MaterialDto>();
            var textureDtos = new List<TextureDto>();
            var materialNames = new HashSet<string>(StringComparer.Ordinal);
            var textureNames = new HashSet<string>(StringComparer.Ordinal);
            int triangles = 0;
            int textureResolution = 0;
            Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);
            bool hasBounds = false;
            bool normals = renderers.Length > 0;
            bool uvs = renderers.Length > 0;

            foreach (Renderer renderer in renderers)
            {
                if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; }
                else bounds.Encapsulate(renderer.bounds);
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh != null)
                {
                    if (!meshes.Contains(mesh)) meshes.Add(mesh);
                    triangles += mesh.triangles.Length / 3;
                    if (normals && mesh.normals.Length == 0) normals = false;
                    if (uvs && mesh.uv.Length == 0) uvs = false;
                }
                foreach (Material mat in renderer.sharedMaterials)
                {
                    if (mat == null || !materialNames.Add(mat.name)) continue;
                    materials.Add(mat);
                    materialDtos.Add(DescribeMaterial(mat));
                    foreach (string property in mat.GetTexturePropertyNames())
                    {
                        Texture2D tex = mat.GetTexture(property) as Texture2D;
                        if (tex == null || !textureNames.Add(tex.name)) continue;
                        textures.Add(tex);
                        if (tex.width > textureResolution) textureResolution = tex.width;
                        textureDtos.Add(new TextureDto
                        {
                            Name = tex.name,
                            Width = tex.width,
                            Height = tex.height,
                            Format = "RGBA32",
                            Compression = "BC7",
                            Hash = Sha256File(AssetDatabase.GetAssetPath(tex))
                        });
                    }
                }
            }
            if (materialDtos.Count == 0) return null;

            LODGroup lodGroup = prefab.GetComponentInChildren<LODGroup>(true);
            int[] lodTriangles;
            if (lodGroup != null && lodGroup.GetLODs().Length > 0)
            {
                LOD[] lods = lodGroup.GetLODs();
                var list = new List<int>();
                for (int i = 0; i < lods.Length; i++)
                {
                    int count = 0;
                    foreach (Renderer r in lods[i].renderers)
                    {
                        if (r == null) continue;
                        MeshFilter mf = r.GetComponent<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null) count += mf.sharedMesh.triangles.Length / 3;
                    }
                    list.Add(count > 0 ? count : triangles);
                }
                lodTriangles = list.ToArray();
            }
            else
            {
                lodTriangles = new[] { triangles };
            }
            bool hasColliders = prefab.GetComponentInChildren<Collider>(true) != null;
            PackLicense license = ResolveLicense(path, licenseCache);
            SemanticInfo semantics = Classify(path, prefab.name, textureResolution);
            FileInfo file = new FileInfo(path);
            return new EntryDto
            {
                AssetId = StableAssetId("unity-prefab", path),
                Name = prefab.name,
                Description = "Scanned Unity prefab " + path,
                Path = path,
                Category = semantics.Category,
                Subcategory = semantics.Subcategory,
                Tags = semantics.Tags,
                Biomes = semantics.Biomes,
                Races = semantics.Races,
                Styles = semantics.Styles,
                Width = Math.Max(0.01f, bounds.size.x),
                Height = Math.Max(0.01f, bounds.size.y),
                Depth = Math.Max(0.01f, bounds.size.z),
                Triangles = Math.Max(0, triangles),
                Materials = materialDtos.ToArray(),
                Textures = textureDtos.ToArray(),
                LodTriangles = lodTriangles,
                HasColliders = hasColliders,
                Dependencies = Array.Empty<string>(),
                Origin = license.Origin,
                LicenseId = license.LicenseId,
                Attribution = license.Attribution,
                RedistributionAllowed = license.RedistributionAllowed,
                Version = "1.0.0",
                AddressableAddress = string.Empty,
                HasValidNormals = normals,
                HasValidUvs = uvs,
                Sha256 = Sha256File(path),
                FileSize = file.Exists ? file.Length : 0,
                ContentFiles = Array.Empty<string>(),
                HasEmbeddedScripts = false
            };
        }

        private static EntryDto ScanMaterial(string path, Dictionary<string, PackLicense> licenseCache)
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) return null;
            MaterialDto dto = DescribeMaterial(material);
            var textureDtos = new List<TextureDto>();
            foreach (string property in material.GetTexturePropertyNames())
            {
                Texture2D tex = material.GetTexture(property) as Texture2D;
                if (tex == null) continue;
                textureDtos.Add(new TextureDto
                {
                    Name = tex.name,
                    Width = tex.width,
                    Height = tex.height,
                    Format = "RGBA32",
                    Compression = "BC7",
                    Hash = Sha256File(AssetDatabase.GetAssetPath(tex))
                });
                if (dto.TextureResolution < tex.width) dto.TextureResolution = tex.width;
            }
            PackLicense license = ResolveLicense(path, licenseCache);
            SemanticInfo semantics = Classify(path, material.name, dto.TextureResolution);
            if (semantics.Category == "prop") { semantics.Category = "material"; semantics.Subcategory = "material"; }
            FileInfo file = new FileInfo(path);
            return new EntryDto
            {
                AssetId = StableAssetId("unity-material", path),
                Name = material.name,
                Description = "Scanned Unity material " + path,
                Path = path,
                Category = semantics.Category,
                Subcategory = semantics.Subcategory,
                Tags = semantics.Tags,
                Biomes = semantics.Biomes,
                Races = semantics.Races,
                Styles = semantics.Styles,
                Width = 1f,
                Height = 1f,
                Depth = 1f,
                Triangles = 1,
                Materials = new[] { dto },
                Textures = textureDtos.ToArray(),
                LodTriangles = new[] { 1 },
                HasColliders = false,
                Dependencies = Array.Empty<string>(),
                Origin = license.Origin,
                LicenseId = license.LicenseId,
                Attribution = license.Attribution,
                RedistributionAllowed = license.RedistributionAllowed,
                Version = "1.0.0",
                AddressableAddress = string.Empty,
                HasValidNormals = true,
                HasValidUvs = true,
                Sha256 = Sha256File(path),
                FileSize = file.Exists ? file.Length : 0,
                ContentFiles = Array.Empty<string>(),
                HasEmbeddedScripts = false
            };
        }

        private static MaterialDto DescribeMaterial(Material material)
        {
            Color baseColor = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor") :
                material.HasProperty("_Color") ? material.GetColor("_Color") : Color.gray;
            Color emission = material.HasProperty("_EmissiveColor") ? material.GetColor("_EmissiveColor") :
                material.HasProperty("_EmissionColor") ? material.GetColor("_EmissionColor") : Color.black;
            float metallic = material.HasProperty("_Metallic") ? material.GetFloat("_Metallic") : 0f;
            float smoothness = material.HasProperty("_Smoothness") ? material.GetFloat("_Smoothness") :
                material.HasProperty("_Glossiness") ? material.GetFloat("_Glossiness") : 0.35f;
            string shader = material.shader != null ? material.shader.name : "Unknown";
            return new MaterialDto
            {
                Name = material.name,
                Shader = shader,
                BaseColorHex = "#" + ColorUtility.ToHtmlStringRGB(baseColor),
                Metallic = Mathf.Clamp01(metallic),
                Smoothness = Mathf.Clamp01(smoothness),
                EmissionColorHex = "#" + ColorUtility.ToHtmlStringRGB(emission),
                EmissionIntensity = emission.maxColorComponent > 0.001f ? emission.maxColorComponent : 0f,
                DoubleSided = material.HasProperty("_DoubleSidedEnable") && material.GetFloat("_DoubleSidedEnable") > 0.5f,
                Compression = "BC7"
            };
        }

        private sealed class PackLicense
        {
            public string Origin;
            public string LicenseId;
            public string Attribution;
            public bool RedistributionAllowed;
        }

        private static PackLicense ResolveLicense(string assetPath, Dictionary<string, PackLicense> cache)
        {
            string[] parts = assetPath.Replace('\\', '/').Split('/');
            string pack = parts.Length > 1 ? parts[1] : "Assets";
            if (pack == "_ROH")
            {
                return new PackLicense
                {
                    Origin = "ROH",
                    LicenseId = "ROH-Original",
                    Attribution = "ROH original project asset",
                    RedistributionAllowed = true
                };
            }
            if (cache.TryGetValue(pack, out PackLicense cached)) return cached;
            string packDir = "Assets/" + pack;
            string evidence = string.Empty;
            if (Directory.Exists(packDir))
            {
                try
                {
                    foreach (string file in Directory.GetFiles(packDir))
                    {
                        string name = Path.GetFileName(file).ToLowerInvariant();
                        if (name.StartsWith("readme") || name.StartsWith("license") || name.StartsWith("licence"))
                        {
                            evidence = file.Replace('\\', '/');
                            break;
                        }
                    }
                }
                catch
                {
                    // Keep unknown license when the pack directory cannot be inspected.
                }
            }
            var license = new PackLicense
            {
                Origin = pack,
                LicenseId = "ThirdParty-Unverified",
                Attribution = string.IsNullOrEmpty(evidence)
                    ? "Third-party pack '" + pack + "'; redistribution rights not verified."
                    : "Third-party pack '" + pack + "'; see " + evidence + "; redistribution rights not verified.",
                RedistributionAllowed = false
            };
            cache[pack] = license;
            return license;
        }

        private sealed class SemanticInfo
        {
            public string Category;
            public string Subcategory;
            public string[] Tags;
            public string[] Biomes;
            public string[] Races;
            public string[] Styles;
        }

        private static SemanticInfo Classify(string path, string name, int textureResolution)
        {
            string text = (path + " " + name).ToLowerInvariant();
            var tags = new HashSet<string>(StringComparer.Ordinal);
            var biomes = new HashSet<string>(StringComparer.Ordinal);
            var races = new HashSet<string>(StringComparer.Ordinal);
            var styles = new HashSet<string>(StringComparer.Ordinal);
            string category = "prop";
            string subcategory = "prop";

            if (ContainsAny(text, "lava", "magma")) { category = "lava"; subcategory = "lava"; tags.Add("lava"); tags.Add("magma"); biomes.Add("volcanic"); }
            else if (ContainsAny(text, "volcano", "crater")) { category = "terrain_feature"; subcategory = "volcano"; tags.Add("volcanic"); biomes.Add("volcanic"); }
            else if (ContainsAny(text, "rock", "boulder", "stone", "cliff", "pebble")) { category = "rock"; subcategory = "rock"; tags.Add("rock"); tags.Add("stone"); }
            else if (ContainsAny(text, "stump", "root")) { category = "vegetation"; subcategory = "roots"; tags.Add("vegetation"); tags.Add("roots"); biomes.Add("forest"); }
            else if (ContainsAny(text, "tree", "palm", "conifer", "forest")) { category = "vegetation"; subcategory = "tree"; tags.Add("vegetation"); tags.Add("tree"); biomes.Add("forest"); }
            else if (ContainsAny(text, "bush", "shrub", "plant", "grass", "flower")) { category = "vegetation"; subcategory = "bush"; tags.Add("vegetation"); tags.Add("plant"); biomes.Add("forest"); }
            else if (ContainsAny(text, "bridge")) { category = "infrastructure"; subcategory = "bridge"; tags.Add("infrastructure"); tags.Add("bridge"); }
            else if (ContainsAny(text, "road", "path")) { category = "infrastructure"; subcategory = "road"; tags.Add("infrastructure"); tags.Add("road"); }
            else if (ContainsAny(text, "house", "building", "castle", "tower", "wall", "fort", "gate", "rampart"))
            {
                category = "architecture";
                subcategory = ContainsAny(text, "house", "building") ? "house" :
                    ContainsAny(text, "tower") ? "tower" :
                    ContainsAny(text, "wall", "rampart") ? "wall" : "building";
                tags.Add("architecture"); tags.Add("structure");
            }
            else if (text.EndsWith(".mat", StringComparison.Ordinal) || ContainsAny(text, "material", "texture", "ground"))
            {
                category = "material"; subcategory = "material"; tags.Add("material"); tags.Add("pbr");
            }

            if (ContainsAny(text, "volcan", "obsidian", "basalt", "magma", "lava")) { tags.Add("volcanic"); tags.Add("obsidian"); biomes.Add("volcanic"); styles.Add("obsidian"); }
            if (ContainsAny(text, "demon", "hell", "infernal")) { races.Add("demon"); tags.Add("demon"); }
            if (ContainsAny(text, "elf", "elven", "wood", "lush")) { races.Add("elven"); tags.Add("elven"); }
            if (ContainsAny(text, "dwarf", "dwarven", "stone", "forge", "mine")) { races.Add("dwarven"); tags.Add("dwarven"); }
            if (ContainsAny(text, "human", "medieval", "castle", "village", "farm")) { races.Add("human"); tags.Add("human"); styles.Add("medieval"); }
            if (ContainsAny(text, "forest", "tree", "palm", "plant", "bush", "grass")) { tags.Add("organic"); biomes.Add("forest"); }
            if (ContainsAny(text, "desert", "sand", "cactus")) { biomes.Add("desert"); }
            if (ContainsAny(text, "snow", "ice", "frost")) { biomes.Add("snow"); }
            if (textureResolution >= 2048) tags.Add("high-res");
            tags.Add("unity");
            if (category == "prop")
            {
                tags.Add("existing");
            }
            return new SemanticInfo
            {
                Category = category,
                Subcategory = subcategory,
                Tags = new List<string>(tags).ToArray(),
                Biomes = new List<string>(biomes).ToArray(),
                Races = new List<string>(races).ToArray(),
                Styles = new List<string>(styles).ToArray()
            };
        }

        private static bool ContainsAny(string text, params string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
                if (text.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static string StableAssetId(string prefix, string path)
        {
            string token = Sanitize(Path.GetFileNameWithoutExtension(path));
            string hash = Sha256Text(path).Substring(0, 10);
            string id = prefix + "-" + token + "-" + hash;
            return id.Length <= 90 ? id : id.Substring(0, 90);
        }

        private static string Sha256File(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new string('0', 64);
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string Sha256Text(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static bool IsScannablePath(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal)) return false;
            if (path.Contains("..")) return false;
            if (path.StartsWith("Assets/Plugins/", StringComparison.Ordinal)) return false;
            if (path.StartsWith("Assets/NuGet/", StringComparison.Ordinal)) return false;
            if (path.StartsWith("Assets/ThirdParty/", StringComparison.Ordinal)) return false;
            if (path.StartsWith("Assets/ROH/Generated/", StringComparison.Ordinal)) return false;
            return path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                   path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafeDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string normalized = path.Replace('\\', '/').TrimEnd('/');
            if (!normalized.StartsWith("Assets", StringComparison.Ordinal)) return false;
            if (normalized.Contains("..")) return false;
            return normalized == "Assets" || normalized.StartsWith("Assets/", StringComparison.Ordinal);
        }

        private static string AssetFullPath(string assetPath)
        {
            return Path.Combine(ProjectRoot(), assetPath.Replace('\\', '/'));
        }

        private static void EnsureFolder(string path)
        {
            string normalized = path.Replace('\\', '/').TrimEnd('/');
            if (normalized == "Assets" || AssetDatabase.IsValidFolder(normalized)) return;
            string parent = Path.GetDirectoryName(normalized).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(normalized));
        }

        private static void WriteSafeOutput(string outputPath, string content)
        {
            if (string.IsNullOrWhiteSpace(outputPath)) return;
            string full = Path.GetFullPath(outputPath);
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (!full.StartsWith(projectRoot, StringComparison.Ordinal) &&
                !full.StartsWith(tempRoot, StringComparison.Ordinal))
                throw new ArgumentException("'-rohOutput' must point inside the Unity project or system temp directory.");
            string directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(full, content);
        }

        private static (float Width, float Height, float Depth) DefaultDimensions(ProceduralAssetKind kind)
        {
            switch (kind)
            {
                case ProceduralAssetKind.Rock: return (2.4f, 1.8f, 2.2f);
                case ProceduralAssetKind.Mineral: return (1.6f, 2.4f, 1.6f);
                case ProceduralAssetKind.Tree: return (4.5f, 7f, 4.5f);
                case ProceduralAssetKind.Bush: return (2f, 1.4f, 2f);
                case ProceduralAssetKind.Roots: return (3f, 1.4f, 3f);
                case ProceduralAssetKind.Plant: return (1.2f, 1.5f, 1.2f);
                case ProceduralAssetKind.Volcano: return (40f, 18f, 40f);
                case ProceduralAssetKind.Crater: return (24f, 6f, 24f);
                case ProceduralAssetKind.LavaRiver: return (24f, 0.6f, 6f);
                case ProceduralAssetKind.LavaLake: return (18f, 0.5f, 18f);
                case ProceduralAssetKind.Road: return (24f, 0.2f, 5f);
                case ProceduralAssetKind.Bridge: return (18f, 4f, 5f);
                case ProceduralAssetKind.Cave: return (14f, 5f, 5f);
                case ProceduralAssetKind.Tunnel: return (14f, 4f, 4f);
                case ProceduralAssetKind.Wall: return (4f, 3f, 1f);
                case ProceduralAssetKind.Floor: return (4f, 0.3f, 4f);
                case ProceduralAssetKind.Roof: return (4f, 1.8f, 4f);
                case ProceduralAssetKind.Tower: return (5f, 10f, 5f);
                case ProceduralAssetKind.Rampart: return (8f, 4f, 1.2f);
                case ProceduralAssetKind.House: return (8f, 5.5f, 8f);
                case ProceduralAssetKind.GroundMaterial: return (16f, 0.05f, 16f);
                case ProceduralAssetKind.Texture: return (4f, 0.05f, 4f);
                default: return (2f, 2f, 2f);
            }
        }

        private static Color ParseColor(string hex)
        {
            return !string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out Color color) ? color : Color.gray;
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "asset";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value.ToLowerInvariant())
                sb.Append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ? c : '-');
            string result = sb.ToString().Trim('-');
            while (result.Contains("--")) result = result.Replace("--", "-");
            return result.Length == 0 ? "asset" : result;
        }

        private static string GetArg(string[] args, string flag)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], flag, StringComparison.Ordinal))
                    return args[i + 1];
            return null;
        }

        private static int ParseInt(string value, int fallback)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : fallback;
        }

        private static float ParseFloat(string value, float fallback)
        {
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ? parsed : fallback;
        }
    }
}
