#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    /// <summary>
    /// Pure deterministic mesh builder shared by Unity Editor mesh creation
    /// and .NET validation tests. Contains no UnityEngine references.
    /// </summary>
    public sealed class ProceduralMeshBuilder
    {
        private readonly string _name;
        private readonly List<ProceduralVector3> _vertices = new List<ProceduralVector3>();
        private readonly List<int> _triangles = new List<int>();

        public ProceduralMeshBuilder(string name)
        {
            _name = string.IsNullOrWhiteSpace(name) ? "mesh" : name;
        }

        public int VertexCount => _vertices.Count;
        public int TriangleCount => _triangles.Count / 3;

        public int AddVertex(ProceduralVector3 v)
        {
            _vertices.Add(v);
            return _vertices.Count - 1;
        }

        public ProceduralVector3 GetVertex(int index) => _vertices[index];

        public void AddTriangle(int a, int b, int c)
        {
            _triangles.Add(a);
            _triangles.Add(b);
            _triangles.Add(c);
        }

        public void AddQuad(ProceduralVector3 a, ProceduralVector3 b, ProceduralVector3 c, ProceduralVector3 d)
        {
            int ia = AddVertex(a);
            int ib = AddVertex(b);
            int ic = AddVertex(c);
            int id = AddVertex(d);
            AddTriangle(ia, ib, ic);
            AddTriangle(ia, ic, id);
        }

        public void AddBox(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
        {
            // Bottom (-Y)
            AddQuad(
                new ProceduralVector3(minX, minY, minZ),
                new ProceduralVector3(minX, minY, maxZ),
                new ProceduralVector3(maxX, minY, maxZ),
                new ProceduralVector3(maxX, minY, minZ));
            // Top (+Y)
            AddQuad(
                new ProceduralVector3(minX, maxY, maxZ),
                new ProceduralVector3(minX, maxY, minZ),
                new ProceduralVector3(maxX, maxY, minZ),
                new ProceduralVector3(maxX, maxY, maxZ));
            // Front (-Z)
            AddQuad(
                new ProceduralVector3(minX, minY, minZ),
                new ProceduralVector3(maxX, minY, minZ),
                new ProceduralVector3(maxX, maxY, minZ),
                new ProceduralVector3(minX, maxY, minZ));
            // Back (+Z)
            AddQuad(
                new ProceduralVector3(maxX, minY, maxZ),
                new ProceduralVector3(minX, minY, maxZ),
                new ProceduralVector3(minX, maxY, maxZ),
                new ProceduralVector3(maxX, maxY, maxZ));
            // Left (-X)
            AddQuad(
                new ProceduralVector3(minX, minY, maxZ),
                new ProceduralVector3(minX, minY, minZ),
                new ProceduralVector3(minX, maxY, minZ),
                new ProceduralVector3(minX, maxY, maxZ));
            // Right (+X)
            AddQuad(
                new ProceduralVector3(maxX, minY, minZ),
                new ProceduralVector3(maxX, minY, maxZ),
                new ProceduralVector3(maxX, maxY, maxZ),
                new ProceduralVector3(maxX, maxY, minZ));
        }

        public void AddCylinder(float centerX, float baseY, float centerZ, float radiusBottom, float radiusTop, float height, int sides)
        {
            int count = Math.Max(3, sides);
            int bottomCenter = AddVertex(new ProceduralVector3(centerX, baseY, centerZ));
            int topCenter = AddVertex(new ProceduralVector3(centerX, baseY + height, centerZ));
            int firstBottom = _vertices.Count;
            for (int i = 0; i < count; i++)
            {
                double angle = Math.PI * 2.0 * i / count;
                float c = (float)Math.Cos(angle);
                float s = (float)Math.Sin(angle);
                AddVertex(new ProceduralVector3(centerX + c * radiusBottom, baseY, centerZ + s * radiusBottom));
            }
            int firstTop = _vertices.Count;
            for (int i = 0; i < count; i++)
            {
                double angle = Math.PI * 2.0 * i / count;
                float c = (float)Math.Cos(angle);
                float s = (float)Math.Sin(angle);
                AddVertex(new ProceduralVector3(centerX + c * radiusTop, baseY + height, centerZ + s * radiusTop));
            }

            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                int b0 = firstBottom + i;
                int b1 = firstBottom + next;
                int t0 = firstTop + i;
                int t1 = firstTop + next;
                AddTriangle(b0, t0, t1);
                AddTriangle(b0, t1, b1);
                AddTriangle(bottomCenter, b0, b1);
                AddTriangle(topCenter, t1, t0);
            }
        }

        public void AddCone(float centerX, float baseY, float centerZ, float radius, float height, int sides)
        {
            AddCylinder(centerX, baseY, centerZ, radius, radius * 0.02f, height, sides);
        }

        public void AddUvSphere(
            float centerX,
            float centerY,
            float centerZ,
            float radiusX,
            float radiusY,
            float radiusZ,
            int segments,
            int rings,
            Func<ProceduralVector3, int, ProceduralVector3>? displace = null)
        {
            int seg = Math.Max(4, segments);
            int ring = Math.Max(2, rings);
            int start = _vertices.Count;
            for (int r = 0; r <= ring; r++)
            {
                double phi = Math.PI * r / ring;
                float y = (float)Math.Cos(phi);
                float ringRadius = (float)Math.Sin(phi);
                for (int s = 0; s <= seg; s++)
                {
                    double theta = Math.PI * 2.0 * s / seg;
                    float x = ringRadius * (float)Math.Cos(theta);
                    float z = ringRadius * (float)Math.Sin(theta);
                    ProceduralVector3 p = new ProceduralVector3(centerX + x * radiusX, centerY + y * radiusY, centerZ + z * radiusZ);
                    if (displace != null)
                        p = displace(p, r * (seg + 1) + s);
                    AddVertex(p);
                }
            }

            int stride = seg + 1;
            for (int r = 0; r < ring; r++)
            {
                for (int s = 0; s < seg; s++)
                {
                    int a = start + r * stride + s;
                    int b = start + (r + 1) * stride + s;
                    int c = start + (r + 1) * stride + s + 1;
                    int d = start + r * stride + s + 1;
                    AddTriangle(a, b, c);
                    AddTriangle(a, c, d);
                }
            }
        }

        public void AddTube(IReadOnlyList<ProceduralVector3> points, float radius, int sides)
        {
            if (points == null) throw new ArgumentNullException(nameof(points));
            if (points.Count < 2) throw new ArgumentException("A tube needs at least two points.", nameof(points));
            int count = Math.Max(3, sides);
            int start = _vertices.Count;
            for (int p = 0; p < points.Count; p++)
            {
                ProceduralVector3 prev = points[Math.Max(0, p - 1)];
                ProceduralVector3 next = points[Math.Min(points.Count - 1, p + 1)];
                ProceduralVector3 tangent = (next - prev).Normalized();
                ProceduralVector3 reference = Math.Abs(tangent.Y) > 0.95f
                    ? new ProceduralVector3(1f, 0f, 0f)
                    : new ProceduralVector3(0f, 1f, 0f);
                ProceduralVector3 right = ProceduralMeshData.Cross(tangent, reference).Normalized();
                ProceduralVector3 up = ProceduralMeshData.Cross(right, tangent).Normalized();
                for (int i = 0; i < count; i++)
                {
                    double angle = Math.PI * 2.0 * i / count;
                    float c = (float)Math.Cos(angle);
                    float s = (float)Math.Sin(angle);
                    ProceduralVector3 offset = right * (c * radius) + up * (s * radius);
                    AddVertex(points[p] + offset);
                }
            }

            for (int p = 0; p + 1 < points.Count; p++)
            {
                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count;
                    int a = start + p * count + i;
                    int b = start + p * count + next;
                    int c = start + (p + 1) * count + next;
                    int d = start + (p + 1) * count + i;
                    AddTriangle(a, b, c);
                    AddTriangle(a, c, d);
                }
            }
        }

        /// <summary>Adds a horizontal ribbon along X centered at Z=0 with small thickness.</summary>
        public void AddRibbon(float length, float width, float thickness, float zOffset = 0f, float yOffset = 0f)
        {
            float halfL = length * 0.5f;
            float halfW = width * 0.5f;
            AddBox(-halfL, yOffset, zOffset - halfW, halfL, yOffset + thickness, zOffset + halfW);
        }

        public void AddPitchedRoof(float width, float depth, float height, float eaveY, float eaveOverhang)
        {
            float halfW = width * 0.5f + eaveOverhang;
            float halfD = depth * 0.5f + eaveOverhang;
            ProceduralVector3 leftFront = new ProceduralVector3(-halfW, eaveY, -halfD);
            ProceduralVector3 rightFront = new ProceduralVector3(halfW, eaveY, -halfD);
            ProceduralVector3 leftBack = new ProceduralVector3(-halfW, eaveY, halfD);
            ProceduralVector3 rightBack = new ProceduralVector3(halfW, eaveY, halfD);
            ProceduralVector3 ridgeFront = new ProceduralVector3(0f, eaveY + height, -halfD);
            ProceduralVector3 ridgeBack = new ProceduralVector3(0f, eaveY + height, halfD);

            // Left slope
            AddQuad(leftFront, leftBack, ridgeBack, ridgeFront);
            // Right slope
            AddQuad(rightFront, ridgeFront, ridgeBack, rightBack);
            // Front and back gable triangles
            int a = AddVertex(leftFront);
            int b = AddVertex(rightFront);
            int c = AddVertex(ridgeFront);
            AddTriangle(a, b, c);
            int d = AddVertex(rightBack);
            int e = AddVertex(leftBack);
            int f = AddVertex(ridgeBack);
            AddTriangle(d, e, f);
        }

        public ProceduralMeshData Build()
        {
            ProceduralMeshData mesh = new ProceduralMeshData(_name);
            mesh.Vertices.AddRange(_vertices);
            mesh.Triangles.AddRange(_triangles);
            mesh.FinalizeNormalsAndUvs();
            return mesh;
        }
    }
}
