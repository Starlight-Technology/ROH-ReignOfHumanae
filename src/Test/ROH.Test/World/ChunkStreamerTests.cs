using Assets.Scripts.World;

namespace ROH.Test.World;

public class ChunkStreamerTests
{
    private sealed record Instance(string Name, double X, double Y, double Z);

    private sealed class Harness
    {
        public readonly List<Instance> Live = [];
        public readonly List<(ChunkCoord Key, ChunkPrefabLoader<Instance> Loader)> Created = [];
        public readonly ChunkStreamer<Instance> Streamer;

        public Harness()
        {
            Streamer = new ChunkStreamer<Instance>(key =>
            {
                var loader = new ChunkPrefabLoader<Instance>(key.X, key.Z, 256,
                    new Dictionary<string, Instance> { ["piece"] = new("approved", 0, 0, 0) },
                    (template, x, y, z) =>
                    {
                        var item = new Instance(template.Name, x, y, z);
                        Live.Add(item);
                        return item;
                    }, item => Assert.True(Live.Remove(item)));
                Created.Add((key, loader));
                return loader;
            });
        }
    }

    private static ChunkPiece Piece(double x = 1, double y = 0, double z = 2) =>
        new(Guid.NewGuid(), "piece", x, y, z);

    [Fact]
    public void LoadsAndUnloadsActiveChunksWithinSharedBudget()
    {
        var h = new Harness();
        var left = new ChunkCoord(-1, 0);
        var right = new ChunkCoord(0, 0);
        Assert.True(h.Streamer.SetInterest([left, right]));
        Assert.False(h.Streamer.SetInterest([right, left]));
        Assert.Equal(2, h.Streamer.ActiveCount);
        Assert.Equal([left, right], h.Streamer.ActiveChunks);
        Assert.True(h.Streamer.SetView(left, 1, [Piece(), Piece(2)]));
        Assert.True(h.Streamer.SetView(right, 1, [Piece(), Piece(2)]));
        Assert.Equal(4, h.Streamer.Pending);

        Assert.Equal(3, h.Streamer.Process(3));
        Assert.Equal(3, h.Live.Count);
        Assert.Equal(1, h.Streamer.Pending);
        Assert.Equal(1, h.Streamer.Process(10));
        Assert.Equal(4, h.Live.Count);

        // Retired chunk drains before the newly active chunk may spawn.
        Assert.True(h.Streamer.SetInterest([right]));
        Assert.Equal(1, h.Streamer.ActiveCount);
        Assert.Equal(1, h.Streamer.RetiringCount);
        Assert.False(h.Streamer.SetView(left, 2, [Piece()]));
        Assert.Equal(1, h.Streamer.Process(1));
        Assert.Equal(1, h.Streamer.RetiringCount);
        Assert.Equal(3, h.Live.Count);
        Assert.Equal(1, h.Streamer.Process(10));
        Assert.Equal(0, h.Streamer.RetiringCount);
        Assert.Equal(2, h.Live.Count);
        Assert.All(h.Live, item => Assert.True(item.X >= 0));
    }

    [Fact]
    public void ReenteringChunkWaitsForOldLoaderToDrainBeforeSpawning()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        var other = new ChunkCoord(1, 0);
        Assert.True(h.Streamer.SetInterest([chunk]));
        Assert.True(h.Streamer.SetView(chunk, 1, [Piece(), Piece(2)]));
        Assert.Equal(2, h.Streamer.Process(2));

        Assert.True(h.Streamer.SetInterest([other]));
        Assert.Equal(1, h.Streamer.Process(1));
        Assert.Single(h.Live);
        Assert.Equal(1, h.Streamer.RetiringCount);

        Assert.True(h.Streamer.SetInterest([chunk]));
        Assert.Equal(1, h.Streamer.ActiveCount);
        Assert.Equal(1, h.Streamer.RetiringCount);
        Assert.True(h.Streamer.SetView(chunk, 2, [Piece(3)]));
        Assert.True(h.Streamer.TryGetLoader(chunk, out var replacement));
        Assert.NotNull(replacement);
        Assert.Equal(2, replacement!.Revision);
        Assert.Equal(3, h.Created.Count);

        // The last object of the retired loader is removed before the replacement spawns.
        Assert.Equal(1, h.Streamer.Process(1));
        Assert.Empty(h.Live);
        Assert.Equal(0, h.Streamer.RetiringCount);
        Assert.Equal(1, h.Streamer.Process(1));
        Assert.Equal(new Instance("approved", 3, 0, 2), Assert.Single(h.Live));
    }

    [Fact]
    public void InvalidInputsLeaveActiveChunksUntouched()
    {
        var h = new Harness();
        var chunk = new ChunkCoord(0, 0);
        Assert.True(h.Streamer.SetInterest([chunk]));
        Assert.Throws<ArgumentNullException>(() => h.Streamer.SetInterest(null!));
        Assert.Throws<ArgumentException>(() => h.Streamer.SetInterest([chunk, chunk]));
        Assert.False(h.Streamer.SetView(new(1, 1), 1, [Piece()]));
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Streamer.Process(-1));
        Assert.Equal([chunk], h.Streamer.ActiveChunks);
        Assert.Throws<InvalidOperationException>(() =>
            new ChunkStreamer<Instance>(_ => null!).SetInterest([chunk]));
    }
}
