#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Assets.Scripts.World
{
    // Numeric order is part of the wire contract with ROH.StandardModels.World.ChunkStatus.
    public enum ChunkUpdateStatus
    {
        Denied,
        Invalid,
        Throttled,
        Incompatible,
        Conflict,
        MutationIdReused,
        Occupied,
        Full,
        Applied,
        Replayed,
        Snapshot,
        Delta,
        Unchanged
    }

    public enum ChunkClientOutcome
    {
        Ignored,
        Downloading,
        Applied,
        Unchanged,
        NeedsSnapshot,
        Invalid,
        Denied,
        Throttled,
        Incompatible,
        Conflict,
        MutationIdReused,
        Occupied,
        Full
    }

    public sealed class ChunkWorldInfo
    {
        public const int MaxChunkObjects = 1024;

        public string WorldId { get; }
        public int BaseVersion { get; }
        public int GeneratorVersion { get; }
        public int Seed { get; }
        public int ChunkSizeMeters { get; }
        public int CatalogVersion { get; }

        public ChunkWorldInfo(string worldId, int baseVersion, int generatorVersion, int seed,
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

        public bool IsCompatibleWith(ChunkWorldInfo other) =>
            other != null && WorldId == other.WorldId && BaseVersion == other.BaseVersion &&
            GeneratorVersion == other.GeneratorVersion && Seed == other.Seed &&
            ChunkSizeMeters == other.ChunkSizeMeters && CatalogVersion == other.CatalogVersion;
    }

    public sealed class ChunkSyncRequestData
    {
        public Guid RequestId { get; }
        public ChunkWorldInfo World { get; }
        public int X { get; }
        public int Z { get; }
        public long? KnownRevision { get; }

        public ChunkSyncRequestData(Guid requestId, ChunkWorldInfo world, int x, int z, long? knownRevision)
        {
            RequestId = requestId;
            World = world ?? throw new ArgumentNullException(nameof(world));
            X = x;
            Z = z;
            KnownRevision = knownRevision;
        }
    }

    public sealed class ChunkPageData
    {
        public Guid RequestId { get; }
        public ChunkUpdateStatus Status { get; }
        public long? FromRevision { get; }
        public long Revision { get; }
        public int Offset { get; }
        public int Total { get; }
        public ChunkPiece[] Objects { get; }

        public ChunkPageData(Guid requestId, ChunkUpdateStatus status, long? fromRevision,
            long revision, int offset, int total, ChunkPiece[] objects)
        {
            RequestId = requestId;
            Status = status;
            FromRevision = fromRevision;
            Revision = revision;
            Offset = offset;
            Total = total;
            Objects = objects;
        }
    }

    // Client-side chunk updates: assembles paged responses, validates revisions and
    // publishes complete views to the existing byte-budgeted ChunkStreamer.
    public sealed class ChunkClientSession<T> where T : class
    {
        private const int MaxPageObjects = 256;

        private sealed class View
        {
            public readonly long Revision;
            public readonly Dictionary<Guid, ChunkPiece> Objects;

            public View(long revision, Dictionary<Guid, ChunkPiece> objects)
            {
                Revision = revision;
                Objects = objects;
            }
        }

        private sealed class Download
        {
            public readonly Guid RequestId;
            public readonly ChunkCoord Coord;
            public readonly long? KnownRevision;
            public ChunkUpdateStatus Status;
            public long? FromRevision;
            public int? Total;
            public long Revision;
            public ChunkPiece[]? Objects;
            public int Received;

            public Download(Guid requestId, ChunkCoord coord, long? knownRevision)
            {
                RequestId = requestId;
                Coord = coord;
                KnownRevision = knownRevision;
            }
        }

        private readonly ChunkWorldInfo _world;
        private readonly ChunkStreamer<T> _streamer;
        private readonly Dictionary<ChunkCoord, View> _views = new Dictionary<ChunkCoord, View>();
        private readonly Dictionary<Guid, Download> _pending = new Dictionary<Guid, Download>();
        private readonly Dictionary<ChunkCoord, Guid> _pendingByChunk = new Dictionary<ChunkCoord, Guid>();
        private readonly HashSet<ChunkCoord> _active = new HashSet<ChunkCoord>();

        public ChunkWorldInfo World => _world;
        public ChunkStreamer<T> Streamer => _streamer;
        public int ActiveCount => _active.Count;
        public int PendingRequests => _pending.Count;

        public bool IsActive(ChunkCoord key) => _active.Contains(key);

        public bool IsPendingRequest(Guid requestId) => _pending.ContainsKey(requestId);

        public bool HasPendingRequestFor(ChunkCoord key)
        {
            foreach (var download in _pending.Values)
                if (download.Coord == key)
                    return true;
            return false;
        }

        public bool TryGetPendingCoord(Guid requestId, out ChunkCoord coord)
        {
            if (_pending.TryGetValue(requestId, out var download))
            {
                coord = download.Coord;
                return true;
            }
            coord = default;
            return false;
        }

        public ChunkClientSession(ChunkWorldInfo world, ChunkStreamer<T> streamer)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _streamer = streamer ?? throw new ArgumentNullException(nameof(streamer));
        }

        public ChunkCoord[] ActiveChunks
        {
            get
            {
                var keys = new List<ChunkCoord>(_active);
                keys.Sort();
                return keys.ToArray();
            }
        }

        public bool TryGetView(ChunkCoord key, out long revision, out IReadOnlyDictionary<Guid, ChunkPiece> objects)
        {
            if (_views.TryGetValue(key, out var view))
            {
                revision = view.Revision;
                objects = new ReadOnlyDictionary<Guid, ChunkPiece>(view.Objects);
                return true;
            }
            revision = 0;
            objects = new ReadOnlyDictionary<Guid, ChunkPiece>(new Dictionary<Guid, ChunkPiece>());
            return false;
        }

        // Returns newly active chunks in sorted order. Removed chunks drop their views and pending requests.
        public ChunkCoord[] SetInterest(IEnumerable<ChunkCoord> chunks)
        {
            if (chunks == null)
                throw new ArgumentNullException(nameof(chunks));

            _streamer.SetInterest(chunks);
            var active = new HashSet<ChunkCoord>(_streamer.ActiveChunks);
            var added = new List<ChunkCoord>();
            foreach (var key in active)
                if (!_active.Contains(key))
                    added.Add(key);
            added.Sort();

            var removed = new List<ChunkCoord>();
            foreach (var key in _active)
                if (!active.Contains(key))
                    removed.Add(key);
            foreach (var key in removed)
            {
                _views.Remove(key);
                CancelPending(key);
            }

            _active.Clear();
            _active.UnionWith(active);
            return added.ToArray();
        }

        public ChunkCoord[] SetPosition(double worldX, double worldZ, int radiusInChunks) =>
            SetInterest(ChunkInterest.ForPosition(worldX, worldZ, _world.ChunkSizeMeters, radiusInChunks));

        public bool TryCreateSyncRequest(ChunkCoord key, bool forceSnapshot, out ChunkSyncRequestData request)
        {
            if (!_active.Contains(key))
            {
                request = null!;
                return false;
            }

            CancelPending(key);
            long? known = null;
            if (!forceSnapshot && _views.TryGetValue(key, out var view))
                known = view.Revision;

            Guid requestId = Guid.NewGuid();
            _pending.Add(requestId, new Download(requestId, key, known));
            _pendingByChunk.Add(key, requestId);
            request = new ChunkSyncRequestData(requestId, _world, key.X, key.Z, known);
            return true;
        }

        public void CancelSync(ChunkCoord key)
        {
            if (_active.Contains(key))
                CancelPending(key);
        }

        // Clears views and pending requests and retires all loaders. Drain them with Process.
        public void Disconnect()
        {
            foreach (Guid requestId in new List<Guid>(_pending.Keys))
                _pending.Remove(requestId);
            _pendingByChunk.Clear();
            _views.Clear();
            _streamer.SetInterest(Array.Empty<ChunkCoord>());
            _active.Clear();
        }

        public ChunkClientOutcome AcceptPage(ChunkPageData page)
        {
            if (page == null)
                throw new ArgumentNullException(nameof(page));
            if (page.RequestId == Guid.Empty || !_pending.TryGetValue(page.RequestId, out var download))
                return ChunkClientOutcome.Ignored;

            if (page.Objects == null)
                return Finish(download, ChunkClientOutcome.Invalid);

            switch (page.Status)
            {
                case ChunkUpdateStatus.Snapshot:
                case ChunkUpdateStatus.Delta:
                    return AcceptDataPage(download, page);
                case ChunkUpdateStatus.Unchanged:
                    if (page.Offset != 0 || page.Total != 0 || page.Objects.Length != 0 ||
                        page.Revision < 0)
                        return Finish(download, ChunkClientOutcome.Invalid);
                    RemovePending(download);
                    if (!_views.TryGetValue(download.Coord, out var current) ||
                        current.Revision != page.Revision)
                        return ChunkClientOutcome.NeedsSnapshot;
                    return ChunkClientOutcome.Unchanged;
                case ChunkUpdateStatus.Denied:
                case ChunkUpdateStatus.Invalid:
                case ChunkUpdateStatus.Throttled:
                case ChunkUpdateStatus.Incompatible:
                case ChunkUpdateStatus.Conflict:
                case ChunkUpdateStatus.MutationIdReused:
                case ChunkUpdateStatus.Occupied:
                case ChunkUpdateStatus.Full:
                    if (page.Offset != 0 || page.Total != 0 || page.Objects.Length != 0)
                        return Finish(download, ChunkClientOutcome.Invalid);
                    ChunkClientOutcome outcome = ErrorOutcome(page.Status);
                    RemovePending(download);
                    return outcome;
                default:
                    return Finish(download, ChunkClientOutcome.Invalid);
            }
        }

        private ChunkClientOutcome AcceptDataPage(Download download, ChunkPageData page)
        {
            if (page.Revision < 0 || page.Total < 0 || page.Total > ChunkWorldInfo.MaxChunkObjects ||
                page.FromRevision < 0 ||
                page.Offset != download.Received || page.Objects.Length > MaxPageObjects ||
                page.Objects.Length > page.Total - page.Offset ||
                (page.Objects.Length == 0 && page.Total > 0) ||
                page.Status == ChunkUpdateStatus.Snapshot && page.FromRevision.HasValue ||
                page.Status == ChunkUpdateStatus.Delta && !page.FromRevision.HasValue ||
                page.Status == ChunkUpdateStatus.Delta && page.FromRevision > page.Revision)
                return Finish(download, ChunkClientOutcome.NeedsSnapshot);

            if (download.Objects == null)
            {
                download.Status = page.Status;
                download.FromRevision = page.FromRevision;
                download.Total = page.Total;
                download.Revision = page.Revision;
                download.Objects = new ChunkPiece[page.Total];
            }
            else if (download.Status != page.Status || download.FromRevision != page.FromRevision ||
                     download.Total != page.Total || download.Revision != page.Revision)
            {
                return Finish(download, ChunkClientOutcome.NeedsSnapshot);
            }

            for (int i = 0; i < page.Objects.Length; i++)
            {
                ChunkPiece item = page.Objects[i];
                if (item.Id == Guid.Empty || string.IsNullOrEmpty(item.PrefabId))
                    return Finish(download, ChunkClientOutcome.Invalid);
                download.Objects[download.Received + i] = item;
            }
            download.Received += page.Objects.Length;

            if (download.Received < download.Total)
                return ChunkClientOutcome.Downloading;

            ChunkPiece[] pieces = download.Objects;
            ChunkUpdateStatus status = download.Status;
            long? from = download.FromRevision;
            long revision = download.Revision;
            ChunkCoord coord = download.Coord;
            RemovePending(download);
            return Apply(coord, status, from, revision, pieces);
        }

        private ChunkClientOutcome Apply(ChunkCoord key, ChunkUpdateStatus status, long? fromRevision,
            long revision, ChunkPiece[] pieces)
        {
            _views.TryGetValue(key, out var current);
            if (status == ChunkUpdateStatus.Snapshot && revision == 0 && pieces.Length != 0)
                return ChunkClientOutcome.Invalid;
            if (current != null && revision <= current.Revision)
                return ChunkClientOutcome.Ignored;

            var next = new Dictionary<Guid, ChunkPiece>();
            if (status == ChunkUpdateStatus.Delta)
            {
                if (current == null || fromRevision != current.Revision ||
                    revision - fromRevision.Value != pieces.Length ||
                    current.Objects.Count + pieces.Length > ChunkWorldInfo.MaxChunkObjects)
                    return ChunkClientOutcome.NeedsSnapshot;
                foreach (var pair in current.Objects)
                    next.Add(pair.Key, pair.Value);
            }
            else if (pieces.Length > ChunkWorldInfo.MaxChunkObjects)
            {
                return ChunkClientOutcome.Invalid;
            }

            foreach (var item in pieces)
            {
                if (item.Id == Guid.Empty || string.IsNullOrEmpty(item.PrefabId) ||
                    !next.TryAdd(item.Id, item))
                    return ChunkClientOutcome.Invalid;
            }

            if (!_streamer.SetView(key, revision, next.Values))
                return ChunkClientOutcome.Invalid;

            _views[key] = new View(revision, next);
            return ChunkClientOutcome.Applied;
        }

        public int Process(int budget) => _streamer.Process(budget);

        private ChunkClientOutcome Finish(Download download, ChunkClientOutcome outcome)
        {
            RemovePending(download);
            return outcome;
        }

        private void CancelPending(ChunkCoord key)
        {
            if (_pendingByChunk.TryGetValue(key, out Guid requestId))
            {
                _pendingByChunk.Remove(key);
                _pending.Remove(requestId);
            }
        }

        private void RemovePending(Download download)
        {
            _pending.Remove(download.RequestId);
            if (_pendingByChunk.TryGetValue(download.Coord, out Guid current) &&
                current == download.RequestId)
                _pendingByChunk.Remove(download.Coord);
        }

        private static ChunkClientOutcome ErrorOutcome(ChunkUpdateStatus status)
        {
            switch (status)
            {
                case ChunkUpdateStatus.Denied: return ChunkClientOutcome.Denied;
                case ChunkUpdateStatus.Invalid: return ChunkClientOutcome.Invalid;
                case ChunkUpdateStatus.Throttled: return ChunkClientOutcome.Throttled;
                case ChunkUpdateStatus.Incompatible: return ChunkClientOutcome.Incompatible;
                case ChunkUpdateStatus.Conflict: return ChunkClientOutcome.Conflict;
                case ChunkUpdateStatus.MutationIdReused: return ChunkClientOutcome.MutationIdReused;
                case ChunkUpdateStatus.Occupied: return ChunkClientOutcome.Occupied;
                case ChunkUpdateStatus.Full: return ChunkClientOutcome.Full;
                default: return ChunkClientOutcome.Invalid;
            }
        }
    }
}
