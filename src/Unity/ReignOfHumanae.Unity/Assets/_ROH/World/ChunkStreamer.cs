#nullable enable
using System;
using System.Collections.Generic;

namespace Assets.Scripts.World
{
    // Owns one loader per active chunk and applies a shared per-frame budget.
    // A retired loader is drained completely before any new chunk instance is spawned.
    public sealed class ChunkStreamer<T> where T : class
    {
        private sealed class Entry
        {
            public readonly ChunkCoord Key;
            public readonly ChunkPrefabLoader<T> Loader;

            public Entry(ChunkCoord key, ChunkPrefabLoader<T> loader)
            {
                Key = key;
                Loader = loader;
            }
        }

        private readonly Func<ChunkCoord, ChunkPrefabLoader<T>> _create;
        private readonly Dictionary<ChunkCoord, Entry> _active = new Dictionary<ChunkCoord, Entry>();
        private readonly List<Entry> _retiring = new List<Entry>();

        public ChunkStreamer(Func<ChunkCoord, ChunkPrefabLoader<T>> create)
        {
            _create = create ?? throw new ArgumentNullException(nameof(create));
        }

        public int ActiveCount => _active.Count;
        public int RetiringCount => _retiring.Count;

        public int Pending
        {
            get
            {
                int pending = 0;
                foreach (var entry in _active.Values)
                    pending += entry.Loader.Pending;
                foreach (var entry in _retiring)
                    pending += entry.Loader.Pending;
                return pending;
            }
        }

        public ChunkCoord[] ActiveChunks
        {
            get
            {
                var keys = new List<ChunkCoord>(_active.Keys);
                keys.Sort();
                return keys.ToArray();
            }
        }

        // Replaces the desired chunk set. Duplicate coordinates are rejected before any change.
        public bool SetInterest(IEnumerable<ChunkCoord> chunks)
        {
            if (chunks == null)
                throw new ArgumentNullException(nameof(chunks));

            var desired = new HashSet<ChunkCoord>();
            foreach (var chunk in chunks)
                if (!desired.Add(chunk))
                    throw new ArgumentException("Duplicate chunk coordinate.", nameof(chunks));

            var toCreate = new List<ChunkCoord>();
            foreach (var key in desired)
                if (!_active.ContainsKey(key))
                    toCreate.Add(key);
            toCreate.Sort();

            var retired = new List<ChunkCoord>();
            foreach (var key in _active.Keys)
                if (!desired.Contains(key))
                    retired.Add(key);
            retired.Sort();

            if (retired.Count == 0 && toCreate.Count == 0)
                return false;

            // Create replacements before changing state so a factory failure leaves it intact.
            var created = new List<Entry>(toCreate.Count);
            try
            {
                foreach (var key in toCreate)
                {
                    var loader = _create(key);
                    if (loader == null)
                        throw new InvalidOperationException("Chunk loader factory returned null.");
                    created.Add(new Entry(key, loader));
                }
            }
            catch
            {
                foreach (var entry in created)
                    entry.Loader.BeginUnload();
                throw;
            }

            foreach (var key in retired)
            {
                var entry = _active[key];
                _active.Remove(key);
                entry.Loader.BeginUnload();
                if (entry.Loader.Pending > 0)
                    _retiring.Add(entry);
            }
            foreach (var entry in created)
                _active.Add(entry.Key, entry);
            return true;
        }

        public bool TryGetLoader(ChunkCoord key, out ChunkPrefabLoader<T>? loader)
        {
            if (_active.TryGetValue(key, out var entry))
            {
                loader = entry.Loader;
                return true;
            }
            loader = null;
            return false;
        }

        public bool SetView(ChunkCoord key, long revision, IEnumerable<ChunkPiece> pieces) =>
            _active.TryGetValue(key, out var entry) && entry.Loader.SetView(revision, pieces);

        public int Process(int budget)
        {
            if (budget < 0)
                throw new ArgumentOutOfRangeException(nameof(budget));

            int done = 0;
            while (done < budget && _retiring.Count > 0)
            {
                bool progressed = false;
                for (int i = 0; i < _retiring.Count && done < budget;)
                {
                    var entry = _retiring[i];
                    if (entry.Loader.Pending == 0)
                    {
                        _retiring.RemoveAt(i);
                        continue;
                    }
                    int step = entry.Loader.Process(1);
                    done += step;
                    progressed |= step > 0;
                    i++;
                }
                if (!progressed)
                    break;
            }

            if (done >= budget)
            {
                RemoveDrained();
                return done;
            }

            var keys = new List<ChunkCoord>(_active.Keys);
            keys.Sort();
            while (done < budget)
            {
                bool progressed = false;
                foreach (var key in keys)
                {
                    var entry = _active[key];
                    if (entry.Loader.Pending == 0)
                        continue;
                    int step = entry.Loader.Process(1);
                    done += step;
                    progressed |= step > 0;
                    if (done >= budget)
                        break;
                }
                if (!progressed)
                    break;
            }

            RemoveDrained();
            return done;
        }

        private void RemoveDrained()
        {
            for (int i = _retiring.Count - 1; i >= 0; i--)
                if (_retiring[i].Loader.Pending == 0)
                    _retiring.RemoveAt(i);
        }
    }
}
