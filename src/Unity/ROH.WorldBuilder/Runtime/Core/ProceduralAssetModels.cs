#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    public enum ProceduralAssetKind
    {
        Rock = 0,
        Mineral = 1,
        Tree = 2,
        Bush = 3,
        Roots = 4,
        Plant = 5,
        Volcano = 6,
        Crater = 7,
        LavaRiver = 8,
        LavaLake = 9,
        Road = 10,
        Bridge = 11,
        Cave = 12,
        Tunnel = 13,
        Wall = 14,
        Floor = 15,
        Roof = 16,
        Tower = 17,
        Rampart = 18,
        House = 19,
        GroundMaterial = 20,
        Texture = 21
    }

    public readonly struct ProceduralVector2
    {
        public float X { get; }
        public float Y { get; }

        public ProceduralVector2(float x, float y)
        {
            X = x;
            Y = y;
        }
    }

    public readonly struct ProceduralVector3
    {
        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        public ProceduralVector3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static ProceduralVector3 operator +(ProceduralVector3 a, ProceduralVector3 b) =>
            new ProceduralVector3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static ProceduralVector3 operator -(ProceduralVector3 a, ProceduralVector3 b) =>
            new ProceduralVector3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static ProceduralVector3 operator *(ProceduralVector3 a, float s) =>
            new ProceduralVector3(a.X * s, a.Y * s, a.Z * s);

        public float Length()
        {
            double x = X;
            double y = Y;
            double z = Z;
            return (float)Math.Sqrt(x * x + y * y + z * z);
        }

        public ProceduralVector3 Normalized()
        {
            float len = Length();
            return len > 1e-6f ? new ProceduralVector3(X / len, Y / len, Z / len) : new ProceduralVector3(0f, 1f, 0f);
        }
    }

    public sealed class ProceduralMeshData
    {
        public string Name { get; }
        public List<ProceduralVector3> Vertices { get; }
        public List<ProceduralVector3> Normals { get; }
        public List<ProceduralVector2> Uvs { get; }
        public List<int> Triangles { get; }

        public ProceduralMeshData(string name)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "mesh" : name;
            Vertices = new List<ProceduralVector3>();
            Normals = new List<ProceduralVector3>();
            Uvs = new List<ProceduralVector2>();
            Triangles = new List<int>();
        }

        public int TriangleCount => Triangles.Count / 3;

        public bool HasOnlyFiniteData()
        {
            for (int i = 0; i < Vertices.Count; i++)
            {
                ProceduralVector3 v = Vertices[i];
                if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)) return false;
            }
            for (int i = 0; i < Normals.Count; i++)
            {
                ProceduralVector3 n = Normals[i];
                if (!float.IsFinite(n.X) || !float.IsFinite(n.Y) || !float.IsFinite(n.Z)) return false;
            }
            for (int i = 0; i < Uvs.Count; i++)
            {
                ProceduralVector2 uv = Uvs[i];
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) return false;
            }
            return true;
        }

        public bool HasValidNormals()
        {
            if (Normals.Count != Vertices.Count) return false;
            for (int i = 0; i < Normals.Count; i++)
            {
                if (Math.Abs(Normals[i].Length() - 1f) > 0.05f) return false;
            }
            return true;
        }

        public bool HasValidUvs() => Uvs.Count == Vertices.Count;

        public bool HasValidIndices()
        {
            if (Triangles.Count == 0 || Triangles.Count % 3 != 0) return false;
            for (int i = 0; i < Triangles.Count; i++)
            {
                if (Triangles[i] < 0 || Triangles[i] >= Vertices.Count) return false;
            }
            return true;
        }

        public void ComputeBounds(out ProceduralVector3 min, out ProceduralVector3 max)
        {
            if (Vertices.Count == 0)
            {
                min = new ProceduralVector3(0f, 0f, 0f);
                max = new ProceduralVector3(0f, 0f, 0f);
                return;
            }

            float minX = Vertices[0].X, minY = Vertices[0].Y, minZ = Vertices[0].Z;
            float maxX = minX, maxY = minY, maxZ = minZ;
            for (int i = 1; i < Vertices.Count; i++)
            {
                ProceduralVector3 v = Vertices[i];
                if (v.X < minX) minX = v.X;
                if (v.Y < minY) minY = v.Y;
                if (v.Z < minZ) minZ = v.Z;
                if (v.X > maxX) maxX = v.X;
                if (v.Y > maxY) maxY = v.Y;
                if (v.Z > maxZ) maxZ = v.Z;
            }
            min = new ProceduralVector3(minX, minY, minZ);
            max = new ProceduralVector3(maxX, maxY, maxZ);
        }

        /// <summary>
        /// Recomputes smooth vertex normals and simple planar UVs from the
        /// current vertices and triangles so generated geometry never carries
        /// missing normals or degenerate UV data.
        /// </summary>
        public void FinalizeNormalsAndUvs()
        {
            ProceduralVector3 min, max;
            ComputeBounds(out min, out max);
            float sx = Math.Max(1e-4f, max.X - min.X);
            float sy = Math.Max(1e-4f, max.Y - min.Y);
            float sz = Math.Max(1e-4f, max.Z - min.Z);

            Normals.Clear();
            Uvs.Clear();
            for (int i = 0; i < Vertices.Count; i++)
            {
                Normals.Add(new ProceduralVector3(0f, 0f, 0f));
                ProceduralVector3 v = Vertices[i];
                Uvs.Add(new ProceduralVector2((v.X - min.X) / sx, (v.Y - min.Y) / Math.Max(sy, 1e-4f)));
            }

            for (int i = 0; i + 2 < Triangles.Count; i += 3)
            {
                int ia = Triangles[i];
                int ib = Triangles[i + 1];
                int ic = Triangles[i + 2];
                ProceduralVector3 a = Vertices[ia];
                ProceduralVector3 b = Vertices[ib];
                ProceduralVector3 c = Vertices[ic];
                ProceduralVector3 ab = b - a;
                ProceduralVector3 ac = c - a;
                ProceduralVector3 cross = Cross(ab, ac);
                Normals[ia] = Normals[ia] + cross;
                Normals[ib] = Normals[ib] + cross;
                Normals[ic] = Normals[ic] + cross;
            }

            for (int i = 0; i < Normals.Count; i++)
            {
                ProceduralVector3 n = Normals[i];
                Normals[i] = n.Length() > 1e-6f ? n.Normalized() : new ProceduralVector3(0f, 1f, 0f);
            }
        }

        public static ProceduralVector3 Cross(ProceduralVector3 a, ProceduralVector3 b) =>
            new ProceduralVector3(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X);
    }

    public sealed class ProceduralMaterialData
    {
        public string Name { get; }
        public string Shader { get; }
        public string BaseColorHex { get; }
        public float Metallic { get; }
        public float Smoothness { get; }
        public string EmissionColorHex { get; }
        public float EmissionIntensity { get; }
        public bool DoubleSided { get; }
        public string TextureSetId { get; }

        public ProceduralMaterialData(
            string name,
            string shader,
            string baseColorHex,
            float metallic,
            float smoothness,
            string emissionColorHex,
            float emissionIntensity,
            bool doubleSided,
            string textureSetId)
        {
            Name = name;
            Shader = shader;
            BaseColorHex = baseColorHex;
            Metallic = metallic;
            Smoothness = smoothness;
            EmissionColorHex = emissionColorHex;
            EmissionIntensity = emissionIntensity;
            DoubleSided = doubleSided;
            TextureSetId = textureSetId;
        }
    }

    public sealed class ProceduralTextureData
    {
        public string Name { get; }
        public string MapType { get; }
        public int Width { get; }
        public int Height { get; }
        public byte[] Rgba { get; }
        public string Compression { get; }

        public ProceduralTextureData(string name, string mapType, int width, int height, byte[] rgba, string compression)
        {
            Name = name;
            MapType = mapType;
            Width = width;
            Height = height;
            Rgba = rgba;
            Compression = compression;
        }
    }

    public sealed class ProceduralColliderInfo
    {
        public string Kind { get; }
        public bool IsTrigger { get; }

        public ProceduralColliderInfo(string kind, bool isTrigger = false)
        {
            Kind = kind;
            IsTrigger = isTrigger;
        }
    }

    public sealed class ProceduralAssetSpec
    {
        public ProceduralAssetKind Kind { get; set; } = ProceduralAssetKind.Rock;
        public string Biome { get; set; } = "temperate";
        public string Race { get; set; } = "human";
        public string Style { get; set; } = "default";
        public int Seed { get; set; } = 1;
        public float Scale { get; set; } = 1f;
        public float Complexity { get; set; } = 0.5f;
        public float Width { get; set; } = 2f;
        public float Height { get; set; } = 2f;
        public float Depth { get; set; } = 2f;
        public int TextureResolution { get; set; } = 64;
        public int LodCount { get; set; } = 2;

        public void Validate()
        {
            if (!float.IsFinite(Scale) || Scale <= 0f || Scale > 100f)
                throw new ArgumentOutOfRangeException(nameof(Scale), "Scale must be finite and within 0.01..100.");
            if (!float.IsFinite(Complexity) || Complexity < 0f || Complexity > 1f)
                throw new ArgumentOutOfRangeException(nameof(Complexity), "Complexity must be within 0..1.");
            if (!float.IsFinite(Width) || Width <= 0f || Width > 500f)
                throw new ArgumentOutOfRangeException(nameof(Width), "Width must be finite and within 0..500 m.");
            if (!float.IsFinite(Height) || Height <= 0f || Height > 500f)
                throw new ArgumentOutOfRangeException(nameof(Height), "Height must be finite and within 0..500 m.");
            if (!float.IsFinite(Depth) || Depth <= 0f || Depth > 500f)
                throw new ArgumentOutOfRangeException(nameof(Depth), "Depth must be finite and within 0..500 m.");
            if (TextureResolution < 8 || TextureResolution > 512)
                throw new ArgumentOutOfRangeException(nameof(TextureResolution), "Texture resolution must be within 8..512.");
            if (LodCount < 1 || LodCount > 4)
                throw new ArgumentOutOfRangeException(nameof(LodCount), "LOD count must be within 1..4.");
        }
    }

    public sealed class ProceduralAssetOutput
    {
        public string GeneratorId { get; set; } = string.Empty;
        public string AssetId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Subcategory { get; set; } = string.Empty;
        public List<string> SemanticTags { get; set; } = new List<string>();
        public List<string> CompatibleBiomes { get; set; } = new List<string>();
        public List<string> CompatibleRaces { get; set; } = new List<string>();
        public List<string> CompatibleStyles { get; set; } = new List<string>();
        public float Width { get; set; }
        public float Height { get; set; }
        public float Depth { get; set; }
        public int TriangleCount { get; set; }
        public bool HasValidNormals { get; set; }
        public bool HasValidUvs { get; set; }
        public List<ProceduralMeshData> Lods { get; set; } = new List<ProceduralMeshData>();
        public List<ProceduralMaterialData> Materials { get; set; } = new List<ProceduralMaterialData>();
        public List<ProceduralTextureData> Textures { get; set; } = new List<ProceduralTextureData>();
        public ProceduralColliderInfo Collider { get; set; } = new ProceduralColliderInfo("Box");
        public List<string> Dependencies { get; set; } = new List<string>();
        public string Origin { get; set; } = "ROH.WorldBuilder.Procedural";
        public string LicenseId { get; set; } = "ROH-Original";
        public string Attribution { get; set; } = "Generated deterministically by ROH.WorldBuilder";
        public string Version { get; set; } = "1.0.0";
    }
}
