using MongoDB.Driver;

using ROH.Gateway.Realtime;

namespace ROH.Test.Realtime;

public class ChunkSandboxOptionsTests
{
    private static ChunkSandboxOptions Valid() => new()
    {
        Enabled = true,
        WorldId = "sandbox",
        BaseVersion = 1,
        GeneratorVersion = 1,
        Seed = 42,
        ChunkSizeMeters = 256,
        CatalogVersion = 1,
        X = -1,
        Z = 2,
        OwnerCharacterId = "d736534e-0ad9-497e-aef7-20e4886ea773",
        ReaderCharacterIds = ["79cce381-7b0d-4910-beda-8ba62ad31f73"],
        Prefabs = [new ChunkSandboxPrefabOptions { Id = "piece", Width = 2, Height = 3, Depth = 4 }]
    };

    [Fact]
    public void ProductionNeverEnablesTheSandbox()
    {
        ChunkSandboxOptions options = Valid();
        Assert.True(options.ShouldEnable(isDevelopment: true));
        Assert.False(options.ShouldEnable(isDevelopment: false));
        options.Enabled = false;
        Assert.False(options.ShouldEnable(isDevelopment: true));
    }

    [Fact]
    public void RejectsIncompleteOrInvalidConfiguration()
    {
        ChunkSandboxOptions options = Valid();
        options.OwnerCharacterId = "";
        Assert.Throws<InvalidOperationException>(options.Validate);

        options = Valid();
        options.ReaderCharacterIds = ["not-a-guid"];
        Assert.Throws<InvalidOperationException>(options.Validate);

        options = Valid();
        options.Prefabs = [];
        Assert.Throws<InvalidOperationException>(options.Validate);

        options = Valid();
        options.Prefabs = [new ChunkSandboxPrefabOptions { Id = "piece", Width = 0, Height = 3, Depth = 4 }];
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        options = Valid();
        options.Prefabs =
        [
            new ChunkSandboxPrefabOptions { Id = "piece", Width = 2, Height = 3, Depth = 4 },
            new ChunkSandboxPrefabOptions { Id = "piece", Width = 2, Height = 3, Depth = 4 }
        ];
        Assert.Throws<ArgumentException>(options.Validate);

        options = Valid();
        options.ChunkSizeMeters = 0;
        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }

    [Fact]
    public void CreatesPlotFromValidatedConfiguration()
    {
        ChunkSandboxOptions options = Valid();
        using MongoClient client = new("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=100");
        var sandbox = options.CreateSandbox(client.GetDatabase("sandbox_options"));
        Assert.Equal("sandbox", sandbox.Address.World.WorldId);
        Assert.Equal((-1, 2), (sandbox.Address.X, sandbox.Address.Z));
    }
}
