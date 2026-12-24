#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    /// <summary>
    /// Pure deterministic terrain, climate and biome sampler shared by the Unity
    /// WorldBuilder editor generator and .NET tests. Uses double precision world
    /// coordinates so neighboring chunks and negative coordinates stay seamless.
    /// </summary>
    public static class WorldSampler
    {
        public static float EvaluateElevation(WorldSamplerProfile profile, double worldX, double worldZ)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            float broad = Fractal(profile, worldX, worldZ, profile.NoiseScale, 101u);
            float detail = Fractal(profile, worldX, worldZ, profile.NoiseScale * 0.19d, 211u);
            float ridge = 1f - Math.Abs(2f * broad - 1f);
            float normalized = Lerp(broad, ridge, profile.MountainRidge);
            normalized = Lerp(normalized, detail, profile.LandformDetail * 0.22f);

            if (profile.Landform != WorldLandformType.Noise)
            {
                float radius = Math.Max(1f, profile.IslandRadius);
                double distance;
                if (profile.Landform == WorldLandformType.Archipelago)
                {
                    double spacing = radius * 2.4d;
                    long cellX = (long)Math.Floor((worldX - profile.IslandCenterX) / spacing);
                    long cellZ = (long)Math.Floor((worldZ - profile.IslandCenterZ) / spacing);
                    double nearest = double.MaxValue;
                    for (long z = cellZ - 1; z <= cellZ + 1; z++)
                    for (long x = cellX - 1; x <= cellX + 1; x++)
                    {
                        double centerX = profile.IslandCenterX + (x - 0.3d + Hash01(x, z, (uint)profile.Seed + 1709u) * 0.6d) * spacing;
                        double centerZ = profile.IslandCenterZ + (z - 0.3d + Hash01(x, z, (uint)profile.Seed + 1741u) * 0.6d) * spacing;
                        double dx = worldX - centerX;
                        double dz = worldZ - centerZ;
                        nearest = Math.Min(nearest, Math.Sqrt(dx * dx + dz * dz));
                    }
                    distance = nearest;
                }
                else
                {
                    double dx = worldX - profile.IslandCenterX;
                    double dz = worldZ - profile.IslandCenterZ;
                    distance = Math.Sqrt(dx * dx + dz * dz);
                }

                double coastNoise = (Fractal(profile, worldX, worldZ, radius * 0.22d, 1789u) - 0.5f) * radius * 0.18d;
                distance += coastNoise;
                float d = (float)distance;
                float landMask;
                if (profile.Landform == WorldLandformType.Atoll)
                {
                    float inner = SmoothStep(radius * 0.52f, radius * 0.66f, d);
                    float outer = 1f - SmoothStep(radius * 0.92f, radius * 1.08f, d);
                    landMask = inner * outer;
                }
                else
                {
                    landMask = 1f - SmoothStep(radius * 0.82f, radius * 1.08f, d);
                }
                normalized = Lerp(profile.ShorelineHeight, normalized, landMask);
            }

            return profile.BaseElevation + normalized * Math.Max(0f, profile.VerticalSize - profile.BaseElevation);
        }

        public static float EvaluateShapedElevation(
            WorldSamplerProfile profile,
            double worldX,
            double worldZ,
            IReadOnlyList<WorldRiverSpec>? rivers,
            IReadOnlyList<WorldLakeSpec>? lakes,
            IReadOnlyList<BakedRoadPath>? roads,
            IReadOnlyList<ResolvedBuildingPad>? pads)
        {
            float elevation = EvaluateElevation(profile, worldX, worldZ);
            if (rivers != null && rivers.Count > 0)
                elevation = CarveRivers(rivers, worldX, worldZ, elevation);
            if (lakes != null && lakes.Count > 0)
                elevation = CarveLakes(lakes, worldX, worldZ, elevation);
            if (roads != null && roads.Count > 0)
                elevation = WorldRoadPlanner.ApplyToElevation(roads, worldX, worldZ, elevation);
            if (pads != null && pads.Count > 0)
                elevation = WorldBuildingPadPlanner.ApplyToElevation(pads, worldX, worldZ, elevation);
            return Clamp(elevation, 0f, profile.VerticalSize);
        }

        public static float[,] SampleChunkHeightmap(
            WorldSamplerProfile profile,
            double originX,
            double originZ,
            int chunkX,
            int chunkZ,
            IReadOnlyList<WorldRiverSpec>? rivers = null,
            IReadOnlyList<WorldLakeSpec>? lakes = null,
            IReadOnlyList<BakedRoadPath>? roads = null,
            IReadOnlyList<ResolvedBuildingPad>? pads = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            int resolution = profile.HeightmapResolution;
            int last = resolution - 1;
            double chunkOriginX = originX + (double)chunkX * profile.ChunkSize;
            double chunkOriginZ = originZ + (double)chunkZ * profile.ChunkSize;
            var map = new float[resolution, resolution];

            for (int z = 0; z <= last; z++)
            for (int x = 0; x <= last; x++)
            {
                double worldX = chunkOriginX + (double)profile.ChunkSize * x / last;
                double worldZ = chunkOriginZ + (double)profile.ChunkSize * z / last;
                float elevation = EvaluateShapedElevation(profile, worldX, worldZ, rivers, lakes, roads, pads);
                map[z, x] = Clamp01(elevation / profile.VerticalSize);
            }

            return map;
        }

        public static float CarveRivers(IReadOnlyList<WorldRiverSpec>? rivers, double x, double z, float elevation)
        {
            if (rivers == null) return Math.Max(0f, elevation);
            for (int i = 0; i < rivers.Count; i++)
            {
                WorldRiverSpec river = rivers[i];
                if (river == null || river.Points == null || river.Points.Count == 0) continue;
                double distance = DistanceToPolyline(river.Points, x, z);
                float normalized = Clamp01((float)(distance / Math.Max(0.1d, river.Width * 0.5d)));
                float channel = 1f - SmoothStep(0f, 1f, normalized);
                elevation -= channel * river.Depth;
            }
            return Math.Max(0f, elevation);
        }

        public static float CarveLakes(IReadOnlyList<WorldLakeSpec>? lakes, double x, double z, float elevation)
        {
            if (lakes == null) return Math.Max(0f, elevation);
            for (int i = 0; i < lakes.Count; i++)
            {
                WorldLakeSpec lake = lakes[i];
                if (lake == null) continue;
                double dx = x - lake.Center.X;
                double dz = z - lake.Center.Z;
                double distance = Math.Sqrt(dx * dx + dz * dz);
                float normalized = Clamp01((float)(distance / Math.Max(1d, lake.Radius)));
                float basin = 1f - SmoothStep(0.65f, 1f, normalized);
                elevation -= basin * lake.Depth;
            }
            return Math.Max(0f, elevation);
        }

        public static float EvaluateTemperature(WorldSamplerProfile profile, double worldX, double worldZ, float elevation)
        {
            return Clamp01(profile.TemperatureBias
                + (Noise(profile, worldX, worldZ, profile.NoiseScale * 3.7d, 431u) - 0.5f) * 0.8f
                - (elevation / Math.Max(0.001f, profile.VerticalSize)) * 0.2f);
        }

        public static float EvaluateMoisture(WorldSamplerProfile profile, double worldX, double worldZ)
        {
            return Clamp01(profile.MoistureBias
                + (Noise(profile, worldX, worldZ, profile.NoiseScale * 2.3d, 947u) - 0.5f) * 0.9f);
        }

        public static int FindBiomeIndex(IReadOnlyList<WorldBiomeParameters> biomes, float temperature, float moisture, float normalizedElevation)
        {
            if (biomes == null || biomes.Count == 0) return -1;
            int bestIndex = -1;
            float bestScore = -1f;
            for (int i = 0; i < biomes.Count; i++)
            {
                WorldBiomeParameters biome = biomes[i];
                if (biome == null) continue;
                float score = RangeFit(temperature, biome.MinimumTemperature, biome.MaximumTemperature)
                    * RangeFit(moisture, biome.MinimumMoisture, biome.MaximumMoisture)
                    * RangeFit(normalizedElevation, biome.MinimumElevation, biome.MaximumElevation);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = i;
                }
            }
            return bestIndex;
        }

        public static float EstimateSlopeDegrees(float[,] heights, float normalizedX, float normalizedZ, float verticalSize, float horizontalSize)
        {
            int maxZ = heights.GetLength(0) - 1;
            int maxX = heights.GetLength(1) - 1;
            float stepX = 1f / Math.Max(1, maxX);
            float stepZ = 1f / Math.Max(1, maxZ);
            float left = SampleHeight(heights, Clamp01(normalizedX - stepX), normalizedZ);
            float right = SampleHeight(heights, Clamp01(normalizedX + stepX), normalizedZ);
            float down = SampleHeight(heights, normalizedX, Clamp01(normalizedZ - stepZ));
            float up = SampleHeight(heights, normalizedX, Clamp01(normalizedZ + stepZ));
            float verticalStepX = (right - left) * verticalSize * 0.5f;
            float verticalStepZ = (up - down) * verticalSize * 0.5f;
            float horizontalStep = horizontalSize / Math.Max(1, maxX);
            return (float)(Math.Atan(Math.Sqrt(verticalStepX * verticalStepX + verticalStepZ * verticalStepZ) / Math.Max(0.001f, horizontalStep)) * (180.0 / Math.PI));
        }

        public static float EstimateWorldSlopeDegrees(WorldSamplerProfile profile, double worldX, double worldZ, double step = 2.0)
        {
            double s = Math.Max(0.25d, step);
            float left = EvaluateElevation(profile, worldX - s, worldZ);
            float right = EvaluateElevation(profile, worldX + s, worldZ);
            float down = EvaluateElevation(profile, worldX, worldZ - s);
            float up = EvaluateElevation(profile, worldX, worldZ + s);
            double dx = (right - left) / (2.0 * s);
            double dz = (up - down) / (2.0 * s);
            return (float)(Math.Atan(Math.Sqrt(dx * dx + dz * dz)) * (180.0 / Math.PI));
        }

        public static float SampleHeight(float[,] map, float normalizedX, float normalizedZ)
        {
            int maxZ = map.GetLength(0) - 1;
            int maxX = map.GetLength(1) - 1;
            int iz = (int)Math.Round(Clamp01(normalizedZ) * maxZ);
            int ix = (int)Math.Round(Clamp01(normalizedX) * maxX);
            return map[iz, ix];
        }

        public static float RangeFit(float value, float min, float max)
        {
            if (max < min)
            {
                float tmp = min;
                min = max;
                max = tmp;
            }
            if (value >= min && value <= max) return 1f;
            float width = Math.Max(0.05f, max - min);
            return Clamp01(1f - (value < min ? min - value : value - max) / width);
        }

        public static double DistanceToPolyline(IReadOnlyList<WorldPoint2> points, double x, double z)
        {
            if (points == null || points.Count == 0) return double.MaxValue;
            if (points.Count == 1)
            {
                double dx = x - points[0].X;
                double dz = z - points[0].Z;
                return Math.Sqrt(dx * dx + dz * dz);
            }
            double best = double.MaxValue;
            for (int i = 1; i < points.Count; i++)
            {
                double ax = points[i - 1].X;
                double az = points[i - 1].Z;
                double vx = points[i].X - ax;
                double vz = points[i].Z - az;
                double magSq = vx * vx + vz * vz;
                double t = magSq > 0.0 ? Clamp01(((x - ax) * vx + (z - az) * vz) / magSq) : 0.0;
                double cx = ax + vx * t;
                double cz = az + vz * t;
                double dx = x - cx;
                double dz = z - cz;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                if (dist < best) best = dist;
            }
            return best;
        }

        public static float Fractal(WorldSamplerProfile profile, double x, double z, double scale, uint salt)
        {
            double amplitude = 1d;
            double total = 0d;
            double weight = 0d;
            double frequency = 1d;
            for (int i = 0; i < profile.NoiseOctaves; i++)
            {
                total += (Noise(profile, x, z, scale / frequency, salt + (uint)i * 977u) - 0.5d) * amplitude;
                weight += amplitude;
                amplitude *= profile.Persistence;
                frequency *= profile.Lacunarity;
            }
            return weight <= 0d ? 0.5f : Clamp01((float)(0.5d + total / weight));
        }

        public static float Noise(WorldSamplerProfile profile, double x, double z, double scale, uint salt)
        {
            double sx = (x + profile.Seed * 0.1231d) / Math.Max(0.001d, scale);
            double sz = (z - profile.Seed * 0.3187d) / Math.Max(0.001d, scale);
            long ix = (long)Math.Floor(sx);
            long iz = (long)Math.Floor(sz);
            float fx = (float)(sx - ix);
            float fz = (float)(sz - iz);
            fx = fx * fx * (3f - 2f * fx);
            fz = fz * fz * (3f - 2f * fz);
            float a = Lerp(Hash01(ix, iz, salt), Hash01(ix + 1, iz, salt), fx);
            float b = Lerp(Hash01(ix, iz + 1, salt), Hash01(ix + 1, iz + 1, salt), fx);
            return Lerp(a, b, fz);
        }

        public static float Hash01(long x, long z, uint seed) => (HashCode(x, z, seed) & 0x00ffffff) / 16777215f;

        public static int HashCode(long x, long z, uint seed)
        {
            unchecked
            {
                ulong h = (ulong)x * 0x9E3779B185EBCA87UL ^ (ulong)z * 0xC2B2AE3D27D4EB4FUL ^ seed;
                h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
                h ^= h >> 27; h *= 0x94D049BB133111EBUL;
                h ^= h >> 31;
                return (int)h;
            }
        }

        public static int FloorDiv(int value, int divisor) => (int)Math.Floor((double)value / divisor);

        public static float SmoothStep(float from, float to, float value)
        {
            float t = Clamp01((value - from) / Math.Max(0.000001f, to - from));
            return t * t * (3f - 2f * t);
        }

        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        public static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);
        public static double Clamp01(double value) => value < 0.0 ? 0.0 : (value > 1.0 ? 1.0 : value);
        public static float Clamp(float value, float min, float max) => value < min ? min : (value > max ? max : value);
    }
}
