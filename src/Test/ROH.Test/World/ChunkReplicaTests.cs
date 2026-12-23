using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public class ChunkReplicaTests
{
    private static readonly WorldManifest World = new("sandbox", 1, 1, 42, 256, 1);
    private static readonly PrefabCatalog Catalog = new(1, [new("piece", 2, 3, 4)]);
    private readonly ChunkReplica _replica = new(World, Catalog, -1, 0);
    private readonly ChunkObject _first = new(Guid.NewGuid().ToString(), "piece", 1, 0, 2);
    private readonly ChunkObject _second = new(Guid.NewGuid().ToString(), "piece", 3, 0, 2);

    [Fact]
    public void MissingAndReorderedDeltasCannotPartiallyAdvanceOrRollBackTheReplica()
    {
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, _replica.Apply(World, -1, 0, 0, 1, [_first]));
        Assert.Null(_replica.Revision);
        Assert.Equal(ChunkApplyResult.Applied, _replica.Apply(World, -1, 0, null, 0, []));
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, _replica.Apply(World, -1, 0, 1, 2, [_second]));
        Assert.Equal(ChunkApplyResult.NeedsSnapshot, _replica.Apply(World, -1, 0, 0, 2, [_first]));
        Assert.Equal(0, _replica.Revision);
        Assert.Empty(_replica.Objects);

        Assert.Equal(ChunkApplyResult.Applied, _replica.Apply(World, -1, 0, 0, 2, [_first, _second]));
        var view = _replica.Objects;
        Assert.Equal(ChunkApplyResult.Ignored, _replica.Apply(World, -1, 0, 0, 2, [_first, _second]));
        Assert.Equal(ChunkApplyResult.Ignored, _replica.Apply(World, -1, 0, null, 1, [_first]));
        Assert.Same(view, _replica.Objects);
        Assert.Equal(2, _replica.Revision);
        Assert.Equal(ChunkApplyResult.Applied, _replica.Apply(World, -1, 0, null, 8, [_second]));
        Assert.Equal(2, view.Count);
        Assert.Equal(_second, Assert.Single(_replica.Objects).Value);
    }

    [Fact]
    public void WrongScopeOrInvalidObjectLeavesTheWholeBatchUnapplied()
    {
        Assert.Equal(ChunkApplyResult.Applied, _replica.Apply(World, -1, 0, null, 1, [_first]));
        WorldManifest changed = new("sandbox", 2, 1, 42, 256, 1);
        Assert.Equal(ChunkApplyResult.Incompatible, _replica.Apply(changed, -1, 0, 1, 2, [_second]));
        Assert.Equal(ChunkApplyResult.Incompatible, _replica.Apply(World, 0, 0, 1, 2, [_second]));
        foreach (var bad in new[] { _first, _second, _first with { ObjectId = Guid.Empty.ToString() },
            _first with { ObjectId = Guid.NewGuid().ToString(), PrefabId = "other" },
            _first with { ObjectId = Guid.NewGuid().ToString(), LocalX = 0 },
            _first with { ObjectId = Guid.NewGuid().ToString(), Y = double.NaN } })
        {
            Assert.Equal(ChunkApplyResult.Invalid, _replica.Apply(World, -1, 0, 1, 3, [_second, bad]));
            Assert.Equal(1, _replica.Revision);
            Assert.Equal(_first, Assert.Single(_replica.Objects).Value);
        }
    }
}
