using Assets.Scripts.World;

using MessagePack;

using ROH.StandardModels.World;

namespace ROH.Test.World;

public class ChunkRealtimeClientTests
{
    private sealed record Instance(string Name, double X, double Y, double Z);

    private sealed class Harness
    {
        public readonly List<Instance> Live = [];
        public readonly ChunkStreamer<Instance> Streamer;
        public readonly ChunkClientSession<Instance> Session;
        public readonly ChunkRealtimeClient<Instance> Client;
        public readonly ChunkWorldInfo World = new("world", 1, 1, 42, 256, 1);

        public Harness()
        {
            Streamer = new ChunkStreamer<Instance>(key =>
                new ChunkPrefabLoader<Instance>(key.X, key.Z, World.ChunkSizeMeters,
                    new Dictionary<string, Instance> { ["piece"] = new("approved", 0, 0, 0) },
                    (template, x, y, z) =>
                    {
                        var item = new Instance(template.Name, x, y, z);
                        Live.Add(item);
                        return item;
                    }, item => Assert.True(Live.Remove(item))));
            Session = new ChunkClientSession<Instance>(World, Streamer);
            Client = new ChunkRealtimeClient<Instance>(Session);
        }
    }

    private static ChunkPiece Piece(int index = 0) =>
        new(Guid.NewGuid(), "piece", 1 + index % 100, 0, 1 + index / 100);

    private static byte[] Page(Guid requestId, ChunkStatus status, long? fromRevision,
        long revision, int offset, int total, params ChunkPiece[] pieces) =>
        MessagePackSerializer.Serialize(new ChunkPage(requestId, status, fromRevision, revision,
            offset, total, pieces.Select(piece => new ROH.StandardModels.World.ChunkWireObject(
                piece.Id.ToString("D"), piece.PrefabId, piece.LocalX, piece.Y, piece.LocalZ)).ToArray()));

    private static ChunkSyncRequest DequeueSync(ChunkRealtimeClient<Instance> client)
    {
        Assert.True(client.TryDequeueOutgoing(out var message));
        Assert.Equal(ChunkWireCodec.SyncEvent, message.EventType);
        var request = MessagePackSerializer.Deserialize<ChunkSyncRequest>(message.Payload);
        Assert.Equal(message.RequestId, request.RequestId);
        return request;
    }

    [Fact]
    public void ConnectQueuesPagedSnapshotAndIncrementalDeltaRequests()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        Assert.Equal([chunk], h.Client.SetPosition(1, 1, 0));
        Assert.False(h.Client.TryDequeueOutgoing(out _));

        h.Client.OnConnected();
        var request = DequeueSync(h.Client);
        Assert.Equal((chunk.X, chunk.Z, (long?)null), (request.X, request.Z, request.KnownRevision));
        Assert.Equal(("world", 1, 1, 42, 256, 1),
            (request.World.WorldId, request.World.BaseVersion, request.World.GeneratorVersion,
                request.World.Seed, request.World.ChunkSizeMeters, request.World.CatalogVersion));

