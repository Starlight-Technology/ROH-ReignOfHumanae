using Assets.Scripts.World;

namespace ROH.Test.World;

public class ChunkInterestTests
{
    [Fact]
    public void PositionAtNegativeAndBoundarySamplesUsesFlooring()
    {
        Assert.Equal([new(-1, 0)], ChunkInterest.ForPosition(-0.001, 0, 256, 0));
        Assert.Equal([new(0, 0)], ChunkInterest.ForPosition(0, 255.999, 256, 0));
        Assert.Equal([new(1, -2)], ChunkInterest.ForPosition(256, -257, 256, 0));
        Assert.Equal([new(-3, -2)], ChunkInterest.ForPosition(-600, -290, 256, 0));
    }

    [Fact]
    public void RangeIsSortedDeterministicAndIncludesNeighbouringChunks()
    {
        var chunks = ChunkInterest.ForPosition(1, -1, 256, 1);
        Assert.Equal(9, chunks.Length);
        Assert.Equal(
            [
                new(-1, -2), new(-1, -1), new(-1, 0),
                new(0, -2), new(0, -1), new(0, 0),
                new(1, -2), new(1, -1), new(1, 0)
            ], chunks);
        Assert.Equal(chunks, ChunkInterest.Around(new(0, -1), 1));
    }

    [Fact]
    public void RejectsInvalidSamplesAndRanges()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ChunkInterest.ForPosition(double.NaN, 0, 256, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChunkInterest.ForPosition(0, double.PositiveInfinity, 256, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChunkInterest.ForPosition(0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChunkInterest.ForPosition(0, 0, 256, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChunkInterest.Around(new(0, 0), ChunkInterest.MaxRadius + 1));
        Assert.Throws<OverflowException>(() => ChunkInterest.Around(new(int.MaxValue - 1, 0), 2));
    }

    [Fact]
    public void RangeAtCoordinateLimitsCompletesWithoutOverflow()
    {
        var chunks = ChunkInterest.Around(new(int.MaxValue - 2, int.MinValue + 2), 2);
        Assert.Equal(25, chunks.Length);
        Assert.Equal(new(int.MaxValue - 4, int.MinValue), chunks[0]);
        Assert.Equal(new(int.MaxValue, int.MinValue + 4), chunks[^1]);
    }
}
