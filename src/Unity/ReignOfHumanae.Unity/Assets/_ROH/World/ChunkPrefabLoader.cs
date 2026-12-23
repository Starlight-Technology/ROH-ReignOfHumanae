using System;
using System.Collections.Generic;

namespace Assets.Scripts.World
{
    public readonly struct ChunkPiece
    {
        public readonly Guid Id;
        public readonly string PrefabId;
        public readonly double LocalX;
        public readonly double Y;
        public readonly double LocalZ;

        public ChunkPiece(Guid id, string prefabId, double localX, double y, double localZ)
        {
            Id = id;
            PrefabId = prefabId;
            LocalX = localX;
            Y = y;
            LocalZ = localZ;
        }

        internal bool Matches(ChunkPiece other) => PrefabId == other.PrefabId &&
            LocalX == other.LocalX && Y == other.Y && LocalZ == other.LocalZ;
    }

    // One loader per chunk and base version, driven from the main thread.
    public sealed class ChunkPrefabLoader<T> where T : class
    {
        private readonly int _size;
        private readonly double _originX;
        private readonly double _originZ;
        private readonly Dictionary<string, T> _catalog;
        private readonly Func<T, double, double, double, T> _spawn;
        private readonly Action<T> _release;
        private readonly Dictionary<Guid, (ChunkPiece Piece, T Instance)> _live = new();
        private readonly Queue<Guid> _removals = new();
        private readonly Queue<ChunkPiece> _additions = new();
        private bool _unloading;

        public long? Revision { get; private set; }
        public int InstanceCount => _live.Count;
        public int Pending => _removals.Count + _additions.Count;

        public ChunkPrefabLoader(int x, int z, int size, IReadOnlyDictionary<string, T> catalog,
            Func<T, double, double, double, T> spawn, Action<T> release)
        {
            if (size <= 0)
                throw new ArgumentOutOfRangeException(nameof(size));
            _size = size;
            _originX = (double)x * size;
            _originZ = (double)z * size;
            _spawn = spawn ?? throw new ArgumentNullException(nameof(spawn));
            _release = release ?? throw new ArgumentNullException(nameof(release));
            _catalog = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var pair in catalog)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Value == null)
                    throw new ArgumentException("Invalid prefab binding.", nameof(catalog));
                _catalog.Add(pair.Key, pair.Value);
            }
        }

        // Pass the complete validated replica after a snapshot or delta. A newer view
        // supersedes queued work, so diff against actual instances, not the last queue.
        public bool SetView(long revision, IEnumerable<ChunkPiece> pieces)
        {
            if (_unloading || revision < 0 || revision <= Revision)
                return false;
            var next = new Dictionary<Guid, ChunkPiece>();
            foreach (var item in pieces)
            {
                if (next.Count >= 1024 || item.Id == Guid.Empty ||
                    string.IsNullOrEmpty(item.PrefabId) || !_catalog.ContainsKey(item.PrefabId) ||
                    !(item.LocalX >= 0 && item.LocalX < _size && item.LocalZ >= 0 && item.LocalZ < _size) ||
                    !(item.Y >= -float.MaxValue && item.Y <= float.MaxValue) || !next.TryAdd(item.Id, item))
                    return false;
            }
            if (revision == 0 && next.Count != 0)
                return false;

            _removals.Clear();
            _additions.Clear();
            foreach (var pair in _live)
            {
                if (next.TryGetValue(pair.Key, out var piece) && pair.Value.Piece.Matches(piece))
                    next.Remove(pair.Key);
                else
                    _removals.Enqueue(pair.Key);
            }
            foreach (var item in next.Values)
                _additions.Enqueue(item);
            Revision = revision;
            return true;
        }

        public int Process(int budget)
        {
            if (budget < 0)
                throw new ArgumentOutOfRangeException(nameof(budget));
            int count = 0;
            while (count < budget && Pending > 0)
            {
                if (_removals.Count != 0)
                {
                    var id = _removals.Peek();
                    _release(_live[id].Instance);
                    _live.Remove(id);
                    _removals.Dequeue();
                }
                else
                {
                    var item = _additions.Peek();
                    var instance = _spawn(_catalog[item.PrefabId], _originX + item.LocalX,
                        item.Y, _originZ + item.LocalZ);
                    if (instance == null)
                        throw new InvalidOperationException("Could not instantiate the approved prefab.");
                    _live.Add(item.Id, (item, instance));
                    _additions.Dequeue();
                }
                count++;
            }
            return count;
        }

        // Terminal for this loader. Drain removals with Process before discarding it.
        public void BeginUnload()
        {
            if (_unloading)
                return;
            _unloading = true;
            _additions.Clear();
            _removals.Clear();
            foreach (var id in _live.Keys)
                _removals.Enqueue(id);
        }
    }
}
