using MessagePack;

using System;
using System.Collections.Generic;

namespace ROH.StandardModels.World
{
    [MessagePackObject]
    public sealed class PrefabDefinition
    {
        [Key(0)] public string Id { get; }
        [Key(1)] public float Width { get; }
        [Key(2)] public float Height { get; }
        [Key(3)] public float Depth { get; }

        // Dimensions in metres, with the pivot at the centre of the footprint.
        public PrefabDefinition(string id, float width, float height, float depth)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64)
                throw new ArgumentException("Invalid prefab ID.", nameof(id));
            foreach (char c in id)
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-' || c == '_'))
                    throw new ArgumentException("Invalid prefab ID.", nameof(id));

            Id = id;
            Width = Dimension(width, nameof(width));
            Height = Dimension(height, nameof(height));
            Depth = Dimension(depth, nameof(depth));
        }

        public bool FitsInChunk(WorldManifest world, double localX, double localZ) =>
            localX >= Width / 2d && localX <= world.ChunkSizeMeters - Width / 2d &&
            localZ >= Depth / 2d && localZ <= world.ChunkSizeMeters - Depth / 2d;

        private static float Dimension(float value, string name) =>
            value > 0 && !float.IsInfinity(value) ? value : throw new ArgumentOutOfRangeException(name);
    }

    [MessagePackObject]
    public sealed class PrefabCatalog
    {
        private readonly Dictionary<string, PrefabDefinition> _byId = new Dictionary<string, PrefabDefinition>(StringComparer.Ordinal);

        [Key(0)] public int Version { get; }
        [Key(1)] public IReadOnlyList<PrefabDefinition> Entries { get; }

        public PrefabCatalog(int version, IReadOnlyList<PrefabDefinition> entries)
        {
            if (version <= 0)
                throw new ArgumentOutOfRangeException(nameof(version));
            if (entries == null)
                throw new ArgumentNullException(nameof(entries));

            var copy = new List<PrefabDefinition>(entries);
            foreach (var entry in copy)
            {
                if (entry == null || !_byId.TryAdd(entry.Id, entry))
                    throw new ArgumentException("Null or duplicate prefab.", nameof(entries));
            }

            Version = version;
            Entries = copy.AsReadOnly();
        }

        public PrefabDefinition Resolve(WorldManifest world, string id)
        {
            if (!TryResolve(world, id, out var entry))
                throw new KeyNotFoundException("Unknown prefab ID.");
            return entry;
        }

        public bool TryResolve(WorldManifest world, string id, out PrefabDefinition entry)
        {
            if (world.CatalogVersion != Version)
                throw new InvalidOperationException("Catalog version does not match the world manifest.");
            return _byId.TryGetValue(id, out entry);
        }
    }
}
