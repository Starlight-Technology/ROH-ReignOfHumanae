#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    /// <summary>
    /// Deterministic procedural asset generator used by ROH.WorldBuilder and by
    /// server-side Asset Architect pipeline/validation. Every output is a pure
    /// function of the request spec (seed, dimensions, biome/race/style).
    /// </summary>
    public static class ProceduralAssetFactory
    {
        public static ProceduralAssetOutput Generate(ProceduralAssetSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            spec.Validate();

            string kindToken = KindToken(spec.Kind);
            string biome = NormalizeToken(spec.Biome, "temperate");
            string race = NormalizeToken(spec.Race, "human");
            string style = NormalizeToken(spec.Style, "default");
            string identityKey = string.Join("|", kindToken, spec.Seed.ToString(), biome, race, style,
                spec.Width.ToString("0.###"), spec.Height.ToString("0.###"), spec.Depth.ToString("0.###"));
            uint identityHash = Fnv1a(identityKey);

            ProceduralAssetOutput output = new ProceduralAssetOutput
            {
                GeneratorId = "ROH.WorldBuilder.Procedural." + kindToken + ".v1",
                AssetId = Truncate("roh-proc-" + kindToken + "-" + spec.Seed + "-" + identityHash.ToString("x8"), 64),
                Name = TitleCase(spec.Style) + " " + TitleCase(kindToken) + " (" + TitleCase(biome) + ")",
                Category = CategoryFor(spec.Kind),
                Subcategory = kindToken,
                Width = spec.Width * spec.Scale,
                Height = spec.Height * spec.Scale,
                Depth = spec.Depth * spec.Scale,
                Origin = "ROH.WorldBuilder.Procedural",
                LicenseId = "ROH-Original",
                Attribution = "Generated deterministically by ROH.WorldBuilder",
                Version = "1.0.0"
            };

            output.Description = "Deterministic " + kindToken + " generated for " + race + "/" + biome +
                                 " style '" + style + "' (seed " + spec.Seed + ").";
            output.SemanticTags.AddRange(BuildTags(spec.Kind, kindToken, biome, race, style));
            output.CompatibleBiomes.Add(biome);
            output.CompatibleRaces.Add(race);
            output.CompatibleStyles.Add(style);
            foreach (string styleToken in style.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries))
                if (!output.CompatibleStyles.Contains(styleToken)) output.CompatibleStyles.Add(styleToken);

            bool wantsTextures = spec.Kind == ProceduralAssetKind.GroundMaterial ||
                                 spec.Kind == ProceduralAssetKind.Texture ||
                                 spec.Kind == ProceduralAssetKind.LavaLake ||
                                 spec.Kind == ProceduralAssetKind.LavaRiver;
            string textureSetId = string.Empty;
            if (wantsTextures)
            {
                textureSetId = "tex-" + kindToken + "-" + identityHash.ToString("x8");
                int res = Math.Clamp(spec.TextureResolution, 8, 256);
                output.Textures.AddRange(CreateTextureSet(textureSetId, spec.Kind, biome, race, style, spec.Seed, res));
            }

            ProceduralMaterialData material = CreateMaterial(kindToken, spec.Kind, biome, race, style, textureSetId);
            output.Materials.Add(material);

            int lodCount = Math.Clamp(spec.LodCount, 1, 4);
            for (int lod = 0; lod < lodCount; lod++)
            {
                float detailScale = lod == 0 ? 1f : (lod == 1 ? 0.6f : (lod == 2 ? 0.4f : 0.28f));
                ProceduralMeshBuilder builder = new ProceduralMeshBuilder(kindToken + "_lod" + lod);
                BuildGeometry(builder, spec, lod == 0 ? 1f : detailScale, biome, race, style);
                ProceduralMeshData mesh = builder.Build();
                output.Lods.Add(mesh);
                if (lod == 0)
                {
                    output.TriangleCount = mesh.TriangleCount;
                    output.HasValidNormals = mesh.HasValidNormals();
                    output.HasValidUvs = mesh.HasValidUvs();
                }
            }

            output.Collider = new ProceduralColliderInfo(ColliderFor(spec.Kind));
            return output;
        }

        public static string KindToken(ProceduralAssetKind kind)
        {
            switch (kind)
            {
                case ProceduralAssetKind.Rock: return "rock";
                case ProceduralAssetKind.Mineral: return "mineral";
                case ProceduralAssetKind.Tree: return "tree";
                case ProceduralAssetKind.Bush: return "bush";
                case ProceduralAssetKind.Roots: return "roots";
                case ProceduralAssetKind.Plant: return "plant";
                case ProceduralAssetKind.Volcano: return "volcano";
                case ProceduralAssetKind.Crater: return "crater";
                case ProceduralAssetKind.LavaRiver: return "lava-river";
                case ProceduralAssetKind.LavaLake: return "lava-lake";
                case ProceduralAssetKind.Road: return "road";
                case ProceduralAssetKind.Bridge: return "bridge";
                case ProceduralAssetKind.Cave: return "cave";
                case ProceduralAssetKind.Tunnel: return "tunnel";
                case ProceduralAssetKind.Wall: return "wall";
                case ProceduralAssetKind.Floor: return "floor";
                case ProceduralAssetKind.Roof: return "roof";
                case ProceduralAssetKind.Tower: return "tower";
                case ProceduralAssetKind.Rampart: return "rampart";
                case ProceduralAssetKind.House: return "house";
                case ProceduralAssetKind.GroundMaterial: return "ground-material";
                case ProceduralAssetKind.Texture: return "texture";
                default: return "asset";
            }
        }

        public static string CategoryFor(ProceduralAssetKind kind)
        {
            switch (kind)
            {
                case ProceduralAssetKind.Rock:
                case ProceduralAssetKind.Mineral: return "rock";
                case ProceduralAssetKind.Tree:
                case ProceduralAssetKind.Bush:
                case ProceduralAssetKind.Roots:
                case ProceduralAssetKind.Plant: return "vegetation";
                case ProceduralAssetKind.Volcano:
                case ProceduralAssetKind.Crater:
                case ProceduralAssetKind.Cave:
                case ProceduralAssetKind.Tunnel: return "terrain_feature";
                case ProceduralAssetKind.LavaRiver:
                case ProceduralAssetKind.LavaLake: return "lava";
                case ProceduralAssetKind.Road:
                case ProceduralAssetKind.Bridge: return "infrastructure";
                case ProceduralAssetKind.Wall:
                case ProceduralAssetKind.Floor:
                case ProceduralAssetKind.Roof:
                case ProceduralAssetKind.Tower:
                case ProceduralAssetKind.Rampart:
                case ProceduralAssetKind.House: return "architecture";
                case ProceduralAssetKind.GroundMaterial:
                case ProceduralAssetKind.Texture: return "material";
                default: return "asset";
            }
        }

        public static ProceduralAssetKind? ParseKind(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            string t = NormalizeToken(token, string.Empty);
            switch (t)
            {
                case "rock":
                case "boulder": return ProceduralAssetKind.Rock;
                case "mineral":
                case "ore":
                case "crystal": return ProceduralAssetKind.Mineral;
                case "tree": return ProceduralAssetKind.Tree;
                case "bush":
                case "shrub": return ProceduralAssetKind.Bush;
                case "roots":
                case "root": return ProceduralAssetKind.Roots;
                case "plant":
                case "volcanic-plant":
                case "volcanic-shrub": return ProceduralAssetKind.Plant;
                case "volcano": return ProceduralAssetKind.Volcano;
                case "crater": return ProceduralAssetKind.Crater;
                case "lava-river":
                case "lava-flow":
                case "lava": return ProceduralAssetKind.LavaRiver;
                case "lava-lake": return ProceduralAssetKind.LavaLake;
                case "road": return ProceduralAssetKind.Road;
                case "bridge": return ProceduralAssetKind.Bridge;
                case "cave": return ProceduralAssetKind.Cave;
                case "tunnel": return ProceduralAssetKind.Tunnel;
                case "wall": return ProceduralAssetKind.Wall;
                case "floor": return ProceduralAssetKind.Floor;
                case "roof": return ProceduralAssetKind.Roof;
                case "tower": return ProceduralAssetKind.Tower;
                case "rampart": return ProceduralAssetKind.Rampart;
                case "house":
                case "building": return ProceduralAssetKind.House;
                case "ground-material":
                case "ground":
                case "ground-material-volcanic": return ProceduralAssetKind.GroundMaterial;
                case "texture":
                case "material": return ProceduralAssetKind.Texture;
                default: return null;
            }
        }

        private static void BuildGeometry(ProceduralMeshBuilder builder, ProceduralAssetSpec spec, float detail, string biome, string race, string style)
        {
            float w = spec.Width * spec.Scale;
            float h = spec.Height * spec.Scale;
            float d = spec.Depth * spec.Scale;
            int baseSegments = Math.Max(4, (int)Math.Round((8 + spec.Complexity * 10) * detail));
            int baseRings = Math.Max(3, (int)Math.Round((5 + spec.Complexity * 5) * detail));
            int sides = Math.Max(4, (int)Math.Round((8 + spec.Complexity * 8) * detail));

            switch (spec.Kind)
            {
                case ProceduralAssetKind.Rock:
                    AddDisplacedEllipsoid(builder, 0f, h * 0.5f, 0f, w * 0.5f, h * 0.5f, d * 0.5f, baseSegments, baseRings, spec.Seed, 0.18f);
                    break;

                case ProceduralAssetKind.Mineral:
                    AddDisplacedEllipsoid(builder, 0f, h * 0.25f, 0f, w * 0.42f, h * 0.22f, d * 0.42f, baseSegments, baseRings, spec.Seed, 0.12f);
                    builder.AddCone(0f, h * 0.25f, 0f, Math.Max(0.05f, w * 0.14f), h * 0.75f, Math.Max(4, sides - 2));
                    builder.AddCone(w * 0.22f, h * 0.2f, d * 0.1f, Math.Max(0.04f, w * 0.09f), h * 0.5f, Math.Max(4, sides - 3));
                    builder.AddCone(-w * 0.2f, h * 0.2f, -d * 0.12f, Math.Max(0.04f, w * 0.08f), h * 0.42f, Math.Max(4, sides - 3));
                    break;

                case ProceduralAssetKind.Tree:
                    AddTree(builder, w, h, d, spec.Seed, sides, detail, biome, style);
                    break;

                case ProceduralAssetKind.Bush:
                    AddDisplacedEllipsoid(builder, 0f, h * 0.45f, 0f, w * 0.5f, h * 0.45f, d * 0.5f, baseSegments, baseRings, spec.Seed, 0.16f);
                    AddDisplacedEllipsoid(builder, w * 0.22f, h * 0.38f, d * 0.12f, w * 0.3f, h * 0.34f, d * 0.3f, Math.Max(4, baseSegments - 2), Math.Max(3, baseRings - 1), spec.Seed + 17, 0.12f);
                    AddDisplacedEllipsoid(builder, -w * 0.2f, h * 0.34f, -d * 0.14f, w * 0.28f, h * 0.3f, d * 0.28f, Math.Max(4, baseSegments - 2), Math.Max(3, baseRings - 1), spec.Seed + 31, 0.12f);
                    break;

                case ProceduralAssetKind.Roots:
                    AddRootTube(builder, -w * 0.5f, 0f, -d * 0.25f, h * 0.45f, spec.Seed, sides);
                    AddRootTube(builder, w * 0.5f, 0f, -d * 0.2f, h * 0.4f, spec.Seed + 3, sides);
                    AddRootTube(builder, -w * 0.35f, 0f, d * 0.45f, h * 0.38f, spec.Seed + 7, sides);
                    AddRootTube(builder, w * 0.4f, 0f, d * 0.4f, h * 0.35f, spec.Seed + 11, sides);
                    break;

                case ProceduralAssetKind.Plant:
                    AddPlant(builder, w, h, d, spec.Seed, sides);
                    break;

                case ProceduralAssetKind.Volcano:
                    AddVolcanicCone(builder, w, h, d, spec.Seed, sides, rimFactor: 0.82f, craterFloorFactor: 0.66f, craterRadiusFactor: 0.2f);
                    break;

                case ProceduralAssetKind.Crater:
                    AddVolcanicCone(builder, w, h, d, spec.Seed, sides, rimFactor: 0.58f, craterFloorFactor: 0.22f, craterRadiusFactor: 0.26f);
                    break;

                case ProceduralAssetKind.LavaRiver:
                    AddLavaRibbon(builder, w, d, h, spec.Seed);
                    break;

                case ProceduralAssetKind.LavaLake:
                    AddLavaDisc(builder, w, h, d, spec.Seed, sides);
                    break;

                case ProceduralAssetKind.Road:
                    AddRoad(builder, w, h, d);
                    break;

                case ProceduralAssetKind.Bridge:
                    AddBridge(builder, w, h, d);
                    break;

                case ProceduralAssetKind.Cave:
                case ProceduralAssetKind.Tunnel:
                    AddTunnel(builder, w, h, d, spec.Seed, Math.Max(5, sides / 2 + 2), spec.Kind == ProceduralAssetKind.Cave);
                    break;

                case ProceduralAssetKind.Wall:
                    AddWall(builder, w, h, d, crenellated: false);
                    break;

                case ProceduralAssetKind.Rampart:
                    AddWall(builder, w, h, d, crenellated: true);
                    break;

                case ProceduralAssetKind.Floor:
                    builder.AddBox(-w * 0.5f, 0f, -d * 0.5f, w * 0.5f, h, d * 0.5f);
                    break;

                case ProceduralAssetKind.Roof:
                    builder.AddPitchedRoof(w, d, h, 0f, Math.Min(w, d) * 0.04f);
                    break;

                case ProceduralAssetKind.Tower:
                    builder.AddCylinder(0f, 0f, 0f, Math.Min(w, d) * 0.42f, Math.Min(w, d) * 0.36f, h * 0.78f, sides);
                    for (int i = 0; i < 4; i++)
                    {
                        double angle = Math.PI * 2.0 * i / 4.0;
                        float c = (float)Math.Cos(angle) * Math.Min(w, d) * 0.24f;
                        float s = (float)Math.Sin(angle) * Math.Min(w, d) * 0.24f;
                        builder.AddBox(c - Math.Min(w, d) * 0.08f, h * 0.78f, s - Math.Min(w, d) * 0.08f,
                            c + Math.Min(w, d) * 0.08f, h * 0.9f, s + Math.Min(w, d) * 0.08f);
                    }
                    builder.AddCone(0f, h * 0.86f, 0f, Math.Min(w, d) * 0.32f, h * 0.14f, sides);
                    break;

                case ProceduralAssetKind.House:
                    AddHouse(builder, w, h, d, sides);
                    break;

                case ProceduralAssetKind.GroundMaterial:
                case ProceduralAssetKind.Texture:
                    builder.AddQuad(
                        new ProceduralVector3(-w * 0.5f, 0f, d * 0.5f),
                        new ProceduralVector3(w * 0.5f, 0f, d * 0.5f),
                        new ProceduralVector3(w * 0.5f, 0f, -d * 0.5f),
                        new ProceduralVector3(-w * 0.5f, 0f, -d * 0.5f));
                    break;

                default:
                    builder.AddBox(-w * 0.5f, 0f, -d * 0.5f, w * 0.5f, h, d * 0.5f);
                    break;
            }
        }

        private static void AddDisplacedEllipsoid(
            ProceduralMeshBuilder builder,
            float cx, float cy, float cz,
            float rx, float ry, float rz,
            int segments, int rings,
            int seed, float noiseAmount)
        {
            builder.AddUvSphere(cx, cy, cz, rx, ry, rz, segments, rings, (p, index) =>
            {
                float qx = (float)Math.Round(p.X, 2);
                float qy = (float)Math.Round(p.Y, 2);
                float qz = (float)Math.Round(p.Z, 2);
                float n = Hash01(seed, qx, qy, qz);
                float factor = 1f + (n - 0.5f) * 2f * noiseAmount;
                float x = cx + (p.X - cx) * factor;
                float y = cy + (p.Y - cy) * factor;
                float z = cz + (p.Z - cz) * factor;
                if (y < 0f) y = 0f;
                return new ProceduralVector3(x, y, z);
            });
        }

        private static void AddTree(ProceduralMeshBuilder builder, float w, float h, float d, int seed, int sides, float detail, string biome, string style)
        {
            float trunkRadius = Math.Max(0.08f, Math.Min(w, d) * 0.07f);
            float trunkHeight = h * (IsVolcanic(biome, style) ? 0.76f : 0.62f);
            builder.AddCylinder(0f, 0f, 0f, trunkRadius, trunkRadius * 0.62f, trunkHeight, Math.Max(4, sides - 2));

            if (IsVolcanic(biome, style))
            {
                // Charred volcanic tree: jagged sparse branches, minimal canopy.
                builder.AddTube(new List<ProceduralVector3>
                {
                    new ProceduralVector3(0f, trunkHeight * 0.72f, 0f),
                    new ProceduralVector3(w * 0.22f, trunkHeight * 0.88f, d * 0.08f),
                    new ProceduralVector3(w * 0.38f, trunkHeight * 1.02f, d * 0.14f)
                }, Math.Max(0.04f, trunkRadius * 0.4f), Math.Max(4, sides - 2));
                builder.AddTube(new List<ProceduralVector3>
                {
                    new ProceduralVector3(0f, trunkHeight * 0.64f, 0f),
                    new ProceduralVector3(-w * 0.2f, trunkHeight * 0.82f, -d * 0.12f),
                    new ProceduralVector3(-w * 0.33f, trunkHeight * 0.96f, -d * 0.2f)
                }, Math.Max(0.04f, trunkRadius * 0.35f), Math.Max(4, sides - 2));
            }
            else
            {
                int canopyCount = detail < 0.7f ? 1 : 3;
                float canopyY = trunkHeight + h * 0.2f;
                float canopyR = Math.Min(w, d) * 0.34f;
                AddDisplacedEllipsoid(builder, 0f, canopyY, 0f, canopyR, h * 0.28f, canopyR, 7, 4, seed + 5, 0.14f);
                if (canopyCount >= 3)
                {
                    AddDisplacedEllipsoid(builder, w * 0.2f, canopyY - h * 0.03f, d * 0.1f, canopyR * 0.7f, h * 0.2f, canopyR * 0.7f, 6, 3, seed + 11, 0.12f);
                    AddDisplacedEllipsoid(builder, -w * 0.18f, canopyY + h * 0.03f, -d * 0.08f, canopyR * 0.65f, h * 0.19f, canopyR * 0.65f, 6, 3, seed + 19, 0.12f);
                }
            }
        }

        private static void AddRootTube(ProceduralMeshBuilder builder, float endX, float baseY, float endZ, float archHeight, int seed, int sides)
        {
            List<ProceduralVector3> points = new List<ProceduralVector3>();
            for (int i = 0; i <= 4; i++)
            {
                float t = i / 4f;
                float x = endX * t;
                float z = endZ * t;
                float y = baseY + (float)Math.Sin(t * Math.PI) * archHeight + Hash01(seed, t, 0f, 0f) * 0.05f;
                points.Add(new ProceduralVector3(x, Math.Max(baseY, y), z));
            }
            builder.AddTube(points, Math.Max(0.03f, archHeight * 0.12f), Math.Max(4, sides - 3));
        }

        private static void AddPlant(ProceduralMeshBuilder builder, float w, float h, float d, int seed, int sides)
        {
            int blades = Math.Max(3, Math.Min(8, sides - 2));
            for (int i = 0; i < blades; i++)
            {
                double angle = Math.PI * 2.0 * i / blades;
                float c = (float)Math.Cos(angle);
                float s = (float)Math.Sin(angle);
                float lean = 0.25f + Hash01(seed + i, i, 1f, 2f) * 0.3f;
                ProceduralVector3 p0 = new ProceduralVector3(0f, 0f, 0f);
                ProceduralVector3 p1 = new ProceduralVector3(c * w * 0.15f, h * 0.55f, s * d * 0.15f);
                ProceduralVector3 p2 = new ProceduralVector3(c * w * lean, h * 0.8f, s * d * lean);
                List<ProceduralVector3> stem = new List<ProceduralVector3> { p0, p1, p2 };
                builder.AddTube(stem, Math.Max(0.02f, Math.Min(w, d) * 0.03f), 4);
                ProceduralVector3 side = new ProceduralVector3(-s, 0f, c) * (Math.Min(w, d) * 0.12f);
                builder.AddQuad(p1, p1 + side, p2 + side, p2);
            }
        }

        private static void AddVolcanicCone(
            ProceduralMeshBuilder builder,
            float w, float h, float d,
            int seed, int sides,
            float rimFactor, float craterFloorFactor, float craterRadiusFactor)
        {
            int count = Math.Max(6, sides);
            float rx = w * 0.5f;
            float rz = d * 0.5f;
            int baseStart = builder.VertexCount;
            for (int i = 0; i < count; i++)
            {
                double a = Math.PI * 2.0 * i / count;
                float c = (float)Math.Cos(a);
                float s = (float)Math.Sin(a);
                float n = 1f + (Hash01(seed, i, 1f, 2f) - 0.5f) * 0.16f;
                builder.AddVertex(new ProceduralVector3(c * rx * n, 0f, s * rz * n));
            }
            int rimStart = builder.VertexCount;
            for (int i = 0; i < count; i++)
            {
                double a = Math.PI * 2.0 * i / count;
                float c = (float)Math.Cos(a);
                float s = (float)Math.Sin(a);
                float n = 1f + (Hash01(seed, i, 3f, 4f) - 0.5f) * 0.14f;
                builder.AddVertex(new ProceduralVector3(c * rx * craterRadiusFactor * n, h * rimFactor, s * rz * craterRadiusFactor * n));
            }
            int floorStart = builder.VertexCount;
            for (int i = 0; i < count; i++)
            {
                double a = Math.PI * 2.0 * i / count;
                float c = (float)Math.Cos(a);
                float s = (float)Math.Sin(a);
                builder.AddVertex(new ProceduralVector3(c * rx * craterRadiusFactor * 0.55f, h * craterFloorFactor, s * rz * craterRadiusFactor * 0.55f));
            }
            int floorCenter = builder.AddVertex(new ProceduralVector3(0f, h * craterFloorFactor, 0f));
            int baseCenter = builder.AddVertex(new ProceduralVector3(0f, 0f, 0f));

            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                int b0 = baseStart + i;
                int b1 = baseStart + next;
                int r0 = rimStart + i;
                int r1 = rimStart + next;
                int f0 = floorStart + i;
                int f1 = floorStart + next;
                // Outer slope
                builder.AddTriangle(b0, r0, r1);
                builder.AddTriangle(b0, r1, b1);
                // Crater inner wall
                builder.AddTriangle(r0, f0, f1);
                builder.AddTriangle(r0, f1, r1);
                // Crater floor
                builder.AddTriangle(floorCenter, f0, f1);
            }
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                builder.AddTriangle(baseCenter, baseStart + i, baseStart + next);
            }
        }

        private static void AddLavaRibbon(ProceduralMeshBuilder builder, float w, float d, float h, int seed)
        {
            const int segments = 6;
            float segLen = w / segments;
            for (int i = 0; i < segments; i++)
            {
                float x0 = -w * 0.5f + i * segLen;
                float z0 = (float)Math.Sin((i + 0.5f) * 1.1f + seed * 0.01f) * d * 0.2f;
                builder.AddBox(x0, 0f, z0 - d * 0.5f, x0 + segLen * 0.92f, Math.Max(0.05f, h * 0.25f), z0 + d * 0.5f);
            }
        }

        private static void AddLavaDisc(ProceduralMeshBuilder builder, float w, float h, float d, int seed, int sides)
        {
            int count = Math.Max(8, sides);
            int center = builder.AddVertex(new ProceduralVector3(0f, 0f, 0f));
            int ring = builder.VertexCount;
            for (int i = 0; i < count; i++)
            {
                double a = Math.PI * 2.0 * i / count;
                float n = 0.82f + Hash01(seed, i, 5f, 6f) * 0.32f;
                builder.AddVertex(new ProceduralVector3((float)Math.Cos(a) * w * 0.5f * n, 0f, (float)Math.Sin(a) * d * 0.5f * n));
            }
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                builder.AddTriangle(center, ring + next, ring + i);
            }
            float thickness = Math.Max(0.05f, h * 0.2f);
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                int a = ring + i;
                int b = ring + next;
                builder.AddQuad(
                    new ProceduralVector3(builder.GetVertex(a).X, -thickness, builder.GetVertex(a).Z),
                    new ProceduralVector3(builder.GetVertex(b).X, -thickness, builder.GetVertex(b).Z),
                    new ProceduralVector3(builder.GetVertex(b).X, 0f, builder.GetVertex(b).Z),
                    new ProceduralVector3(builder.GetVertex(a).X, 0f, builder.GetVertex(a).Z));
            }
        }

        private static void AddRoad(ProceduralMeshBuilder builder, float w, float h, float d)
        {
            const int segments = 4;
            float segLen = w / segments;
            for (int i = 0; i < segments; i++)
            {
                float x0 = -w * 0.5f + i * segLen;
                builder.AddBox(x0, 0f, -d * 0.5f, x0 + segLen * 1.02f, Math.Max(0.05f, h), d * 0.5f);
            }
        }

        private static void AddBridge(ProceduralMeshBuilder builder, float w, float h, float d)
        {
            float deckY = h * 0.55f;
            float deckThickness = Math.Max(0.15f, h * 0.1f);
            builder.AddBox(-w * 0.5f, deckY, -d * 0.5f, w * 0.5f, deckY + deckThickness, d * 0.5f);
            float post = Math.Max(0.12f, Math.Min(d * 0.08f, 0.4f));
            for (int i = -1; i <= 1; i += 2)
            {
                float x = i * w * 0.3f;
                builder.AddBox(x - post, 0f, -d * 0.6f, x + post, deckY, -d * 0.45f);
                builder.AddBox(x - post, 0f, d * 0.45f, x + post, deckY, d * 0.6f);
            }
            // Side rails
            builder.AddBox(-w * 0.5f, deckY + deckThickness, -d * 0.52f, w * 0.5f, deckY + deckThickness + post, -d * 0.44f);
            builder.AddBox(-w * 0.5f, deckY + deckThickness, d * 0.44f, w * 0.5f, deckY + deckThickness + post, d * 0.52f);
        }

        private static void AddTunnel(ProceduralMeshBuilder builder, float w, float h, float d, int seed, int sides, bool cave)
        {
            int count = 5;
            List<ProceduralVector3> points = new List<ProceduralVector3>();
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)(count - 1);
                float x = -w * 0.5f + t * w;
                float z = (float)Math.Sin(t * Math.PI + seed * 0.1f) * d * (cave ? 0.18f : 0.05f);
                float y = h * 0.5f + (float)Math.Sin(t * Math.PI) * h * 0.08f;
                points.Add(new ProceduralVector3(x, y, z));
            }
            builder.AddTube(points, Math.Max(0.25f, Math.Min(h, d) * 0.45f), sides);
        }

        private static void AddWall(ProceduralMeshBuilder builder, float w, float h, float d, bool crenellated)
        {
            builder.AddBox(-w * 0.5f, 0f, -d * 0.5f, w * 0.5f, h, d * 0.5f);
            if (!crenellated) return;
            int blocks = Math.Max(2, (int)Math.Round(w / 2f));
            float blockWidth = w / (blocks * 2f - 1f);
            float merlonHeight = Math.Max(0.2f, h * 0.18f);
            for (int i = 0; i < blocks; i++)
            {
                float x0 = -w * 0.5f + i * blockWidth * 2f;
                builder.AddBox(x0, h, -d * 0.5f, x0 + blockWidth, h + merlonHeight, d * 0.5f);
            }
        }

        private static void AddHouse(ProceduralMeshBuilder builder, float w, float h, float d, int sides)
        {
            float wallHeight = h * 0.62f;
            float roofHeight = h - wallHeight;
            builder.AddBox(-w * 0.5f, 0f, -d * 0.5f, w * 0.5f, wallHeight, d * 0.5f);
            builder.AddPitchedRoof(w, d, roofHeight, wallHeight, Math.Min(w, d) * 0.05f);
            // Doorway and chimney add readable architecture silhouette.
            builder.AddBox(-w * 0.1f, 0f, -d * 0.52f, w * 0.1f, wallHeight * 0.55f, -d * 0.5f);
            builder.AddBox(w * 0.25f, wallHeight, d * 0.18f, w * 0.34f, h * 0.95f, d * 0.28f);
        }

        private static ProceduralMaterialData CreateMaterial(string kindToken, ProceduralAssetKind kind, string biome, string race, string style, string textureSetId)
        {
            bool demon = race == "demon" || IsVolcanic(biome, style);
            bool elven = race == "elven" || race == "elf";
            bool dwarven = race == "dwarven" || race == "dwarf";
            string baseColor;
            float metallic = 0.05f;
            float smoothness = 0.35f;
            string emission = "#000000";
            float emissionIntensity = 0f;

            if (kind == ProceduralAssetKind.LavaLake || kind == ProceduralAssetKind.LavaRiver)
            {
                baseColor = "#FF4A12";
                emission = "#FF6A1A";
                emissionIntensity = 4f;
                smoothness = 0.62f;
            }
            else if (demon)
            {
                baseColor = "#241E1C";
                metallic = 0.12f;
                smoothness = 0.48f;
                if (kind == ProceduralAssetKind.Mineral || kind == ProceduralAssetKind.Rock || style.Contains("magma"))
                {
                    emission = "#8A2A0C";
                    emissionIntensity = kind == ProceduralAssetKind.Mineral ? 1.4f : 0.25f;
                }
            }
            else if (elven)
            {
                baseColor = kind == ProceduralAssetKind.Tree || kind == ProceduralAssetKind.Plant || kind == ProceduralAssetKind.Bush ? "#3E6B3A" : "#6F5B3E";
                smoothness = 0.28f;
            }
            else if (dwarven)
            {
                baseColor = "#666B70";
                metallic = 0.55f;
                smoothness = 0.5f;
            }
            else
            {
                baseColor = kind == ProceduralAssetKind.Tree || kind == ProceduralAssetKind.Bush || kind == ProceduralAssetKind.Plant ? "#4E7A3A" : "#8B7355";
            }

            bool doubleSided = kind == ProceduralAssetKind.LavaRiver || kind == ProceduralAssetKind.LavaLake ||
                               kind == ProceduralAssetKind.GroundMaterial || kind == ProceduralAssetKind.Texture || kind == ProceduralAssetKind.Roof;
            return new ProceduralMaterialData(
                kindToken + "_mat",
                "HDRP/Lit",
                baseColor,
                metallic,
                smoothness,
                emission,
                emissionIntensity,
                doubleSided,
                textureSetId);
        }

        private static IEnumerable<ProceduralTextureData> CreateTextureSet(
            string textureSetId, ProceduralAssetKind kind, string biome, string race, string style, int seed, int resolution)
        {
            int w = resolution;
            int h = resolution;
            byte[] albedo = new byte[w * h * 4];
            byte[] normal = new byte[w * h * 4];
            byte[] roughness = new byte[w * h * 4];
            bool lava = kind == ProceduralAssetKind.LavaLake || kind == ProceduralAssetKind.LavaRiver;
            bool volcanic = lava || biome == "volcanic" || race == "demon" || style.Contains("obsidian") || style.Contains("magma");
            byte baseR, baseG, baseB;
            if (lava) { baseR = 255; baseG = 74; baseB = 18; }
            else if (volcanic) { baseR = 42; baseG = 34; baseB = 31; }
            else if (race == "elven" || race == "elf") { baseR = 74; baseG = 98; baseB = 52; }
            else if (race == "dwarven" || race == "dwarf") { baseR = 104; baseG = 108; baseB = 112; }
            else { baseR = 132; baseG = 112; baseB = 86; }

            float[] height = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float n = Fbm(x / (float)w * 6f, y / (float)h * 6f, seed);
                    float crack = Math.Abs(Fbm(x / (float)w * 3f + 11.3f, y / (float)h * 3f + 7.1f, seed + 23) - 0.5f);
                    float ridge = crack < 0.045f ? 1f : 0f;
                    height[y * w + x] = n;
                    int idx = (y * w + x) * 4;
                    if (lava)
                    {
                        byte heat = (byte)Math.Clamp(140 + n * 115f, 0, 255);
                        albedo[idx] = 255;
                        albedo[idx + 1] = (byte)Math.Clamp(60 + n * 90f, 0, 255);
                        albedo[idx + 2] = (byte)Math.Clamp(10 + heat * 0.2f, 0, 255);
                    }
                    else if (volcanic && ridge > 0.5f)
                    {
                        albedo[idx] = 235;
                        albedo[idx + 1] = 86;
                        albedo[idx + 2] = 24;
                    }
                    else
                    {
                        float shade = 0.72f + n * 0.5f;
                        albedo[idx] = (byte)Math.Clamp(baseR * shade, 0, 255);
                        albedo[idx + 1] = (byte)Math.Clamp(baseG * shade, 0, 255);
                        albedo[idx + 2] = (byte)Math.Clamp(baseB * shade, 0, 255);
                    }
                    albedo[idx + 3] = 255;
                    byte rough = (byte)Math.Clamp(150 + (n - 0.5f) * 90f + (volcanic ? 20 : 0), 0, 255);
                    roughness[idx] = rough;
                    roughness[idx + 1] = rough;
                    roughness[idx + 2] = rough;
                    roughness[idx + 3] = 255;
                }
            }

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int xl = (x + w - 1) % w;
                    int xr = (x + 1) % w;
                    int yu = (y + h - 1) % h;
                    int yd = (y + 1) % h;
                    float dx = height[y * w + xr] - height[y * w + xl];
                    float dy = height[yd * w + x] - height[yu * w + x];
                    ProceduralVector3 n = new ProceduralVector3(-dx * 2.5f, -dy * 2.5f, 1f).Normalized();
                    int idx = (y * w + x) * 4;
                    normal[idx] = (byte)Math.Clamp((n.X * 0.5f + 0.5f) * 255f, 0, 255);
                    normal[idx + 1] = (byte)Math.Clamp((n.Y * 0.5f + 0.5f) * 255f, 0, 255);
                    normal[idx + 2] = (byte)Math.Clamp((n.Z * 0.5f + 0.5f) * 255f, 0, 255);
                    normal[idx + 3] = 255;
                }
            }

            yield return new ProceduralTextureData(textureSetId + "_albedo", "albedo", w, h, albedo, "BC7");
            yield return new ProceduralTextureData(textureSetId + "_normal", "normal", w, h, normal, "BC5");
            yield return new ProceduralTextureData(textureSetId + "_roughness", "roughness", w, h, roughness, "BC4");
        }

        private static List<string> BuildTags(ProceduralAssetKind kind, string kindToken, string biome, string race, string style)
        {
            List<string> tags = new List<string> { kindToken, biome, race };
            switch (kind)
            {
                case ProceduralAssetKind.Rock:
                case ProceduralAssetKind.Mineral:
                    tags.Add("rock"); tags.Add("stone"); tags.Add("natural"); break;
                case ProceduralAssetKind.Tree:
                case ProceduralAssetKind.Bush:
                case ProceduralAssetKind.Roots:
                case ProceduralAssetKind.Plant:
                    tags.Add("vegetation"); tags.Add("plant"); break;
                case ProceduralAssetKind.Volcano:
                case ProceduralAssetKind.Crater:
                    tags.Add("volcano"); tags.Add("terrain"); tags.Add("volcanic"); break;
                case ProceduralAssetKind.LavaRiver:
                case ProceduralAssetKind.LavaLake:
                    tags.Add("lava"); tags.Add("magma"); tags.Add("emissive"); tags.Add("volcanic"); break;
                case ProceduralAssetKind.Road:
                case ProceduralAssetKind.Bridge:
                    tags.Add("infrastructure"); tags.Add("path"); break;
                case ProceduralAssetKind.Cave:
                case ProceduralAssetKind.Tunnel:
                    tags.Add("cave"); tags.Add("underground"); tags.Add("terrain"); break;
                case ProceduralAssetKind.Wall:
                case ProceduralAssetKind.Floor:
                case ProceduralAssetKind.Roof:
                case ProceduralAssetKind.Tower:
                case ProceduralAssetKind.Rampart:
                case ProceduralAssetKind.House:
                    tags.Add("architecture"); tags.Add("modular"); tags.Add("structure"); break;
                case ProceduralAssetKind.GroundMaterial:
                case ProceduralAssetKind.Texture:
                    tags.Add("texture"); tags.Add("material"); tags.Add("pbr"); tags.Add("ground"); break;
            }

            if (biome == "volcanic" || race == "demon") { tags.Add("volcanic"); tags.Add("obsidian"); tags.Add("basalt"); }
            if (biome == "volcanic") tags.Add("magma");
            if (race == "elven" || race == "elf") { tags.Add("organic"); tags.Add("lush"); }
            if (race == "dwarven" || race == "dwarf") { tags.Add("forge"); tags.Add("mine"); }
            if (race == "human") { tags.Add("medieval"); }
            foreach (string token in style.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries))
                if (!tags.Contains(token)) tags.Add(token);
            return tags;
        }

        private static string ColliderFor(ProceduralAssetKind kind)
        {
            switch (kind)
            {
                case ProceduralAssetKind.Rock:
                case ProceduralAssetKind.Mineral:
                case ProceduralAssetKind.Tree:
                case ProceduralAssetKind.Bush:
                case ProceduralAssetKind.House:
                case ProceduralAssetKind.Wall:
                case ProceduralAssetKind.Floor:
                case ProceduralAssetKind.Rampart:
                case ProceduralAssetKind.Tower:
                    return "Convex";
                case ProceduralAssetKind.Cave:
                case ProceduralAssetKind.Tunnel:
                case ProceduralAssetKind.Bridge:
                    return "Mesh";
                case ProceduralAssetKind.GroundMaterial:
                case ProceduralAssetKind.Texture:
                case ProceduralAssetKind.LavaRiver:
                case ProceduralAssetKind.LavaLake:
                case ProceduralAssetKind.Road:
                    return "Box";
                default:
                    return "Box";
            }
        }

        private static bool IsVolcanic(string biome, string style) =>
            biome == "volcanic" || style.Contains("volcan") || style.Contains("magma") || style.Contains("obsidian");

        private static string NormalizeToken(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string lower = value.Trim().ToLowerInvariant();
            char[] buffer = new char[lower.Length];
            int len = 0;
            bool lastDash = false;
            for (int i = 0; i < lower.Length; i++)
            {
                char c = lower[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (ok)
                {
                    buffer[len++] = c;
                    lastDash = false;
                }
                else if (!lastDash && len > 0)
                {
                    buffer[len++] = '-';
                    lastDash = true;
                }
            }
            string result = new string(buffer, 0, len).Trim('-');
            return result.Length == 0 ? fallback : result;
        }

        private static string TitleCase(string token)
        {
            if (string.IsNullOrEmpty(token)) return string.Empty;
            string[] parts = token.Split(new[] { '-', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                parts[i] = char.ToUpperInvariant(parts[i][0]) + (parts[i].Length > 1 ? parts[i].Substring(1) : string.Empty);
            }
            return string.Join(" ", parts);
        }

        private static string Truncate(string value, int max) => value.Length <= max ? value : value.Substring(0, max);

        private static uint Fnv1a(string text)
        {
            uint hash = 2166136261u;
            for (int i = 0; i < text.Length; i++)
            {
                hash ^= text[i];
                hash *= 16777619u;
            }
            return hash;
        }

        private static float Hash01(int seed, float a, float b, float c)
        {
            unchecked
            {
                uint h = (uint)seed * 374761393u;
                h ^= (uint)Math.Round(a * 1000f) * 668265263u;
                h = (h << 13) | (h >> 19);
                h ^= (uint)Math.Round(b * 1000f) * 1274126177u;
                h = (h << 7) | (h >> 25);
                h ^= (uint)Math.Round(c * 1000f) * 2246822519u;
                h ^= h >> 15;
                h *= 2246822519u;
                h ^= h >> 13;
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }

        private static float Fbm(float x, float y, int seed)
        {
            float total = 0f;
            float amplitude = 0.55f;
            float frequency = 1f;
            for (int octave = 0; octave < 4; octave++)
            {
                total += ValueNoise(x * frequency, y * frequency, seed + octave * 31) * amplitude;
                frequency *= 2f;
                amplitude *= 0.5f;
            }
            return Math.Clamp(total, 0f, 1f);
        }

        private static float ValueNoise(float x, float y, int seed)
        {
            int xi = (int)Math.Floor(x);
            int yi = (int)Math.Floor(y);
            float tx = x - xi;
            float ty = y - yi;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float v00 = Hash01(seed, xi, yi, 0f);
            float v10 = Hash01(seed, xi + 1, yi, 0f);
            float v01 = Hash01(seed, xi, yi + 1, 0f);
            float v11 = Hash01(seed, xi + 1, yi + 1, 0f);
            float a = v00 + (v10 - v00) * tx;
            float b = v01 + (v11 - v01) * tx;
            return a + (b - a) * ty;
        }
    }
}
