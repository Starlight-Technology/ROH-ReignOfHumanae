#nullable enable
using System;
using System.Collections.Generic;

namespace ROH.WorldBuilder.Core
{
    public sealed class ChunkPreviewInfo
    {
        public WorldChunkCoord Coord { get; }
        public float MinElevation { get; }
        public float MaxElevation { get; }
        public int IntersectingRoadCount { get; }
        public int IntersectingPadCount { get; }

        public ChunkPreviewInfo(
            WorldChunkCoord coord,
            float minElevation,
            float maxElevation,
            int intersectingRoadCount,
            int intersectingPadCount)
        {
            Coord = coord;
            MinElevation = minElevation;
            MaxElevation = maxElevation;
            IntersectingRoadCount = intersectingRoadCount;
            IntersectingPadCount = intersectingPadCount;
        }
    }

    public sealed class RegionPreviewSummary
    {
        public IReadOnlyList<ChunkPreviewInfo> Chunks { get; }
        public int TotalChunks => Chunks.Count;
        public int TotalRoads { get; }
        public int UnwalkableRoadCount { get; }
        public int ValidPadCount { get; }
        public int RejectedPadCount { get; }
        public float MinElevation { get; }
        public float MaxElevation { get; }
        public IReadOnlyList<string> Warnings { get; }

        public RegionPreviewSummary(
            IReadOnlyList<ChunkPreviewInfo> chunks,
            int totalRoads,
            int unwalkableRoadCount,
            int validPadCount,
            int rejectedPadCount,
            float minElevation,
            float maxElevation,
            IReadOnlyList<string> warnings)
        {
            Chunks = chunks;
            TotalRoads = totalRoads;
            UnwalkableRoadCount = unwalkableRoadCount;
            ValidPadCount = validPadCount;
            RejectedPadCount = rejectedPadCount;
            MinElevation = minElevation;
            MaxElevation = maxElevation;
            Warnings = warnings;
        }
    }

    /// <summary>
    /// Deterministic, budgeted chunk queue for incremental region generation.
    /// Produces stable ordering (either row-major or nearest-to-focus chunk) with
    /// zero duplicate coordinates and supports reset and dry-run previews.
    /// </summary>
    public sealed class IncrementalChunkQueue
    {
        private readonly List<WorldChunkCoord> _ordered;
        private int _cursor;

        public IReadOnlyList<WorldChunkCoord> AllChunks => _ordered;
        public int TotalCount => _ordered.Count;
        public int CompletedCount => _cursor;
        public int RemainingCount => _ordered.Count - _cursor;
        public bool IsComplete => _cursor >= _ordered.Count;

        public IncrementalChunkQueue(IEnumerable<WorldChunkCoord> coords, WorldChunkCoord? focusChunk = null)
        {
            if (coords == null) throw new ArgumentNullException(nameof(coords));
            var seen = new HashSet<WorldChunkCoord>();
            _ordered = new List<WorldChunkCoord>();
            foreach (WorldChunkCoord c in coords)
            {
                if (seen.Add(c)) _ordered.Add(c);
            }

            if (focusChunk.HasValue)
            {
                WorldChunkCoord focus = focusChunk.Value;
                _ordered.Sort((a, b) =>
                {
                    long da = DistSq(a, focus);
                    long db = DistSq(b, focus);
                    int cmp = da.CompareTo(db);
                    if (cmp != 0) return cmp;
                    cmp = a.Z.CompareTo(b.Z);
                    return cmp != 0 ? cmp : a.X.CompareTo(b.X);
                });
            }
            else
            {
                _ordered.Sort((a, b) =>
                {
                    int cmp = a.Z.CompareTo(b.Z);
                    return cmp != 0 ? cmp : a.X.CompareTo(b.X);
                });
            }
        }

        public static IncrementalChunkQueue ForRectangle(
            int firstChunkX,
            int firstChunkZ,
            int countX,
            int countZ,
            Func<WorldChunkCoord, bool>? filter = null,
            WorldChunkCoord? focusChunk = null)
        {
            if (countX < 1) throw new ArgumentOutOfRangeException(nameof(countX));
            if (countZ < 1) throw new ArgumentOutOfRangeException(nameof(countZ));
            var list = new List<WorldChunkCoord>(countX * countZ);
            for (int z = 0; z < countZ; z++)
            for (int x = 0; x < countX; x++)
            {
                var coord = new WorldChunkCoord(firstChunkX + x, firstChunkZ + z);
                if (filter == null || filter(coord))
                    list.Add(coord);
            }
            return new IncrementalChunkQueue(list, focusChunk);
        }

