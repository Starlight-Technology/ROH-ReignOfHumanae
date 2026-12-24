#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    public enum PadValidationStatus
    {
        Valid = 0,
        InvalidDimensions = 1,
        TooSteep = 2,
        OverlapsPad = 3,
        OverlapsRoad = 4,
        OverlapsWater = 5
    }

    public sealed class ResolvedBuildingPad
    {
        public string Id { get; }
        public WorldPoint2 Center { get; }
        public float WidthX { get; }
        public float DepthZ { get; }
        public float RotationDegrees { get; }
        public float BlendWidth { get; }
        public float TargetElevation { get; }
        public float SampledSlopeDegrees { get; }
        public PadValidationStatus Status { get; }
        public string Reason { get; }
        public double MinX { get; }
        public double MaxX { get; }
        public double MinZ { get; }
        public double MaxZ { get; }
        internal double CosAngle { get; }
        internal double SinAngle { get; }

        public bool IsValid => Status == PadValidationStatus.Valid;

        public ResolvedBuildingPad(
            string id,
            WorldPoint2 center,
            float widthX,
            float depthZ,
            float rotationDegrees,
            float blendWidth,
            float targetElevation,
            float sampledSlopeDegrees,
            PadValidationStatus status,
            string reason)
        {
            Id = id;
            Center = center;
            WidthX = widthX;
            DepthZ = depthZ;
            RotationDegrees = rotationDegrees;
            BlendWidth = Math.Max(0f, blendWidth);
            TargetElevation = targetElevation;
            SampledSlopeDegrees = sampledSlopeDegrees;
            Status = status;
            Reason = reason;

            double rad = rotationDegrees * (Math.PI / 180.0);
            CosAngle = Math.Cos(-rad);
            SinAngle = Math.Sin(-rad);
            double hx = Math.Max(0f, widthX) * 0.5d + BlendWidth;
            double hz = Math.Max(0f, depthZ) * 0.5d + BlendWidth;
            double radius = Math.Sqrt(hx * hx + hz * hz);
            MinX = center.X - radius;
            MaxX = center.X + radius;
            MinZ = center.Z - radius;
            MaxZ = center.Z + radius;
        }

        public bool IntersectsBounds(double minX, double minZ, double maxX, double maxZ)
        {
            return MaxX >= minX && MinX <= maxX && MaxZ >= minZ && MinZ <= maxZ;
        }

        public double DistanceOutsideCore(double worldX, double worldZ)
        {
            double dx = worldX - Center.X;
            double dz = worldZ - Center.Z;
            double lx = dx * CosAngle - dz * SinAngle;
            double lz = dx * SinAngle + dz * CosAngle;
            double ox = Math.Max(0.0, Math.Abs(lx) - WidthX * 0.5d);
            double oz = Math.Max(0.0, Math.Abs(lz) - DepthZ * 0.5d);
            return Math.Sqrt(ox * ox + oz * oz);
        }

        public double BoundingRadiusCore()
        {
            double hx = WidthX * 0.5d;
            double hz = DepthZ * 0.5d;
            return Math.Sqrt(hx * hx + hz * hz);
        }
    }

    public static class WorldBuildingPadPlanner
    {
        public static List<ResolvedBuildingPad> ResolveAll(
            IReadOnlyList<WorldBuildingPadSpec>? specs,
            WorldSamplerProfile profile,
            IReadOnlyList<WorldRiverSpec>? rivers = null,
            IReadOnlyList<WorldLakeSpec>? lakes = null,
            IReadOnlyList<BakedRoadPath>? roads = null)
        {
            var resolved = new List<ResolvedBuildingPad>();
            if (specs == null) return resolved;

            for (int i = 0; i < specs.Count; i++)
            {
                WorldBuildingPadSpec spec = specs[i];
                if (spec == null) continue;
                resolved.Add(ResolveOne(spec, profile, rivers, lakes, roads, resolved));
            }
            return resolved;
        }

        public static ResolvedBuildingPad ResolveOne(
            WorldBuildingPadSpec spec,
            WorldSamplerProfile profile,
            IReadOnlyList<WorldRiverSpec>? rivers,
            IReadOnlyList<WorldLakeSpec>? lakes,
            IReadOnlyList<BakedRoadPath>? roads,
            IReadOnlyList<ResolvedBuildingPad>? existingAccepted)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            string id = string.IsNullOrWhiteSpace(spec.Id) ? "pad" : spec.Id;
            if (spec.WidthX <= 0f || spec.DepthZ <= 0f)
                return new ResolvedBuildingPad(id, spec.Center, spec.WidthX, spec.DepthZ, spec.RotationDegrees,
                    spec.BlendWidth, 0f, 0f, PadValidationStatus.InvalidDimensions, "Pad width and depth must be positive.");

            float centerH = SampleBase(profile, rivers, lakes, spec.Center.X, spec.Center.Z);
            double hx = spec.WidthX * 0.5d;
            double hz = spec.DepthZ * 0.5d;
            double rad = spec.RotationDegrees * (Math.PI / 180.0);
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double[] lx = { -hx, hx, -hx, hx };
            double[] lz = { -hz, -hz, hz, hz };

            float sum = centerH;
            float minH = centerH;
            float maxH = centerH;
            for (int c = 0; c < 4; c++)
            {
                double wx = spec.Center.X + lx[c] * cos - lz[c] * sin;
                double wz = spec.Center.Z + lx[c] * sin + lz[c] * cos;
                float h = SampleBase(profile, rivers, lakes, wx, wz);
                sum += h;
                if (h < minH) minH = h;
                if (h > maxH) maxH = h;
            }

            float target = spec.HasExplicitHeight ? WorldSampler.Clamp(spec.TargetElevation, 0f, profile.VerticalSize) : sum / 5f;
            double diagonal = Math.Sqrt(spec.WidthX * spec.WidthX + spec.DepthZ * spec.DepthZ);
            float approxSlope = (float)(Math.Atan2(maxH - minH, Math.Max(0.01, diagonal)) * (180.0 / Math.PI));

            if (approxSlope > spec.MaxSlopeDegrees)
                return new ResolvedBuildingPad(id, spec.Center, spec.WidthX, spec.DepthZ, spec.RotationDegrees,
                    spec.BlendWidth, target, approxSlope, PadValidationStatus.TooSteep,
                    $"Estimated slope {approxSlope:0.0} deg exceeds limit {spec.MaxSlopeDegrees:0.0} deg.");

            if (OverlapsWater(spec.Center, Math.Max(hx, hz), profile, lakes, rivers))
                return new ResolvedBuildingPad(id, spec.Center, spec.WidthX, spec.DepthZ, spec.RotationDegrees,
                    spec.BlendWidth, target, approxSlope, PadValidationStatus.OverlapsWater,
                    "Building pad overlaps water (sea, lake or river channel).");

            if (roads != null)
            {
                double padRadius = Math.Sqrt(hx * hx + hz * hz);
                for (int r = 0; r < roads.Count; r++)
                {
                    BakedRoadPath road = roads[r];
                    if (road == null) continue;
                    if (WorldRoadPlanner.TryEvaluateClosest(road, spec.Center.X, spec.Center.Z, out double dist, out _))
                    {
                        if (dist < road.Width * 0.5d + padRadius * 0.75d)
                            return new ResolvedBuildingPad(id, spec.Center, spec.WidthX, spec.DepthZ, spec.RotationDegrees,
                                spec.BlendWidth, target, approxSlope, PadValidationStatus.OverlapsRoad,
                                $"Building pad overlaps road '{road.Id}'.");
                    }
                }
            }

            if (existingAccepted != null)
            {
                double padRadius = Math.Sqrt(hx * hx + hz * hz);
                for (int i = 0; i < existingAccepted.Count; i++)
                {
                    ResolvedBuildingPad other = existingAccepted[i];
                    if (other == null || !other.IsValid) continue;
                    double dx = spec.Center.X - other.Center.X;
                    double dz = spec.Center.Z - other.Center.Z;
                    double dist = Math.Sqrt(dx * dx + dz * dz);
                    if (dist < padRadius + other.BoundingRadiusCore())
                        return new ResolvedBuildingPad(id, spec.Center, spec.WidthX, spec.DepthZ, spec.RotationDegrees,
                            spec.BlendWidth, target, approxSlope, PadValidationStatus.OverlapsPad,
                            $"Building pad overlaps '{other.Id}'.");
                }
            }

            return new ResolvedBuildingPad(id, spec.Center, spec.WidthX, spec.DepthZ, spec.RotationDegrees,
                spec.BlendWidth, target, approxSlope, PadValidationStatus.Valid, "OK");
        }

        public static float ApplyToElevation(IReadOnlyList<ResolvedBuildingPad>? pads, double worldX, double worldZ, float elevation)
        {
            if (pads == null || pads.Count == 0) return elevation;
            float result = elevation;
            for (int i = 0; i < pads.Count; i++)
            {
                ResolvedBuildingPad pad = pads[i];
                if (pad == null || !pad.IsValid) continue;
                if (worldX < pad.MinX || worldX > pad.MaxX || worldZ < pad.MinZ || worldZ > pad.MaxZ) continue;

                double distance = pad.DistanceOutsideCore(worldX, worldZ);
                if (distance >= pad.BlendWidth && pad.BlendWidth > 0f) continue;

                float blend;
                if (distance <= 0.0001 || pad.BlendWidth <= 0.0001f)
                    blend = distance <= 0.0001 ? 1f : 0f;
                else
                    blend = 1f - WorldSampler.SmoothStep(0f, 1f, (float)(distance / pad.BlendWidth));

                if (blend > 0f)
                    result = WorldSampler.Lerp(result, pad.TargetElevation, blend);
            }
            return result;
        }

        private static bool OverlapsWater(
            WorldPoint2 center,
            double radius,
            WorldSamplerProfile profile,
            IReadOnlyList<WorldLakeSpec>? lakes,
            IReadOnlyList<WorldRiverSpec>? rivers)
        {
            if (profile.Landform != WorldLandformType.Noise)
            {
                float seaLevel = profile.BaseElevation + profile.ShorelineHeight * Math.Max(0f, profile.VerticalSize - profile.BaseElevation);
                if (WorldSampler.EvaluateElevation(profile, center.X, center.Z) <= seaLevel + 0.1f)
                    return true;
            }
            if (lakes != null)
            {
                for (int i = 0; i < lakes.Count; i++)
                {
                    WorldLakeSpec lake = lakes[i];
                    if (lake == null) continue;
                    double dx = center.X - lake.Center.X;
                    double dz = center.Z - lake.Center.Z;
                    if (Math.Sqrt(dx * dx + dz * dz) < lake.Radius + radius) return true;
                }
            }
            if (rivers != null)
            {
                for (int i = 0; i < rivers.Count; i++)
                {
                    WorldRiverSpec river = rivers[i];
                    if (river == null || river.Points == null || river.Points.Count == 0) continue;
                    if (WorldSampler.DistanceToPolyline(river.Points, center.X, center.Z) < river.Width * 0.5d + radius)
                        return true;
                }
            }
            return false;
        }

        private static float SampleBase(WorldSamplerProfile profile, IReadOnlyList<WorldRiverSpec>? rivers, IReadOnlyList<WorldLakeSpec>? lakes, double x, double z)
        {
            float h = WorldSampler.EvaluateElevation(profile, x, z);
            h = WorldSampler.CarveRivers(rivers, x, z, h);
            h = WorldSampler.CarveLakes(lakes, x, z, h);
            return h;
        }
    }
}
