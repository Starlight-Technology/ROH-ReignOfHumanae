using MessagePack;

using ROH.Contracts.WebSocket;
using ROH.Gateway.Realtime;
using ROH.Service.World.State;
using ROH.StandardModels.World;
using ROH.Test.Realtime;

namespace ROH.Test.World;

public class ChunkTransferTests
{
    private static readonly WorldManifest World = new("test", 1, 1, 42, 256, 1);
    private static readonly string Prefab = new('x', 64);
    private static readonly PrefabCatalog Catalog = new(1, [new(Prefab, 1, 1, 1)]);
    private readonly ChunkReplica _view = new(World, Catalog, -1, 0);
    private readonly Guid _id = Guid.NewGuid();

    private static ChunkObject Piece(int i) =>
        new(Guid.NewGuid().ToString(), Prefab, i % 64 + 0.5, 0, i / 64 + 0.5);

    [Fact]
    public void FullChunkFitsFourBoundedEnvelopesAndAppearsOnlyAfterLastPage()
    {
        var objects = Enumerable.Range(0, WorldManifest.MaxChunkObjects).Select(Piece).ToArray();
        ChunkUpdate update = new(ChunkStatus.Snapshot, 1, objects);
        var pages = ChunkSandboxHandler.Pages(_id, update).ToArray();
        Assert.Equal(4, pages.Length);
        ChunkTransfer transfer = new(_id, _view, World, -1, 0);
        foreach (var page in pages)
        {
            RealtimeEnvelope envelope = new() { Type = ChunkSandboxHandler.Page, Payload = MessagePackSerializer.Serialize(page) };
            Assert.InRange(MessagePackSerializer.Serialize(envelope).Length, 1, 64 * 1024);
            Assert.Empty(_view.Objects);
            var result = transfer.Accept(page.RequestId, page.FromRevision, page.Revision, page.Offset, page.Total, page.Objects);
            if (page == pages[^1])
                Assert.Equal(ChunkApplyResult.Applied, result);
            else
                Assert.Null(result);
        }
        Assert.Equal(WorldManifest.MaxChunkObjects, _view.Objects.Count);
        Assert.Equal(1, _view.Revision);
    }

    [Theory]
    [InlineData(1, 2, 0, null)]
    [InlineData(1, 2, 2, null)]
    [InlineData(2, 2, 1, null)]
    [InlineData(1, 3, 1, null)]
    [InlineData(1, 2, 1, 0L)]
    public void InconsistentPagesDiscardTheWholeBatch(long revision, int total, int offset, long? from)
    {
        ChunkTransfer transfer = new(_id, _view, World, -1, 0);
        Assert.Null(transfer.Accept(_id, null, 1, 0, 2, [Piece(0)]));
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, transfer.Accept(_id, from, revision, offset, total, [Piece(1)]));
        Assert.Equal(ChunkApplyResult.Ignored, transfer.Accept(_id, null, 1, 1, 2, [Piece(1)]));
        Assert.Null(_view.Revision);
        Assert.Empty(_view.Objects);
    }

    [Fact]
    public void BoundedReceiverRejectsOversizeAndIgnoresResponsesForOtherRequests()
    {
        ChunkTransfer transfer = new(_id, _view, World, -1, 0);
        Assert.Equal(ChunkApplyResult.Ignored, transfer.Accept(Guid.NewGuid(), null, 0, 0, 0, []));
        Assert.Equal(ChunkApplyResult.Applied, transfer.Accept(_id, null, 0, 0, 0, []));
        Assert.Equal(ChunkApplyResult.Ignored, transfer.Accept(_id, null, 1, 0, 1, [Piece(0)]));
        ChunkTransfer Next() => new(_id, _view, World, -1, 0);
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, Next().Accept(_id, null, 1, 0, int.MaxValue, [Piece(0)]));
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, Next().Accept(_id, null, 1, 0, 1, []));
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, Next().Accept(_id, null, 1, 0, 257, new ChunkObject[257]));
        Assert.Equal(0, _view.Revision);
    }
}