        public IReadOnlyList<WorldChunkCoord> DequeueBatch(int budget)
        {
            if (budget < 1) throw new ArgumentOutOfRangeException(nameof(budget), "Batch budget must be at least 1.");
            if (IsComplete) return Array.Empty<WorldChunkCoord>();

            int count = Math.Min(budget, _ordered.Count - _cursor);
            var batch = new WorldChunkCoord[count];
            for (int i = 0; i < count; i++)
                batch[i] = _ordered[_cursor + i];
            _cursor += count;
            return batch;
        }

        public void Reset() => _cursor = 0;

        public static RegionPreviewSummary BuildPreview(
            WorldSamplerProfile profile,
            double originX,
            double originZ,
            IReadOnlyList<WorldChunkCoord> chunks,
            IReadOnlyList<BakedRoadPath>? roads,
            IReadOnlyList<ResolvedBuildingPad>? pads)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));

            var warnings = new List<string>();
            int unwalkableRoads = 0;
            if (roads != null)
            {
                for (int i = 0; i < roads.Count; i++)
                {
                    if (!roads[i].IsWalkable)
                    {
                        unwalkableRoads++;
                        warnings.Add($"Road '{roads[i].Id}' slope {roads[i].MaxSampledSlopeDegrees:0.0} deg exceeds limit {roads[i].MaxSlopeDegrees:0.0} deg.");
                    }
                }
            }

            int validPads = 0;
            int rejectedPads = 0;
            if (pads != null)
            {
                for (int i = 0; i < pads.Count; i++)
                {
                    if (pads[i].IsValid)
                    {
                        validPads++;
                    }
                    else
                    {
                        rejectedPads++;
                        warnings.Add($"Pad '{pads[i].Id}' rejected ({pads[i].Status}): {pads[i].Reason}");
                    }
                }
            }

            float globalMin = float.MaxValue;
            float globalMax = float.MinValue;
            var infos = new List<ChunkPreviewInfo>(chunks.Count);
            const int sampleSteps = 5;

            for (int i = 0; i < chunks.Count; i++)
            {
                WorldChunkCoord coord = chunks[i];
                double minX = originX + (double)coord.X * profile.ChunkSize;
                double minZ = originZ + (double)coord.Z * profile.ChunkSize;
                double maxX = minX + profile.ChunkSize;
                double maxZ = minZ + profile.ChunkSize;

                float chunkMin = float.MaxValue;
                float chunkMax = float.MinValue;
                for (int sz = 0; sz < sampleSteps; sz++)
                for (int sx = 0; sx < sampleSteps; sx++)
                {
                    double wx = minX + profile.ChunkSize * sx / (sampleSteps - 1);
                    double wz = minZ + profile.ChunkSize * sz / (sampleSteps - 1);
                    float h = WorldSampler.EvaluateShapedElevation(profile, wx, wz, null, null, roads, pads);
                    if (h < chunkMin) chunkMin = h;
                    if (h > chunkMax) chunkMax = h;
                }
                if (chunkMin < globalMin) globalMin = chunkMin;
                if (chunkMax > globalMax) globalMax = chunkMax;

                int roadCount = 0;
                if (roads != null)
                    for (int r = 0; r < roads.Count; r++)
                        if (roads[r].IntersectsBounds(minX, minZ, maxX, maxZ)) roadCount++;

                int padCount = 0;
                if (pads != null)
                    for (int p = 0; p < pads.Count; p++)
                        if (pads[p].IsValid && pads[p].IntersectsBounds(minX, minZ, maxX, maxZ)) padCount++;

                infos.Add(new ChunkPreviewInfo(coord, chunkMin, chunkMax, roadCount, padCount));
            }

            if (chunks.Count == 0)
            {
                globalMin = 0f;
                globalMax = 0f;
            }

            return new RegionPreviewSummary(
                infos,
                roads?.Count ?? 0,
                unwalkableRoads,
                validPads,
                rejectedPads,
                globalMin,
                globalMax,
                warnings);
        }

        private static long DistSq(WorldChunkCoord a, WorldChunkCoord b)
        {
            long dx = (long)a.X - b.X;
            long dz = (long)a.Z - b.Z;
            return dx * dx + dz * dz;
        }
    }
}