        var pieces = Enumerable.Range(0, 300).Select(Piece).ToArray();
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(request.RequestId, ChunkStatus.Snapshot, null, 1, 0, pieces.Length, pieces[..256]),
            out var outcome));
        Assert.Equal(ChunkClientOutcome.Downloading, outcome);
        Assert.Empty(h.Live);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(request.RequestId, ChunkStatus.Snapshot, null, 1, 256, pieces.Length, pieces[256..]),
            out outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(0, h.Client.PendingRequests);
        Assert.Equal(23, h.Client.Process(23));
        Assert.Equal(23, h.Live.Count);
        Assert.Equal(277, h.Client.Process(1000));
        Assert.Equal(300, h.Live.Count);

        Assert.True(h.Client.RequestSync(chunk));
        var delta = DequeueSync(h.Client);
        Assert.Equal(1, delta.KnownRevision);
        var added = Piece(300);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(delta.RequestId, ChunkStatus.Delta, 1, 2, 0, 1, added), out outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(1, h.Client.Process(1));
        Assert.Equal(301, h.Live.Count);
        Assert.True(h.Session.TryGetView(chunk, out long revision, out var view));
        Assert.Equal(2, revision);
        Assert.Contains(added.Id, view.Keys);
    }

    [Fact]
    public void DeltaGapRequestsBoundedSnapshotsAndCanRecover()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Client.SetInterest([chunk]);
        h.Client.OnConnected();
        var first = DequeueSync(h.Client);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(first.RequestId, ChunkStatus.Snapshot, null, 2, 0, 1, Piece()), out var outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(1, h.Client.Process(1));

        Assert.True(h.Client.RequestSync(chunk));
        Guid requestId = DequeueSync(h.Client).RequestId;
        for (int attempt = 0; attempt <= ChunkRealtimeClient<Instance>.MaxResyncAttempts; attempt++)
        {
            Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
                Page(requestId, ChunkStatus.Delta, 1, 3, 0, 2, Piece(), Piece()), out outcome));
            Assert.Equal(ChunkClientOutcome.NeedsSnapshot, outcome);
            if (attempt < ChunkRealtimeClient<Instance>.MaxResyncAttempts)
            {
                Assert.True(h.Client.TryDequeueOutgoing(out var retry));
                var retryRequest = MessagePackSerializer.Deserialize<ChunkSyncRequest>(retry.Payload);
                Assert.Null(retryRequest.KnownRevision);
                Assert.NotEqual(requestId, retryRequest.RequestId);
                requestId = retryRequest.RequestId;
            }
            else
            {
                Assert.False(h.Client.TryDequeueOutgoing(out _));
            }
        }
        Assert.True(h.Session.TryGetView(chunk, out long revision, out var view));
        Assert.Equal(2, revision);
        Assert.Single(view);

        Assert.True(h.Client.RequestSync(chunk, true));
        var recovery = DequeueSync(h.Client);
        Assert.Null(recovery.KnownRevision);
        var replacement = Piece();
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(recovery.RequestId, ChunkStatus.Snapshot, null, 4, 0, 1, replacement), out outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(2, h.Client.Process(2));
        Assert.True(h.Session.TryGetView(chunk, out revision, out view));
        Assert.Equal(4, revision);
        Assert.Equal([replacement.Id], view.Keys);
    }

    [Fact]
    public void DisconnectDrainsInstancesAndReconnectRequestsFreshSnapshots()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Client.SetInterest([chunk]);
        h.Client.OnConnected();
        var first = DequeueSync(h.Client);
        var initial = Piece();
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(first.RequestId, ChunkStatus.Snapshot, null, 1, 0, 1, initial), out var outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(1, h.Client.Process(1));
        Assert.Single(h.Live);

        h.Client.OnDisconnected();
        Assert.False(h.Client.IsConnected);
        Assert.Equal(0, h.Client.ActiveCount);
        Assert.Equal(0, h.Client.PendingRequests);
        Assert.Equal(1, h.Client.Process(1));
        Assert.Empty(h.Live);
        Assert.False(h.Client.TryDequeueOutgoing(out _));
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(first.RequestId, ChunkStatus.Snapshot, null, 1, 0, 1, initial), out outcome));
        Assert.Equal(ChunkClientOutcome.Ignored, outcome);

        h.Client.OnConnected();
        var reconnect = DequeueSync(h.Client);
        Assert.Null(reconnect.KnownRevision);
        Assert.NotEqual(first.RequestId, reconnect.RequestId);
        var replacement = Piece();
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(reconnect.RequestId, ChunkStatus.Snapshot, null, 3, 0, 1, replacement), out outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(1, h.Client.Process(1));
        Assert.Single(h.Live);

        h.Client.SetInterest(Array.Empty<ChunkCoord>());
        Assert.Equal(1, h.Client.Process(1));
        Assert.Empty(h.Live);
        h.Client.OnDisconnected();
        h.Client.OnConnected();
        Assert.False(h.Client.TryDequeueOutgoing(out _));
    }

    [Fact]
    public void RemovedInterestCancelsQueuedAndPendingRequests()
    {
        var h = new Harness();
        var left = new ChunkCoord(0, 0);
        var right = new ChunkCoord(1, 0);
        h.Client.SetInterest([left]);
        h.Client.OnConnected();
        h.Client.SetInterest([right]);
        Assert.True(h.Client.TryDequeueOutgoing(out var outgoing));
        var request = MessagePackSerializer.Deserialize<ChunkSyncRequest>(outgoing.Payload);
        Assert.Equal((right.X, right.Z), (request.X, request.Z));
        Assert.False(h.Client.TryDequeueOutgoing(out _));

        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(outgoing.RequestId, ChunkStatus.Snapshot, null, 1, 0, 1, Piece()), out var outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.Equal(1, h.Client.Process(1));
        h.Client.SetInterest(Array.Empty<ChunkCoord>());
        Assert.Equal(1, h.Client.Process(1));
        Assert.Empty(h.Live);

        Assert.False(h.Client.RequestSync(left));
        Assert.False(h.Client.RequestSync(right));
    }

    [Fact]
    public void UnrelatedMalformedAndOversizedMessagesDoNotChangeState()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Client.SetInterest([chunk]);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent, [], out var outcome));
        Assert.Equal(ChunkClientOutcome.Ignored, outcome);

        h.Client.OnConnected();
        var request = DequeueSync(h.Client);
        Assert.False(h.Client.TryHandleMessage("ChatMessage", [], out outcome));
        Assert.Equal(ChunkClientOutcome.Ignored, outcome);

        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent, null!, out outcome));
        Assert.Equal(ChunkClientOutcome.Invalid, outcome);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent, [], out outcome));
        Assert.Equal(ChunkClientOutcome.Invalid, outcome);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent, [0xc1], out outcome));
        Assert.Equal(ChunkClientOutcome.Invalid, outcome);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent, new byte[64 * 1024 + 1], out outcome));
        Assert.Equal(ChunkClientOutcome.Invalid, outcome);
        Assert.Equal(1, h.Client.PendingRequests);
        Assert.False(h.Session.TryGetView(chunk, out _, out _));

        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(Guid.NewGuid(), ChunkStatus.Snapshot, null, 1, 0, 0), out outcome));
        Assert.Equal(ChunkClientOutcome.Ignored, outcome);
        Assert.Equal(1, h.Client.PendingRequests);

        // The original request is still usable after rejected payloads.
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(request.RequestId, ChunkStatus.Snapshot, null, 0, 0, 0), out outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.True(h.Session.TryGetView(chunk, out long revision, out var view));
        Assert.Equal(0, revision);
        Assert.Empty(view);
        Assert.Equal(0, h.Client.Process(1));
    }

    [Fact]
    public void HasPendingRequestForTracksInFlightChunkRequest()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, -1);
        var other = new ChunkCoord(1, 0);
        h.Client.SetInterest([chunk, other]);
        h.Client.OnConnected();

        Assert.True(h.Session.HasPendingRequestFor(chunk));
        Assert.True(h.Session.HasPendingRequestFor(other));

        var first = DequeueSync(h.Client);
        Assert.True(h.Client.TryHandleMessage(ChunkWireCodec.PageEvent,
            Page(first.RequestId, ChunkStatus.Snapshot, null, 0, 0, 0), out var outcome));
        Assert.Equal(ChunkClientOutcome.Applied, outcome);
        Assert.False(h.Session.HasPendingRequestFor(new ChunkCoord(first.X, first.Z)));
        Assert.True(h.Session.HasPendingRequestFor(other));
    }
}
