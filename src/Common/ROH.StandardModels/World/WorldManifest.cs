using MessagePack;

using System;

namespace ROH.StandardModels.World
{
    [MessagePackObject]
    public sealed class WorldManifest
    {
        public const int MaxChunkObjects = 1024;

        [Key(0)] public string WorldId { get; }
        [Key(1)] public int BaseVersion { get; }
        [Key(2)] public int GeneratorVersion { get; }
        [Key(3)] public int Seed { get; }
        [Key(4)] public int ChunkSizeMeters { get; }
        [Key(5)] public int CatalogVersion { get; }

        public WorldManifest(string worldId, int baseVersion, int generatorVersion, int seed,
            int chunkSizeMeters, int catalogVersion)
        {
            if (string.IsNullOrWhiteSpace(worldId))
                throw new ArgumentException("World ID is required.", nameof(worldId));
            if (baseVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(baseVersion));
            if (generatorVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(generatorVersion));
            if (chunkSizeMeters <= 0)
                throw new ArgumentOutOfRangeException(nameof(chunkSizeMeters));
            if (catalogVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(catalogVersion));

            WorldId = worldId;
            BaseVersion = baseVersion;
            GeneratorVersion = generatorVersion;
            Seed = seed;
            ChunkSizeMeters = chunkSizeMeters;
            CatalogVersion = catalogVersion;
        }

        public bool IsCompatibleWith(WorldManifest other) =>
            WorldId == other.WorldId && BaseVersion == other.BaseVersion &&
            GeneratorVersion == other.GeneratorVersion && Seed == other.Seed &&
            ChunkSizeMeters == other.ChunkSizeMeters && CatalogVersion == other.CatalogVersion;

        // World origin (0,0), X/Z in metres. Each chunk owns its lower edge only.
        public (int X, int Z) GetChunk(double x, double z) => (Index(x), Index(z));

        private int Index(double metres)
        {
            if (double.IsNaN(metres) || double.IsInfinity(metres))
                throw new ArgumentOutOfRangeException(nameof(metres));

            return checked((int)Math.Floor(metres / ChunkSizeMeters));
        }
    }
}
