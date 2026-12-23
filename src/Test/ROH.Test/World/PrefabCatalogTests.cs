using MessagePack;

using ROH.StandardModels.World;

namespace ROH.Test.World;

public class PrefabCatalogTests
{
    private readonly WorldManifest _world = new("sandbox", 1, 1, 1234, 256, 2);
    private readonly PrefabDefinition _piece = new("sample_01", 2, 3, 4);

    [Fact]
    public void RoundTripPreservesApprovedBoundsAndRejectsUnknownReferences()
    {
        PrefabDefinition[] input = [_piece];
        PrefabCatalog catalog = new(2, input);
        input[0] = new("other", 1, 1, 1);
        var copy = MessagePackSerializer.Deserialize<PrefabCatalog>(MessagePackSerializer.Serialize(catalog));
        var piece = copy.Resolve(_world, _piece.Id);
        Assert.Equal((2f, 3f, 4f), (piece.Width, piece.Height, piece.Depth));
        Assert.Throws<KeyNotFoundException>(() => copy.Resolve(_world, "other"));
        Assert.Throws<InvalidOperationException>(() => new PrefabCatalog(1, [_piece]).Resolve(_world, _piece.Id));
    }

    [Theory]
    [InlineData("../asset")]
    [InlineData("Assets/House.prefab")]
    [InlineData("")]
    [InlineData("sample 01")]
    public void RejectsInvalidIds(string id) =>
        Assert.Throws<ArgumentException>(() => new PrefabDefinition(id, 1, 1, 1));

    [Fact]
    public void RejectsDuplicateEntriesAndInvalidDimensions()
    {
        Assert.Throws<ArgumentException>(() => new PrefabCatalog(2, [_piece, _piece]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrefabDefinition("a", 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrefabDefinition("a", 1, float.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrefabDefinition("a", 1, 1, float.PositiveInfinity));
    }
}
