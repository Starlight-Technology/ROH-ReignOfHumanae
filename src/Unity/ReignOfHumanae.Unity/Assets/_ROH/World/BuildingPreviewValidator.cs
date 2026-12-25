#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Assets.Scripts.World
{
    public enum LocalBuildPreviewStatus
    {
        Ready = 0,
        Invalid = 1,
        OutOfBounds = 2,
        OutOfRange = 3,
        SlopeTooSteep = 4,
        Occupied = 5,
        InsufficientResources = 6
    }

    public sealed class LocalBuildFootprint
    {
        public string PrefabId { get; }
        public double Width { get; }
        public double Depth { get; }
        public float MaxSlopeDegrees { get; }
        public float MaxInteractDistanceMeters { get; }
        public IReadOnlyDictionary<string, long> Cost { get; }

        public LocalBuildFootprint(
            string prefabId,
            double width,
            double depth,
            float maxSlopeDegrees,
            float maxInteractDistanceMeters,
            IDictionary<string, long>? cost = null)
        {
            if (string.IsNullOrWhiteSpace(prefabId))
                throw new ArgumentException("Prefab ID is required.", nameof(prefabId));
            if (width <= 0.0 || double.IsNaN(width) || double.IsInfinity(width))
                throw new ArgumentOutOfRangeException(nameof(width));
            if (depth <= 0.0 || double.IsNaN(depth) || double.IsInfinity(depth))
                throw new ArgumentOutOfRangeException(nameof(depth));
            if (maxSlopeDegrees <= 0f || maxSlopeDegrees > 89f)
                throw new ArgumentOutOfRangeException(nameof(maxSlopeDegrees));
            if (maxInteractDistanceMeters <= 0f)
                throw new ArgumentOutOfRangeException(nameof(maxInteractDistanceMeters));

            PrefabId = prefabId;
            Width = width;
            Depth = depth;
            MaxSlopeDegrees = maxSlopeDegrees;
            MaxInteractDistanceMeters = maxInteractDistanceMeters;
            var copy = new Dictionary<string, long>(StringComparer.Ordinal);
            if (cost != null)
            {
                foreach (var pair in cost)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value > 0)
                        copy[pair.Key] = pair.Value;
                }
            }
            Cost = new ReadOnlyDictionary<string, long>(copy);
        }
    }

    public sealed class LocalBuildPreviewResult
    {
        public bool CanShowValidGhost => Status == LocalBuildPreviewStatus.Ready;
        public LocalBuildPreviewStatus Status { get; }
        public string Reason { get; }
        public float EstimatedSlopeDegrees { get; }

        public LocalBuildPreviewResult(LocalBuildPreviewStatus status, string reason, float estimatedSlopeDegrees)
        {
            Status = status;
            Reason = reason ?? string.Empty;
            EstimatedSlopeDegrees = estimatedSlopeDegrees;
        }
    }

    /// <summary>
    /// Client-side ghost-placement preview helper mirroring BuildingPipeline checks.
    /// UNTRUSTED: used only for immediate visual feedback (green/red ghost).
    /// Server-side BuildingPipeline remains the sole authority for placement,
    /// ownership, cost, collision and persistence.
    /// </summary>
    public static class BuildingPreviewValidator
    {
        public static LocalBuildPreviewResult Evaluate(
            int chunkSizeMeters,
            int chunkX,
            int chunkZ,
            double localX,
            double y,
            double localZ,
            double playerWorldX,
            double playerWorldY,
            double playerWorldZ,
            float estimatedSlopeDegrees,
            string prefabId,
            IReadOnlyDictionary<string, LocalBuildFootprint> catalog,
            IEnumerable<ChunkPiece> existingPieces,
            IReadOnlyDictionary<string, long>? playerBalances = null)
        {
            if (chunkSizeMeters <= 0 || catalog == null || existingPieces == null ||
                string.IsNullOrWhiteSpace(prefabId) ||
                !catalog.TryGetValue(prefabId, out var footprint) ||
                double.IsNaN(localX) || double.IsInfinity(localX) ||
                double.IsNaN(y) || double.IsInfinity(y) ||
                double.IsNaN(localZ) || double.IsInfinity(localZ))
            {
                return new LocalBuildPreviewResult(LocalBuildPreviewStatus.Invalid, "Invalid placement input.", estimatedSlopeDegrees);
            }

            if (localX < footprint.Width / 2.0 || localX > chunkSizeMeters - footprint.Width / 2.0 ||
                localZ < footprint.Depth / 2.0 || localZ > chunkSizeMeters - footprint.Depth / 2.0)
            {
                return new LocalBuildPreviewResult(LocalBuildPreviewStatus.OutOfBounds, "Footprint crosses chunk boundary.", estimatedSlopeDegrees);
            }

            double worldX = (double)chunkX * chunkSizeMeters + localX;
            double worldZ = (double)chunkZ * chunkSizeMeters + localZ;
            double dx = worldX - playerWorldX;
            double dy = y - playerWorldY;
            double dz = worldZ - playerWorldZ;
            double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (double.IsNaN(distance) || distance > footprint.MaxInteractDistanceMeters)
            {
                return new LocalBuildPreviewResult(
                    LocalBuildPreviewStatus.OutOfRange,
                    $"Target is {distance:0.0} m away (limit {footprint.MaxInteractDistanceMeters:0.0} m).",
                    estimatedSlopeDegrees);
            }

            if (float.IsNaN(estimatedSlopeDegrees) || float.IsInfinity(estimatedSlopeDegrees) ||
                estimatedSlopeDegrees > footprint.MaxSlopeDegrees)
            {
                return new LocalBuildPreviewResult(
                    LocalBuildPreviewStatus.SlopeTooSteep,
                    $"Slope {estimatedSlopeDegrees:0.0} deg exceeds limit {footprint.MaxSlopeDegrees:0.0} deg.",
                    estimatedSlopeDegrees);
            }

            foreach (var piece in existingPieces)
            {
                if (!catalog.TryGetValue(piece.PrefabId, out var other))
                    continue;
                if (Math.Abs(localX - piece.LocalX) < (footprint.Width + other.Width) / 2.0 &&
                    Math.Abs(localZ - piece.LocalZ) < (footprint.Depth + other.Depth) / 2.0)
                {
                    return new LocalBuildPreviewResult(
                        LocalBuildPreviewStatus.Occupied,
                        $"Overlaps existing '{piece.PrefabId}'.",
                        estimatedSlopeDegrees);
                }
            }

            if (playerBalances != null)
            {
                foreach (var pair in footprint.Cost)
                {
                    long have = playerBalances.TryGetValue(pair.Key, out long bal) ? bal : 0;
                    if (have < pair.Value)
                    {
                        return new LocalBuildPreviewResult(
                            LocalBuildPreviewStatus.InsufficientResources,
                            $"Missing resource '{pair.Key}' ({have}/{pair.Value}).",
                            estimatedSlopeDegrees);
                    }
                }
            }

            return new LocalBuildPreviewResult(LocalBuildPreviewStatus.Ready, "Ready for server validation.", estimatedSlopeDegrees);
        }
    }
}
