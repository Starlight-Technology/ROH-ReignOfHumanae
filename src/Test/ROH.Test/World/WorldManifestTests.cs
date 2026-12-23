using MessagePack;

using ROH.StandardModels.World;

namespace ROH.Test.World;

public class WorldManifestTests
{
    private readonly WorldManifest _world = new("sample", 1, 2, -42, 256, 3);

    [Theory]
    [InlineData(0, -0.01, 0, -1)]
    [InlineData(-256, 256, -1, 1)]
    [InlineData(-256.01, 255.99, -2, 0)]
    [InlineData(512, -512, 2, -2)]
    public void ChunkOwnsLowerEdge(double x, double z, int expectedX, int expectedZ) =>
        Assert.Equal((expectedX, expectedZ), _world.GetChunk(x, z));

    [Fact]
    public void RejectsInvalidCoordinatesAndSize()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _world.GetChunk(double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _world.GetChunk(0, double.PositiveInfinity));
        Assert.Throws<OverflowException>(() => _world.GetChunk(double.MaxValue, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorldManifest("sample", 1, 2, -42, 0, 3));
    }

    [Fact]
    public void CacheRequiresMatchingWorldGenerationAndCatalog()
    {
        var copy = MessagePackSerializer.Deserialize<WorldManifest>(MessagePackSerializer.Serialize(_world));
        Assert.True(_world.IsCompatibleWith(copy));
        Assert.False(_world.IsCompatibleWith(new("other", 1, 2, -42, 256, 3)));
        Assert.False(_world.IsCompatibleWith(new("sample", 2, 2, -42, 256, 3)));
        Assert.False(_world.IsCompatibleWith(new("sample", 1, 3, -42, 256, 3)));
        Assert.False(_world.IsCompatibleWith(new("sample", 1, 2, 42, 256, 3)));
        Assert.False(_world.IsCompatibleWith(new("sample", 1, 2, -42, 256, 4)));
        WorldManifest larger = new("sample", 1, 2, -42, 512, 3);
        Assert.False(_world.IsCompatibleWith(larger));
        Assert.Equal((0, -1), larger.GetChunk(256, -512));
    }
}
