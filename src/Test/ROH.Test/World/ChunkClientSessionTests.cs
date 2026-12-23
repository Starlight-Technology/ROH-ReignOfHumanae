using Assets.Scripts.World;

using MessagePack;

using ROH.Gateway.Realtime;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public class ChunkClientSessionTests
{
    private sealed record Instance(string Name, double X, double Y, double Z);

    private sealed class Harness
    {
        public readonly List<Instance> Live = [];
        public readonly ChunkStreamer<Instance> Streamer;
        public readonly ChunkClientSession<Instance> Session;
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
        }
    }

    private static ChunkPiece Piece(int index = 0) =>
        new(Guid.NewGuid(), "piece", 1 + index % 100, 0, 1 + index / 100);

    private static ChunkPageData Page(ChunkSyncRequestData request, ChunkUpdateStatus status,
        long? fromRevision, long revision, int offset, int total, params ChunkPiece[] pieces) =>
        new(request.RequestId, status, fromRevision, revision, offset, total, pieces);

    [Fact]
    public void PagedSnapshotAndDeltaReachStreamerWithSharedBudget()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        Assert.Equal([chunk], h.Session.SetInterest([chunk]));
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var request));
        Assert.Equal(chunk.X, request.X);
        Assert.Equal(chunk.Z, request.Z);
        Assert.Null(request.KnownRevision);
        Assert.Equal(1, h.Session.PendingRequests);

        var pieces = Enumerable.Range(0, 300).Select(Piece).ToArray();
        Assert.Equal(ChunkClientOutcome.Downloading,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 1, 0, pieces.Length,
                pieces[..256])));
        Assert.Empty(h.Live);
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 1, 256, pieces.Length,
                pieces[256..])));
        Assert.Equal(0, h.Session.PendingRequests);
        Assert.True(h.Session.TryGetView(chunk, out long revision, out var view));
        Assert.Equal(1, revision);
        Assert.Equal(300, view.Count);
        Assert.Equal(23, h.Session.Process(23));
        Assert.Equal(23, h.Live.Count);
        Assert.Equal(277, h.Session.Process(1000));
        Assert.Equal(300, h.Live.Count);

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var delta));
        Assert.Equal(1, delta.KnownRevision);
        var added = Piece(300);
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(delta, ChunkUpdateStatus.Delta, 1, 2, 0, 1, added)));
        Assert.Equal(1, h.Session.Process(1));
        Assert.Equal(301, h.Live.Count);
        Assert.True(h.Session.TryGetView(chunk, out revision, out view));
        Assert.Equal(2, revision);
        Assert.Contains(added.Id, view.Keys);
        Assert.Equal(301, view.Count);
    }

    [Fact]
    public void DeltaGapRequiresSnapshotAndKeepsPreviousView()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Session.SetInterest([chunk]);
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var first));
        var initial = Piece();
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(first, ChunkUpdateStatus.Snapshot, null, 2, 0, 1, initial)));
        Assert.Equal(1, h.Session.Process(1));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var request));
        Assert.Equal(2, request.KnownRevision);
        Assert.Equal(ChunkClientOutcome.NeedsSnapshot,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Delta, 1, 3, 0, 2, Piece(), Piece())));
        Assert.Equal(0, h.Session.PendingRequests);
        Assert.True(h.Session.TryGetView(chunk, out long revision, out var view));
        Assert.Equal(2, revision);
        Assert.Equal([initial.Id], view.Keys);
        Assert.True(h.Session.Streamer.TryGetLoader(chunk, out var loader));
        Assert.Equal(2, loader!.Revision);

        // A forced snapshot does not send the stale revision and can recover.
        Assert.True(h.Session.TryCreateSyncRequest(chunk, true, out var recovery));
        Assert.Null(recovery.KnownRevision);
        var replacement = Piece();
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(recovery, ChunkUpdateStatus.Snapshot, null, 4, 0, 1, replacement)));
        Assert.Equal(2, h.Session.Process(2));
        Assert.Equal(new Instance("approved", 1, 0, 1), Assert.Single(h.Live));
        Assert.True(h.Session.TryGetView(chunk, out revision, out view));
        Assert.Equal(4, revision);
        Assert.Equal([replacement.Id], view.Keys);
    }

    [Fact]
    public void MalformedAndOutOfOrderPagesAreRejectedWithoutTouchingView()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Session.SetInterest([chunk]);
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var request));
        Assert.Equal(ChunkClientOutcome.Ignored,
            h.Session.AcceptPage(new ChunkPageData(Guid.NewGuid(), ChunkUpdateStatus.Snapshot, null,
                1, 0, 1, [Piece()])));
        Assert.Equal(ChunkClientOutcome.NeedsSnapshot,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 1, 1, 2, Piece())));
        Assert.Equal(0, h.Session.PendingRequests);
        Assert.False(h.Session.TryGetView(chunk, out _, out _));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.NeedsSnapshot,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, 1, 1, 0, 1, Piece())));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.Downloading,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 1, 0, 2, Piece())));
        Assert.Equal(ChunkClientOutcome.NeedsSnapshot,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 2, 1, 2, Piece())));
        Assert.False(h.Session.TryGetView(chunk, out _, out _));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        var duplicate = Piece();
        Assert.Equal(ChunkClientOutcome.Invalid,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 1, 0, 2, duplicate, duplicate)));
        Assert.False(h.Session.TryGetView(chunk, out _, out _));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.Invalid,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 1, 0, 1,
                new ChunkPiece(Guid.NewGuid(), "piece", 256, 0, 1))));
        Assert.False(h.Session.TryGetView(chunk, out _, out _));
    }

    [Fact]
    public void ErrorsAndUnchangedStatusesAreHandledWithoutChangingView()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Session.SetInterest([chunk]);
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var request));
        Assert.Equal(ChunkClientOutcome.Denied,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Denied, null, 0, 0, 0)));
        Assert.Equal(0, h.Session.PendingRequests);

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 3, 0, 1, Piece())));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.Unchanged,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Unchanged, 3, 3, 0, 0)));
        Assert.Equal(3, h.Session.Streamer.TryGetLoader(chunk, out var loader) ? loader!.Revision : -1);

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.NeedsSnapshot,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Unchanged, 4, 4, 0, 0)));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out request));
        Assert.Equal(ChunkClientOutcome.Invalid,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Invalid, null, 0, 0, 0, Piece())));
    }

    [Fact]
    public void EmptySnapshotAtRevisionZeroAllowsLaterDelta()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(-2, 3);
        Assert.Equal([chunk], h.Session.SetInterest([chunk]));
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var empty));
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(empty, ChunkUpdateStatus.Snapshot, null, 0, 0, 0)));
        Assert.Equal(0, h.Session.Process(1));
        Assert.Empty(h.Live);
        Assert.True(h.Session.TryGetView(chunk, out long revision, out var view));
        Assert.Equal(0, revision);
        Assert.Empty(view);
        Assert.True(h.Session.Streamer.TryGetLoader(chunk, out var loader));
        Assert.Equal(0, loader!.Revision);

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var delta));
        Assert.Equal(0, delta.KnownRevision);
        var added = Piece();
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(delta, ChunkUpdateStatus.Delta, 0, 1, 0, 1, added)));
        Assert.Equal(1, h.Session.Process(1));
        Assert.Single(h.Live);
        Assert.True(h.Session.TryGetView(chunk, out revision, out view));
        Assert.Equal(1, revision);
        Assert.Equal([added.Id], view.Keys);
    }

    [Fact]
    public void RetiredChunkDropsPendingAndReentryNeedsSnapshot()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        h.Session.SetInterest([chunk]);
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var request));
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(request, ChunkUpdateStatus.Snapshot, null, 5, 0, 1, Piece())));
        Assert.Equal(1, h.Session.Process(1));

        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out _));
        Assert.Equal(1, h.Session.PendingRequests);
        Assert.Empty(h.Session.SetInterest(Array.Empty<ChunkCoord>()));
        Assert.Equal(0, h.Session.ActiveCount);
        Assert.Equal(0, h.Session.PendingRequests);
        Assert.Equal(1, h.Session.Process(1));
        Assert.Empty(h.Live);

        Assert.Equal([chunk], h.Session.SetInterest([chunk]));
        Assert.True(h.Session.TryCreateSyncRequest(chunk, false, out var reconnect));
        Assert.Null(reconnect.KnownRevision);
        Assert.Equal(ChunkClientOutcome.Applied,
            h.Session.AcceptPage(Page(reconnect, ChunkUpdateStatus.Snapshot, null, 5, 0, 1, Piece())));
        Assert.Equal(1, h.Session.Process(1));
        Assert.Single(h.Live);
    }

    [Fact]
    public void PositionInterestAndInvalidRequestsLeaveStateIntact()
    {
        var h = new Harness();
        Assert.Equal([new ChunkCoord(-1, 0)], h.Session.SetPosition(-0.001, 0, 0));
        Assert.Equal(1, h.Session.ActiveCount);
        Assert.Throws<ArgumentException>(() => h.Session.SetInterest([new(0, 0), new(0, 0)]));
        Assert.Equal([new ChunkCoord(-1, 0)], h.Session.ActiveChunks);
        Assert.False(h.Session.TryCreateSyncRequest(new ChunkCoord(0, 0), false, out _));
        Assert.Throws<ArgumentNullException>(() => h.Session.SetInterest(null!));
        Assert.Throws<ArgumentNullException>(() => h.Session.AcceptPage(null!));

        Assert.True(h.Session.TryCreateSyncRequest(new ChunkCoord(-1, 0), false, out var first));
        Assert.True(h.Session.TryCreateSyncRequest(new ChunkCoord(-1, 0), false, out var second));
        Assert.NotEqual(first.RequestId, second.RequestId);
        Assert.Equal(ChunkClientOutcome.Ignored,
            h.Session.AcceptPage(Page(first, ChunkUpdateStatus.Snapshot, null, 1, 0, 0)));
        Assert.Equal(1, h.Session.PendingRequests);
    }

    [Fact]
    public void WireCodecMatchesSharedServerMessages()
    {
        Assert.Equal((int)ChunkStatus.Denied, (int)ChunkUpdateStatus.Denied);
        Assert.Equal((int)ChunkStatus.Invalid, (int)ChunkUpdateStatus.Invalid);
        Assert.Equal((int)ChunkStatus.Snapshot, (int)ChunkUpdateStatus.Snapshot);
        Assert.Equal((int)ChunkStatus.Delta, (int)ChunkUpdateStatus.Delta);
        Assert.Equal((int)ChunkStatus.Unchanged, (int)ChunkUpdateStatus.Unchanged);

        var world = new ChunkWorldInfo("world", 1, 1, 42, 256, 1);
        Guid requestId = Guid.NewGuid();
        byte[] encoded = ChunkWireCodec.EncodeSyncRequest(
            new ChunkSyncRequestData(requestId, world, -1, 2, 7));
        var request = MessagePackSerializer.Deserialize<ChunkSyncRequest>(encoded);
        Assert.Equal(requestId, request.RequestId);
        Assert.Equal(("world", 1, 1, 42, 256, 1),
            (request.World.WorldId, request.World.BaseVersion, request.World.GeneratorVersion,
                request.World.Seed, request.World.ChunkSizeMeters, request.World.CatalogVersion));
        Assert.Equal((-1, 2, 7L), (request.X, request.Z, request.KnownRevision));

        var objects = new[]
        {
            new ChunkObject(Guid.NewGuid().ToString("D"), "piece", 1, 0, 2),
            new ChunkObject(Guid.NewGuid().ToString("D"), "piece", 3, 4, 5)
        };
        ChunkUpdate update = new(ChunkStatus.Delta, 2, objects, null, 1);
        ChunkPage wirePage = Assert.Single(ChunkSandboxHandler.Pages(requestId, update));
        byte[] payload = MessagePackSerializer.Serialize(wirePage);
        Assert.True(ChunkWireCodec.TryDecodePage(payload, out ChunkPageData page));
        Assert.Equal(requestId, page.RequestId);
        Assert.Equal(ChunkUpdateStatus.Delta, page.Status);
        Assert.Equal((1L, 2L, 0, 2), (page.FromRevision, page.Revision, page.Offset, page.Total));
        Assert.Equal(2, page.Objects.Length);
        Assert.Equal(Guid.Parse(objects[0].ObjectId), page.Objects[0].Id);
        Assert.Equal(("piece", 1d, 0d, 2d),
            (page.Objects[0].PrefabId, page.Objects[0].LocalX, page.Objects[0].Y, page.Objects[0].LocalZ));

        Assert.False(ChunkWireCodec.TryDecodePage(null!, out _));
        Assert.False(ChunkWireCodec.TryDecodePage(Array.Empty<byte>(), out _));
        Assert.False(ChunkWireCodec.TryDecodePage(new byte[64 * 1024 + 1], out _));
        Assert.False(ChunkWireCodec.TryDecodePage([0xc1], out _));
        var invalid = new ChunkWirePage
        {
            RequestId = requestId,
            Status = (int)ChunkUpdateStatus.Snapshot,
            Revision = 1,
            Total = 1,
            Objects = [new Assets.Scripts.World.ChunkWireObject { ObjectId = "bad", PrefabId = "piece" }]
        };
        Assert.False(ChunkWireCodec.TryDecodePage(MessagePackSerializer.Serialize(invalid), out _));
    }
}
