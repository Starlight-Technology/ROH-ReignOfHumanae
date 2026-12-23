using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ROH.StandardModels.World
{
    // Implemented by immutable object descriptions, independent of the renderer and transport.
    public interface IChunkObject
    {
        string ObjectId { get; }
        string PrefabId { get; }
        double LocalX { get; }
        double Y { get; }
        double LocalZ { get; }
    }

    public enum ChunkApplyResult
    {
        Applied, Ignored, NeedsSnapshot, Incompatible, Invalid
    }

    // Single client update thread. Publish a new view only after validating the entire batch.
    public sealed class ChunkReplica
    {
        private readonly WorldManifest _world;
        private readonly PrefabCatalog _catalog;
        private readonly int _x;
        private readonly int _z;

        public long? Revision { get; private set; }
        public IReadOnlyDictionary<Guid, IChunkObject> Objects { get; private set; } =
            new ReadOnlyDictionary<Guid, IChunkObject>(new Dictionary<Guid, IChunkObject>());

        public ChunkReplica(WorldManifest world, PrefabCatalog catalog, int x, int z)
        {
            if (world.CatalogVersion != catalog.Version)
                throw new ArgumentException("Unexpected catalog version.", nameof(catalog));

            _world = world;
            _catalog = catalog;
            _x = x;
            _z = z;
        }

        // Null base means a complete snapshot. Each delta revision appends exactly one object.
        public ChunkApplyResult Apply(WorldManifest world, int x, int z, long? fromRevision,
            long revision, IReadOnlyList<IChunkObject> objects)
        {
            if (x != _x || z != _z || world == null || !_world.IsCompatibleWith(world))
                return ChunkApplyResult.Incompatible;
            if (revision < 0 || fromRevision < 0 || fromRevision > revision || objects == null ||
                objects.Count > WorldManifest.MaxChunkObjects || (revision == 0 && objects.Count != 0))
                return ChunkApplyResult.Invalid;
            if (revision <= Revision)
                return ChunkApplyResult.Ignored;

            var next = new Dictionary<Guid, IChunkObject>();
            if (fromRevision.HasValue)
            {
                if (fromRevision != Revision || revision - fromRevision.Value != objects.Count)
                    return ChunkApplyResult.NeedsSnapshot;
                if (Objects.Count + objects.Count > WorldManifest.MaxChunkObjects)
                    return ChunkApplyResult.Invalid;
                foreach (var pair in Objects)
                    next.Add(pair.Key, pair.Value);
            }

            foreach (var item in objects)
            {
                if (item == null || !Guid.TryParseExact(item.ObjectId, "D", out var id) || id == Guid.Empty ||
                    string.IsNullOrEmpty(item.PrefabId) || !_catalog.TryResolve(_world, item.PrefabId, out var prefab) ||
                    double.IsNaN(item.Y) || double.IsInfinity(item.Y) ||
                    !prefab.FitsInChunk(_world, item.LocalX, item.LocalZ) || !next.TryAdd(id, item))
                    return ChunkApplyResult.Invalid;
            }

            Objects = new ReadOnlyDictionary<Guid, IChunkObject>(next);
            Revision = revision;
            return ChunkApplyResult.Applied;
        }
    }
}
