using MongoDB.Driver;

using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

internal sealed class MongoAttribute : FactAttribute
{
    public MongoAttribute()
    {
        if (Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT") is null)
            Skip = "Requires disposable MongoDB. See scripts/roh-world-restart.sh.";
    }
}

public class ChunkRepositoryTests
{
    [Mongo]
    public async Task ChunkSurvivesRestartAndRejectsConflictingWrites()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        CancellationToken token = timeout.Token;
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=10000");
        var db = mongo.GetDatabase("roh_world_smoke");
        PrefabCatalog catalog = new(1, [new("test-piece", 2, 3, 4)]);
        ChunkRepository Repository(int version = 1, int seed = 42) =>
            new(db, new WorldManifest("sandbox", version, 1, seed, 256, 1), catalog);

        var repository = Repository();
        ChunkObject piece = new("47947adb-f044-4491-b433-66580fd0cfcb", "test-piece", 1, 2, 254);
        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            Assert.Null(await repository.LoadAsync(-1, 0, token));
            Assert.True(await repository.TrySaveAsync(-1, 0, 0, [piece], token));
            Assert.False(await repository.TrySaveAsync(-1, 0, 0, [], token));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                repository.TrySaveAsync(-1, 0, 1, [piece, piece], token));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                repository.TrySaveAsync(-1, 0, 1, [piece with { LocalZ = 254.01 }], token));
            await Assert.ThrowsAsync<KeyNotFoundException>(() =>
                repository.TrySaveAsync(-1, 0, 1, [piece with { PrefabId = "unknown" }], token));

            var results = await Task.WhenAll(
                repository.TrySaveAsync(-1, 0, 1, [piece with { Y = 3 }], token),
                Repository().TrySaveAsync(-1, 0, 1, [piece with { Y = 4 }], token));
            Assert.Single(results, won => won);
            var saved = await repository.LoadAsync(-1, 0, token);
            Assert.Equal(results[0] ? 3 : 4, Assert.Single(saved!.Objects).Y);
            Assert.True(await repository.TrySaveAsync(-1, 0, 2, [piece], token));
        }

        Assert.Null(await Repository(version: 2).LoadAsync(-1, 0, token));
        Assert.Null(await repository.LoadAsync(0, 0, token));
        var incompatible = Repository(seed: 123);
        await Assert.ThrowsAsync<InvalidDataException>(() => incompatible.LoadAsync(-1, 0, token));
        Assert.False(await incompatible.TrySaveAsync(-1, 0, 3, [], token));
        var restored = await Repository().LoadAsync(-1, 0, token);
        Assert.NotNull(restored);
        Assert.Equal(3, restored.Revision);
        Assert.Equal(piece, Assert.Single(restored.Objects));
    }
}
