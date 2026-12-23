using Assets.Scripts.World;

namespace ROH.Test.World;

public class ChunkPrefabLoaderTests
{
    private sealed record Instance(string Name, double X, double Y, double Z);
    private readonly List<Instance> _live = [];
    private readonly ChunkPrefabLoader<Instance> _loader;
    private static readonly ChunkPiece First = new(Guid.NewGuid(), "piece", 1, 3, 254);
    private static readonly ChunkPiece Second = new(Guid.NewGuid(), "piece", 5, 0, 2);

    public ChunkPrefabLoaderTests()
    {
        _loader = new(-1, 2, 256, new Dictionary<string, Instance> { ["piece"] = new("approved", 0, 0, 0) },
            (template, x, y, z) =>
            {
                var item = new Instance(template.Name, x, y, z);
                _live.Add(item);
                return item;
            }, item => Assert.True(_live.Remove(item)));
    }

    [Fact]
    public void NewerViewCancelsQueuedSpawnsAndKeepsStableInstances()
    {
        Assert.True(_loader.SetView(1, [First, Second]));
        Assert.Equal(0, _loader.Process(0));
        Assert.Equal(1, _loader.Process(1));
        var original = Assert.Single(_live);
        Assert.Equal(new Instance("approved", -255, 3, 766), original);
        Assert.True(_loader.SetView(2, [First]));
        Assert.Equal(0, _loader.Pending);
        Assert.False(_loader.SetView(1, [Second]));
        Assert.False(_loader.SetView(2, [Second]));
        Assert.Same(original, Assert.Single(_live));
        Assert.True(_loader.SetView(3, [new(First.Id, "piece", 4, 3, 2)]));
        Assert.Equal(1, _loader.Process(1));
        Assert.Empty(_live);
        Assert.Equal(1, _loader.Process(1));
        Assert.Equal(-252, Assert.Single(_live).X);
    }

    [Fact]
    public void EmptySnapshotAtZeroIsAcceptedButZeroReceiverWithPiecesRejected()
    {
        Assert.False(_loader.SetView(0, [First]));
        Assert.Equal(0, _loader.Pending);
        Assert.True(_loader.SetView(0, Array.Empty<ChunkPiece>()));
        Assert.Equal(0, _loader.Revision);
        Assert.Equal(0, _loader.Process(1));
        Assert.Empty(_live);
        Assert.False(_loader.SetView(0, Array.Empty<ChunkPiece>()));
        Assert.True(_loader.SetView(1, [First]));
        Assert.Equal(1, _loader.Process(1));
        Assert.Single(_live);
    }

    [Fact]
    public void InvalidViewPreservesQueueAndUnloadRejectsLateResponses()
    {
        Assert.True(_loader.SetView(1, [First, Second]));
        Assert.False(_loader.SetView(2, [First, First]));
        Assert.False(_loader.SetView(2, [new(Guid.NewGuid(), "unknown", 1, 0, 2)]));
        Assert.False(_loader.SetView(2, [new(Guid.NewGuid(), "piece", 256, 0, 2)]));
        Assert.False(_loader.SetView(2, [new(Guid.NewGuid(), "piece", 1, double.NaN, 2)]));
        Assert.Equal(1, _loader.Revision);
        Assert.Equal(2, _loader.Pending);
        Assert.Equal(1, _loader.Process(1));
        _loader.BeginUnload();
        _loader.BeginUnload();
        Assert.False(_loader.SetView(2, [Second]));
        Assert.Equal(1, _loader.Process(2));
        Assert.Empty(_live);
        Assert.Equal(0, _loader.Pending);
        Assert.Equal(0, _loader.InstanceCount);
    }
}
