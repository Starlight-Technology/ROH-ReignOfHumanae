#nullable enable
using System;
using System.Collections.Generic;

namespace Assets.Scripts.World
{
    public readonly struct ChunkOutgoingMessage
    {
        public readonly string EventType;
        public readonly Guid RequestId;
        public readonly ChunkCoord Coord;
        public readonly byte[] Payload;

        public ChunkOutgoingMessage(string eventType, Guid requestId, ChunkCoord coord, byte[] payload)
        {
            EventType = eventType;
            RequestId = requestId;
            Coord = coord;
            Payload = payload;
        }
    }

    // Transport-neutral client driver for one authenticated realtime socket.
    // Outgoing envelopes are drained by the host on the main thread.
    public sealed class ChunkRealtimeClient<T> where T : class
    {
        public const int MaxResyncAttempts = 3;

        private readonly ChunkClientSession<T> _session;
        private readonly Queue<ChunkOutgoingMessage> _outbox = new Queue<ChunkOutgoingMessage>();
        private readonly Dictionary<ChunkCoord, int> _resyncAttempts = new Dictionary<ChunkCoord, int>();
        private readonly List<ChunkCoord> _desired = new List<ChunkCoord>();
        private bool _connected;

        public bool IsConnected => _connected;
        public ChunkClientSession<T> Session => _session;
        public ChunkWorldInfo World => _session.World;
        public int ActiveCount => _session.ActiveCount;
        public int PendingRequests => _session.PendingRequests;

        public ChunkRealtimeClient(ChunkClientSession<T> session)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
        }

        // Marks the authenticated socket as connected and requests fresh snapshots
        // for the desired interest. Views from an earlier session were already cleared.
        public void OnConnected()
        {
            if (_connected)
                return;
            _connected = true;
            if (_desired.Count > 0)
                _session.SetInterest(_desired);
            foreach (var key in _session.ActiveChunks)
                QueueSync(key, true);
        }

        // Drops pending work and retires every loader. Desired interest is kept so a
        // reconnect can issue fresh snapshots without waiting for another position event.
        public void OnDisconnected()
        {
            _connected = false;
            _outbox.Clear();
            _resyncAttempts.Clear();
            _session.Disconnect();
        }

        public ChunkCoord[] SetInterest(IEnumerable<ChunkCoord> chunks)
        {
            if (chunks == null)
                throw new ArgumentNullException(nameof(chunks));

            var requested = new List<ChunkCoord>(chunks).ToArray();
            var added = _session.SetInterest(requested);
            _desired.Clear();
            _desired.AddRange(requested);
            PruneResyncAttempts();

            if (_connected)
                foreach (var key in added)
                    QueueSync(key, false);
            return added;
        }

        public ChunkCoord[] SetPosition(double worldX, double worldZ, int radiusInChunks) =>
            SetInterest(ChunkInterest.ForPosition(worldX, worldZ, World.ChunkSizeMeters, radiusInChunks));

        // Requests an incremental update for an active chunk, or a full snapshot.
        // Replaces any in-flight request for the same chunk.
        public bool RequestSync(ChunkCoord key, bool forceSnapshot = false)
        {
            if (!_connected || !_session.IsActive(key))
                return false;
            if (forceSnapshot)
                _resyncAttempts.Remove(key);
            return QueueSync(key, forceSnapshot);
        }

        // Consumes a realtime event. Returns false only for unrelated event types.
        public bool TryHandleMessage(string eventType, byte[] payload, out ChunkClientOutcome outcome)
        {
            if (!string.Equals(eventType, ChunkWireCodec.PageEvent, StringComparison.Ordinal))
            {
                outcome = ChunkClientOutcome.Ignored;
                return false;
            }

            if (!_connected)
            {
                outcome = ChunkClientOutcome.Ignored;
                return true;
            }

            if (payload == null || !ChunkWireCodec.TryDecodePage(payload, out var page))
            {
                outcome = ChunkClientOutcome.Invalid;
                return true;
            }

            bool hadCoord = _session.TryGetPendingCoord(page.RequestId, out var coord);
            outcome = _session.AcceptPage(page);
            if (hadCoord && outcome != ChunkClientOutcome.Downloading &&
                outcome != ChunkClientOutcome.NeedsSnapshot)
                _resyncAttempts.Remove(coord);

            if (outcome == ChunkClientOutcome.NeedsSnapshot && hadCoord && _session.IsActive(coord))
            {
                int attempts = _resyncAttempts.TryGetValue(coord, out int count) ? count : 0;
                if (attempts < MaxResyncAttempts)
                {
                    _resyncAttempts[coord] = attempts + 1;
                    QueueSync(coord, true);
                }
            }
            return true;
        }

        public bool TryDequeueOutgoing(out ChunkOutgoingMessage message)
        {
            while (_outbox.Count > 0)
            {
                var next = _outbox.Dequeue();
                if (_connected && _session.IsPendingRequest(next.RequestId))
                {
                    message = next;
                    return true;
                }
            }
            message = default;
            return false;
        }

        public int Process(int frameBudget) => _session.Process(frameBudget);

        private bool QueueSync(ChunkCoord key, bool forceSnapshot)
        {
            if (!_session.TryCreateSyncRequest(key, forceSnapshot, out var request))
                return false;
            byte[] payload = ChunkWireCodec.EncodeSyncRequest(request);
            _outbox.Enqueue(new ChunkOutgoingMessage(ChunkWireCodec.SyncEvent, request.RequestId, key, payload));
            return true;
        }

        private void PruneResyncAttempts()
        {
            if (_resyncAttempts.Count == 0)
                return;
            var retired = new List<ChunkCoord>();
            foreach (var key in _resyncAttempts.Keys)
                if (!_session.IsActive(key))
                    retired.Add(key);
            foreach (var key in retired)
                _resyncAttempts.Remove(key);
        }
    }
}
