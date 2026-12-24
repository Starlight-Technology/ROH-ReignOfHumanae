using MongoDB.Bson;
using MongoDB.Driver;

using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public class ChunkSandboxTests
{
    private static readonly WorldManifest World = new("sandbox", 1, 1, 42, 256, 1);
    private static readonly PrefabCatalog Catalog = new(1, [new("piece", 2, 3, 4), new("wide", 4, 1, 2)]);
    private static readonly ChunkActor Owner = new(new("d736534e-0ad9-497e-aef7-20e4886ea773"), World.WorldId);
    private static readonly ChunkActor Reader = new(new("79cce381-7b0d-4910-beda-8ba62ad31f73"), World.WorldId);
    private static readonly PlaceObject First = new(new("a52c1c80-e023-4e25-a99c-bae7ca09fa11"), 0, "piece", 1, 254);

    private sealed class TestClock : TimeProvider
    {
        public override long TimestampFrequency => 1000;
        public long Now { get; set; }
        public override long GetTimestamp() => Now;
    }

    private static MongoClient Client() =>
        new($"mongodb://127.0.0.1:{int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!)}/?directConnection=true&serverSelectionTimeoutMS=10000");

    private static ChunkSandbox Plot(IMongoDatabase db, TimeProvider? clock = null) =>
        new(new(db, World, Catalog), -1, 2, Owner.CharacterId, [Reader.CharacterId], clock);

    [Fact]
    public async Task RejectsUnauthorizedAndIncompatibleRequestsBeforeReadingStorage()
    {
        using MongoClient offline = new("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=100");
        var plot = Plot(offline.GetDatabase("offline"));
        var address = plot.Address;
        CancellationToken token = CancellationToken.None;
        foreach (var actor in new[] { Owner with { CharacterId = Guid.Empty }, Owner with { WorldId = "other" },
            Owner with { CharacterId = Guid.NewGuid() } })
        {
            Assert.Equal(ChunkStatus.Denied, (await plot.PlaceAsync(actor, address, First, token)).Status);
            Assert.Equal(ChunkStatus.Denied, (await plot.SyncAsync(actor, address, null, token)).Status);
        }

        Assert.Equal(ChunkStatus.Denied, (await plot.PlaceAsync(Reader, address, First, token)).Status);
        var wrongBase = address with { World = new("sandbox", 2, 1, 42, 256, 1) };
        Assert.Equal(ChunkStatus.Incompatible, (await plot.PlaceAsync(Owner, wrongBase, First, token)).Status);
        Assert.Equal(ChunkStatus.Incompatible, (await plot.SyncAsync(Reader, address with { X = 0 }, null, token)).Status);
        Assert.Equal(ChunkStatus.Invalid, (await plot.SyncAsync(Owner, address, -1, token)).Status);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plot.PlaceAsync(Owner, address, First, new(true)));
    }

    [Fact]
    public async Task BoundsCatalogAndRateLimitsApplyBeforeStorage()
    {
        using MongoClient offline = new("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=100");
        TestClock clock = new();
        var plot = Plot(offline.GetDatabase("offline"), clock);
        PlaceObject[] invalid =
        [
            First with { MutationId = Guid.Empty }, First with { ExpectedRevision = -1 },
            First with { ExpectedRevision = long.MaxValue }, First with { PrefabId = "unknown" },
            First with { LocalX = 0.999 }, First with { LocalZ = 254.001 },
            First with { LocalX = double.NaN }, First with { LocalZ = double.PositiveInfinity }
        ];
        foreach (var request in invalid.Concat(invalid))
            Assert.Equal(ChunkStatus.Invalid, (await plot.PlaceAsync(Owner, plot.Address, request, default)).Status);

        clock.Now = 999;
        Assert.Equal(ChunkStatus.Throttled, (await plot.SyncAsync(Owner, plot.Address, null, default)).Status);
        Assert.Equal(ChunkStatus.Invalid, (await plot.SyncAsync(Reader, plot.Address, -1, default)).Status);
        clock.Now = 1000;
        Assert.Equal(ChunkStatus.Invalid, (await plot.SyncAsync(Owner, plot.Address, -1, default)).Status);
    }

    [Mongo]
    public async Task DuplicateAndCompetingPlacementsConvergeAcrossRestart()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var mongo = Client();
        var db = mongo.GetDatabase("roh_placement_smoke");
        var plot = Plot(db);
        var address = plot.Address;
        var other = Plot(db);
        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            var empty = await plot.SyncAsync(Reader, address, null, token);
            Assert.Equal((ChunkStatus.Snapshot, 0L), (empty.Status, empty.Revision));
            Assert.Empty(empty.Objects);

            var pair = await Task.WhenAll(plot.PlaceAsync(Owner, address, First, token),
                other.PlaceAsync(Owner, address, First, token));
            Assert.Single(pair, r => r.Status == ChunkStatus.Applied);
            Assert.Single(pair, r => r.Status == ChunkStatus.Replayed);
            Assert.Equal(pair[0].ObjectId, pair[1].ObjectId);
            Assert.Equal(ChunkStatus.MutationIdReused,
                (await plot.PlaceAsync(Owner, address, First with { LocalX = 2 }, token)).Status);

            PlaceObject next = new(Guid.NewGuid(), 1, "wide", 4, 254);
            Assert.Equal(ChunkStatus.Occupied, (await plot.PlaceAsync(Owner, address, next with { LocalX = 3.99 }, token)).Status);
            var race = await Task.WhenAll(plot.PlaceAsync(Owner, address, next, token),
                other.PlaceAsync(Owner, address, next with { MutationId = Guid.NewGuid(), LocalX = 8 }, token));
            Assert.Single(race, r => r.Status == ChunkStatus.Applied);
            Assert.Single(race, r => r.Status == ChunkStatus.Conflict);
            Assert.All(race, r => Assert.Equal(2, r.Revision));
        }

        var replay = await plot.PlaceAsync(Owner, address, First, token);
        Assert.Equal(ChunkStatus.Replayed, replay.Status);
        Assert.Equal(1, replay.Revision);
        var snapshot = await plot.SyncAsync(Owner, address, null, token);
        Assert.Equal((ChunkStatus.Snapshot, 2L), (snapshot.Status, snapshot.Revision));
        Assert.Equal(2, snapshot.Objects.Count);
        Assert.Equal(replay.ObjectId, snapshot.Objects[0].ObjectId);
        var delta = await other.SyncAsync(Reader, address, 0, token);
        Assert.Equal((ChunkStatus.Delta, 2L), (delta.Status, delta.Revision));
        Assert.Equal(snapshot.Objects, delta.Objects);
        Assert.Equal(snapshot.Objects[1], Assert.Single((await other.SyncAsync(Reader, address, 1, token)).Objects));
        var current = await other.SyncAsync(Reader, address, 2, token);
        Assert.Equal(ChunkStatus.Unchanged, current.Status);
        Assert.Empty(current.Objects);
        Assert.Equal(ChunkStatus.Snapshot, (await other.SyncAsync(Reader, address, 3, token)).Status);
        Assert.False(await new ChunkRepository(db, World, Catalog).TrySaveAsync(-1, 2, 2, [], token));
    }

    [Mongo]
    public async Task SnapshotPrefixAndLargeGapsRequireFullSyncAndDamagedHistoryFailsClosed()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var mongo = Client();
        var db = mongo.GetDatabase($"roh_prefix_{Guid.NewGuid():N}");
        TestClock clock = new();
        var plot = Plot(db, clock);
        var address = plot.Address;
        ChunkRepository repository = new(db, World, Catalog);
        ChunkObject imported = new(Guid.NewGuid().ToString(), "piece", 1, 0, 2);
        Assert.True(await repository.TrySaveAsync(-1, 2, 0, [imported], token));
        for (int i = 1; i <= 33; i++)
        {
            clock.Now += 1000;
            var command = new PlaceObject(Guid.NewGuid(), i, "piece", 1 + i * 2, 2);
            Assert.Equal(ChunkStatus.Applied, (await plot.PlaceAsync(Owner, address, command, token)).Status);
            if (i == 1)
            {
                var sync = await plot.SyncAsync(Reader, address, 0, token);
                Assert.Equal(ChunkStatus.Snapshot, sync.Status);
                Assert.Equal(imported, sync.Objects[0]);
            }
        }

        Assert.Equal(ChunkStatus.Snapshot, (await plot.SyncAsync(Reader, address, 1, token)).Status);
        var delta = await plot.SyncAsync(Reader, address, 2, token);
        Assert.Equal(ChunkStatus.Delta, delta.Status);
        Assert.Equal(32, delta.Objects.Count);
        var collection = db.GetCollection<BsonDocument>("world_chunks");
        await collection.UpdateOneAsync(Builders<BsonDocument>.Filter.Empty,
            Builders<BsonDocument>.Update.Set("Placements.0.Revision", 7L), cancellationToken: token);
        await Assert.ThrowsAsync<InvalidDataException>(() => plot.SyncAsync(Reader, address, 2, token));
    }
}
