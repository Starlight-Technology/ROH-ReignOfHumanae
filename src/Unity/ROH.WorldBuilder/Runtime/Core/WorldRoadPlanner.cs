#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    public readonly struct BakedRoadSample
    {
        public double X { get; }
        public double Z { get; }
        public float Elevation { get; }
        public float SlopeDegrees { get; }

        public BakedRoadSample(double x, double z, float elevation, float slopeDegrees)
        {
            X = x;
            Z = z;
            Elevation = elevation;
            SlopeDegrees = slopeDegrees;
        }
    }

    public sealed class BakedRoadPath
    {
        public string Id { get; }
        public float Width { get; }
        public float BlendWidth { get; }
        public float MaxSlopeDegrees { get; }
        public float FlattenStrength { get; }
        public float CrownOffset { get; }
        public IReadOnlyList<BakedRoadSample> Samples { get; }
        public double MinX { get; }
        public double MaxX { get; }
        public double MinZ { get; }
        public double MaxZ { get; }
        public float MaxSampledSlopeDegrees { get; }
        public double TotalLength { get; }
        public bool IsWalkable { get; }

        public BakedRoadPath(
            string id,
            float width,
            float blendWidth,
            float maxSlopeDegrees,
            float flattenStrength,
            float crownOffset,
            IReadOnlyList<BakedRoadSample> samples,
            double minX,
            double maxX,
            double minZ,
            double maxZ,
            float maxSampledSlopeDegrees,
            double totalLength,
            bool isWalkable)
        {
            Id = id;
            Width = width;
            BlendWidth = blendWidth;
            MaxSlopeDegrees = maxSlopeDegrees;
            FlattenStrength = flattenStrength;
            CrownOffset = crownOffset;
            Samples = samples;
            MinX = minX;
            MaxX = maxX;
            MinZ = minZ;
            MaxZ = maxZ;
            MaxSampledSlopeDegrees = maxSampledSlopeDegrees;
            TotalLength = totalLength;
            IsWalkable = isWalkable;
        }

        public bool IntersectsBounds(double minX, double minZ, double maxX, double maxZ)
        {
            return MaxX >= minX && MinX <= maxX && MaxZ >= minZ && MinZ <= maxZ;
        }
    }

    public static class WorldRoadPlanner
    {
        public static BakedRoadPath Bake(
            WorldRoadSpec spec,
            WorldSamplerProfile profile,
            double originY,
            IReadOnlyList<WorldRiverSpec>? rivers = null,
            IReadOnlyList<WorldLakeSpec>? lakes = null)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (spec.ControlPoints == null || spec.ControlPoints.Count < 2)
                throw new ArgumentException($"Road '{spec.Id}' requires at least 2 control points.", nameof(spec));
            if (spec.Width <= 0f)
                throw new ArgumentException($"Road '{spec.Id}' width must be positive.", nameof(spec));
            if (spec.MaxSlopeDegrees <= 0f || spec.MaxSlopeDegrees > 89f)
                throw new ArgumentException($"Road '{spec.Id}' max slope must be between 0 and 89 degrees.", nameof(spec));

            int subdivisions = Math.Max(1, Math.Min(32, spec.SubdivisionsPerSegment));
            var points = SubdivideCatmullRom(spec.ControlPoints, subdivisions);
            var elevations = new float[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                float h = WorldSampler.EvaluateElevation(profile, points[i].X, points[i].Z);
                h = WorldSampler.CarveRivers(rivers, points[i].X, points[i].Z, h);
                h = WorldSampler.CarveLakes(lakes, points[i].X, points[i].Z, h);
                elevations[i] = h;
            }

            // Smooth grade slightly while respecting endpoints so roads transition cleanly across bumps.
            if (elevations.Length > 2)
            {
                var smoothed = new float[elevations.Length];
                smoothed[0] = elevations[0];
                smoothed[elevations.Length - 1] = elevations[elevations.Length - 1];
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 1; i < elevations.Length - 1; i++)
                        smoothed[i] = elevations[i - 1] * 0.25f + elevations[i] * 0.5f + elevations[i + 1] * 0.25f;
                    Array.Copy(smoothed, elevations, elevations.Length);
                }
            }

            double halfExtent = spec.Width * 0.5d + Math.Max(0f, spec.BlendWidth);
            double minX = double.MaxValue, maxX = double.MinValue;
            double minZ = double.MaxValue, maxZ = double.MinValue;
            double totalLength = 0.0;
            float maxSlope = 0f;
            var samples = new List<BakedRoadSample>(points.Count);

            for (int i = 0; i < points.Count; i++)
            {
                float slope = 0f;
                if (i > 0)
                {
                    double dx = points[i].X - points[i - 1].X;
                    double dz = points[i].Z - points[i - 1].Z;
                    double dist = Math.Sqrt(dx * dx + dz * dz);
                    totalLength += dist;
                    if (dist > 0.0001)
                    {
                        double dy = Math.Abs(elevations[i] - elevations[i - 1]);
                        slope = (float)(Math.Atan2(dy, dist) * (180.0 / Math.PI));
                    }
                }
                if (slope > maxSlope) maxSlope = slope;
                minX = Math.Min(minX, points[i].X - halfExtent);
                maxX = Math.Max(maxX, points[i].X + halfExtent);
                minZ = Math.Min(minZ, points[i].Z - halfExtent);
                maxZ = Math.Max(maxZ, points[i].Z + halfExtent);
                samples.Add(new BakedRoadSample(points[i].X, points[i].Z, (float)(originY + elevations[i]) - (float)originY, slope));
            }

            bool isWalkable = maxSlope <= spec.MaxSlopeDegrees;
            return new BakedRoadPath(
                string.IsNullOrWhiteSpace(spec.Id) ? "road" : spec.Id,
                spec.Width,
                Math.Max(0f, spec.BlendWidth),
                spec.MaxSlopeDegrees,
                WorldSampler.Clamp01(spec.FlattenStrength),
                spec.CrownOffset,
                samples,
                minX,
                maxX,
                minZ,
                maxZ,
                maxSlope,
                totalLength,
                isWalkable);
        }

        public static List<BakedRoadPath> BakeAll(
            IReadOnlyList<WorldRoadSpec>? specs,
            WorldSamplerProfile profile,
            double originY,
            IReadOnlyList<WorldRiverSpec>? rivers = null,
            IReadOnlyList<WorldLakeSpec>? lakes = null)
        {
            var result = new List<BakedRoadPath>();
            if (specs == null) return result;
            for (int i = 0; i < specs.Count; i++)
            {
                if (specs[i] != null && specs[i].ControlPoints != null && specs[i].ControlPoints.Count >= 2)
                    result.Add(Bake(specs[i], profile, originY, rivers, lakes));
            }
            return result;
        }

        public static float ApplyToElevation(IReadOnlyList<BakedRoadPath>? roads, double worldX, double worldZ, float elevation)
        {
            if (roads == null || roads.Count == 0) return elevation;
            float result = elevation;
            for (int r = 0; r < roads.Count; r++)
            {
                BakedRoadPath road = roads[r];
                if (road == null || road.FlattenStrength <= 0f) continue;
                if (worldX < road.MinX || worldX > road.MaxX || worldZ < road.MinZ || worldZ > road.MaxZ) continue;

                if (TryEvaluateClosest(road, worldX, worldZ, out double distance, out float roadHeight))
                {
                    double halfWidth = road.Width * 0.5d;
                    double outerRadius = halfWidth + road.BlendWidth;
                    if (distance >= outerRadius) continue;

                    float blend;
                    if (distance <= halfWidth || road.BlendWidth <= 0.0001f)
                        blend = 1f;
                    else
                        blend = 1f - WorldSampler.SmoothStep(0f, 1f, (float)((distance - halfWidth) / road.BlendWidth));

                    result = WorldSampler.Lerp(result, roadHeight, blend * road.FlattenStrength);
                }
            }
            return result;
        }

        public static float EvaluateRoadWeight(IReadOnlyList<BakedRoadPath>? roads, double worldX, double worldZ)
        {
            if (roads == null || roads.Count == 0) return 0f;
            float best = 0f;
            for (int r = 0; r < roads.Count; r++)
            {
                BakedRoadPath road = roads[r];
                if (road == null) continue;
                if (worldX < road.MinX || worldX > road.MaxX || worldZ < road.MinZ || worldZ > road.MaxZ) continue;
                if (TryEvaluateClosest(road, worldX, worldZ, out double distance, out _))
                {
                    double halfWidth = road.Width * 0.5d;
                    double feather = Math.Max(0.25d, road.BlendWidth * 0.35d);
                    float w = 1f - WorldSampler.SmoothStep((float)halfWidth, (float)(halfWidth + feather), (float)distance);
                    if (w > best) best = w;
                }
            }
            return best;
        }

        public static bool TryEvaluateClosest(BakedRoadPath road, double worldX, double worldZ, out double distance, out float roadHeight)
        {
            distance = double.MaxValue;
            roadHeight = 0f;
            if (road == null || road.Samples == null || road.Samples.Count == 0) return false;
            if (road.Samples.Count == 1)
            {
                double dx = worldX - road.Samples[0].X;
                double dz = worldZ - road.Samples[0].Z;
                distance = Math.Sqrt(dx * dx + dz * dz);
                roadHeight = road.Samples[0].Elevation;
                return true;
            }

            for (int i = 1; i < road.Samples.Count; i++)
            {
                BakedRoadSample a = road.Samples[i - 1];
                BakedRoadSample b = road.Samples[i];
                double vx = b.X - a.X;
                double vz = b.Z - a.Z;
                double magSq = vx * vx + vz * vz;
                double t = magSq > 0.0 ? WorldSampler.Clamp01(((worldX - a.X) * vx + (worldZ - a.Z) * vz) / magSq) : 0.0;
                double cx = a.X + vx * t;
                double cz = a.Z + vz * t;
                double dx = worldX - cx;
                double dz = worldZ - cz;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                if (dist < distance)
                {
                    distance = dist;
                    roadHeight = WorldSampler.Lerp(a.Elevation, b.Elevation, (float)t);
                }
            }
            return true;
        }

        public static List<WorldPoint2> SubdivideCatmullRom(IReadOnlyList<WorldPoint2> controlPoints, int subdivisionsPerSegment)
        {
            var output = new List<WorldPoint2>();
            if (controlPoints.Count < 2)
            {
                for (int i = 0; i < controlPoints.Count; i++) output.Add(controlPoints[i]);
                return output;
            }

            int n = controlPoints.Count;
            for (int i = 0; i < n - 1; i++)
            {
                WorldPoint2 p0 = controlPoints[Math.Max(0, i - 1)];
                WorldPoint2 p1 = controlPoints[i];
                WorldPoint2 p2 = controlPoints[i + 1];
                WorldPoint2 p3 = controlPoints[Math.Min(n - 1, i + 2)];

                for (int step = 0; step < subdivisionsPerSegment; step++)
                {
                    double t = (double)step / subdivisionsPerSegment;
                    output.Add(CatmullRom(p0, p1, p2, p3, t));
                }
            }
            output.Add(controlPoints[n - 1]);
            return output;
        }

        private static WorldPoint2 CatmullRom(WorldPoint2 p0, WorldPoint2 p1, WorldPoint2 p2, WorldPoint2 p3, double t)
        {
            double t2 = t * t;
            double t3 = t2 * t;
            double x = 0.5 * ((2.0 * p1.X) + (-p0.X + p2.X) * t
                + (2.0 * p0.X - 5.0 * p1.X + 4.0 * p2.X - p3.X) * t2
                + (-p0.X + 3.0 * p1.X - 3.0 * p2.X + p3.X) * t3);
            double z = 0.5 * ((2.0 * p1.Z) + (-p0.Z + p2.Z) * t
                + (2.0 * p0.Z - 5.0 * p1.Z + 4.0 * p2.Z - p3.Z) * t2
                + (-p0.Z + 3.0 * p1.Z - 3.0 * p2.Z + p3.Z) * t3);
            return new WorldPoint2(x, z);
        }
    }
}
