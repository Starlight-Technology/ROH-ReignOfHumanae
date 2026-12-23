using System;
using System.Collections.Generic;

namespace Assets.Scripts.World
{
    public readonly struct ChunkCoord : IEquatable<ChunkCoord>, IComparable<ChunkCoord>
    {
        public readonly int X;
        public readonly int Z;

        public ChunkCoord(int x, int z)
        {
            X = x;
            Z = z;
        }

        public bool Equals(ChunkCoord other) => X == other.X && Z == other.Z;
        public override bool Equals(object? obj) => obj is ChunkCoord other && Equals(other);
        public override int GetHashCode() => unchecked((X * 397) ^ Z);
        public int CompareTo(ChunkCoord other)
        {
            int x = X.CompareTo(other.X);
            return x != 0 ? x : Z.CompareTo(other.Z);
        }

        public static bool operator ==(ChunkCoord left, ChunkCoord right) => left.Equals(right);
        public static bool operator !=(ChunkCoord left, ChunkCoord right) => !left.Equals(right);
        public override string ToString() => $"({X},{Z})";
    }

    // Square streaming range around a world position, sorted by X then Z.
    public static class ChunkInterest
    {
        public const int MaxRadius = 32;

        public static ChunkCoord[] ForPosition(double worldX, double worldZ, int chunkSizeMeters,
            int radiusInChunks)
        {
            if (chunkSizeMeters <= 0)
                throw new ArgumentOutOfRangeException(nameof(chunkSizeMeters));
            if (double.IsNaN(worldX) || double.IsInfinity(worldX))
                throw new ArgumentOutOfRangeException(nameof(worldX));
            if (double.IsNaN(worldZ) || double.IsInfinity(worldZ))
                throw new ArgumentOutOfRangeException(nameof(worldZ));
            if (radiusInChunks < 0 || radiusInChunks > MaxRadius)
                throw new ArgumentOutOfRangeException(nameof(radiusInChunks));

            int x = checked((int)Math.Floor(worldX / chunkSizeMeters));
            int z = checked((int)Math.Floor(worldZ / chunkSizeMeters));
            return Around(new ChunkCoord(x, z), radiusInChunks);
        }

        public static ChunkCoord[] Around(ChunkCoord center, int radiusInChunks)
        {
            if (radiusInChunks < 0 || radiusInChunks > MaxRadius)
                throw new ArgumentOutOfRangeException(nameof(radiusInChunks));

            int side = radiusInChunks * 2 + 1;
            long minX = (long)center.X - radiusInChunks;
            long maxX = (long)center.X + radiusInChunks;
            long minZ = (long)center.Z - radiusInChunks;
            long maxZ = (long)center.Z + radiusInChunks;
            if (minX < int.MinValue || maxX > int.MaxValue || minZ < int.MinValue || maxZ > int.MaxValue)
                throw new OverflowException("Chunk range exceeds the coordinate limits.");

            var result = new List<ChunkCoord>(side * side);
            for (long x = minX; x <= maxX; x++)
                for (long z = minZ; z <= maxZ; z++)
                    result.Add(new ChunkCoord((int)x, (int)z));
            return result.ToArray();
        }
    }
}
