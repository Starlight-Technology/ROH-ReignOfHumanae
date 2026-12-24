using MongoDB.Bson;
using MongoDB.Driver;

using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public class TerrainRepositoryTests
{
    private sealed class TestClock : TimeProvider
    {
        public override long TimestampFrequency => 1000;
        public long Now { get; set; }
        public override long GetTimestamp() => Now;
    }

    private static MongoClient Client() =>
        new($"mongodb://127.0.0.1:{int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!)}/?directConnection=true&serverSelectionTimeoutMS=10000");

    private static TerrainRepository Repository(IMongoDatabase db, int baseVersion = 1,
        int generatorVersion = 1, int seed = 42, int catalogVersion = 1) =>
        new(db, new WorldManifest(TerrainFixtures.WorldId, baseVersion, generatorVersion, seed, 256,
            catalogVersion));

    private static string StateHash(TerrainTileState state) =>
        TerrainStateCodec.Hash(TerrainStateCodec.Encode(state));

    private static async Task<BsonDocument?> RawRevision(IMongoDatabase db, int x, int z, long revision,
        CancellationToken token)
    {
        var filter = Builders<BsonDocument>.Filter.And(
            Builders<BsonDocument>.Filter.Eq("_id.WorldId", TerrainFixtures.WorldId),
            Builders<BsonDocument>.Filter.Eq("_id.BaseVersion", 1),
            Builders<BsonDocument>.Filter.Eq("_id.X", x),
            Builders<BsonDocument>.Filter.Eq("_id.Z", z),
            Builders<BsonDocument>.Filter.Eq("_id.Revision", revision));
        return await db.GetCollection<BsonDocument>("world_terrain").Find(filter)
            .FirstOrDefaultAsync(token);
    }

    private static async Task<long> RawCount(IMongoDatabase db, CancellationToken token) =>
        await db.GetCollection<BsonDocument>("world_terrain")
            .CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: token);

    private static void AssertReceipt(TerrainPatchReceipt receipt, Guid mutationId,
        TerrainPatchStatus status, long revision)
    {
        Assert.Equal(mutationId, receipt.MutationId);
        Assert.Equal(status, receipt.Status);
        Assert.Equal(revision, receipt.Revision);
    }

    [Fact]
    public async Task RejectsUnauthorizedInvalidAndThrottledRequestsBeforeReadingStorage()
    {
        using MongoClient offline = new("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=100");
        var db = offline.GetDatabase("offline");
        TestClock clock = new();
        TerrainTileState baseState = TerrainFixtures.BaseState();
        ChunkActor owner = new(TerrainFixtures.OwnerId, TerrainFixtures.WorldId);
        var plot = new TerrainSandbox(Repository(db), -1, 2, TerrainFixtures.OwnerId,
            baseState, clock);
        ChunkAddress address = plot.Address;

        foreach (var actor in new[]
        {
            owner with { CharacterId = Guid.Empty },
            owner with { CharacterId = TerrainFixtures.OtherId },
            owner with { WorldId = "other" }
        })
        {
            Assert.Equal(TerrainPatchStatus.Denied,
                (await plot.ApplyAsync(actor, address, TerrainFixtures.Patch1(), default)).Status);
            Assert.Equal(TerrainPatchStatus.Denied,
                (await plot.RollbackAsync(actor, address,
                    new TerrainRollbackCommand(Guid.NewGuid(), 1, 0), default)).Status);
        }

        Assert.Equal(TerrainPatchStatus.Incompatible,
            (await plot.ApplyAsync(owner, address with { X = 0 }, TerrainFixtures.Patch1(), default)).Status);
        Assert.Equal(TerrainPatchStatus.Incompatible,
            (await plot.ApplyAsync(owner, address with { World = new("sandbox", 2, 1, 42, 256, 1) },
                TerrainFixtures.Patch1(), default)).Status);

        for (int i = 0; i < 14; i++)
            Assert.Equal(TerrainPatchStatus.Invalid,
                (await plot.ApplyAsync(owner, address,
                    new TerrainPatchCommand(Guid.NewGuid(), 0, [], [], [], []), default)).Status);

        Assert.Equal(TerrainPatchStatus.Throttled,
            (await plot.ApplyAsync(owner, address,
                new TerrainPatchCommand(Guid.NewGuid(), 0, [], [], [], []), default)).Status);
        Assert.Equal(TerrainPatchStatus.Denied,
            (await plot.ApplyAsync(owner with { CharacterId = TerrainFixtures.OtherId }, address,
                TerrainFixtures.Patch1(), default)).Status);

        clock.Now = 1000;
        Assert.Equal(TerrainPatchStatus.Invalid,
            (await plot.ApplyAsync(owner, address,
                new TerrainPatchCommand(Guid.NewGuid(), 0, [], [], [], []), default)).Status);

        TestClock rollbackClock = new() { Now = 2000 };
        var rollbackPlot = new TerrainSandbox(Repository(db), -1, 2,
            TerrainFixtures.OwnerId, baseState, rollbackClock);
        TerrainRollbackCommand[] invalidRollbacks =
        [
            new(Guid.Empty, 1, 0),
            new(Guid.NewGuid(), 0, 0),
            new(Guid.NewGuid(), long.MaxValue, 0),
            new(Guid.NewGuid(), 2, -1),
            new(Guid.NewGuid(), 2, 2),
            new(Guid.NewGuid(), 2, 3)
        ];
        foreach (var command in invalidRollbacks)
            Assert.Equal(TerrainPatchStatus.Invalid,
                (await rollbackPlot.RollbackAsync(owner, rollbackPlot.Address, command, default)).Status);

        Assert.Equal(TerrainPatchStatus.Incompatible,
            (await rollbackPlot.RollbackAsync(owner, rollbackPlot.Address with { Z = 3 },
                new TerrainRollbackCommand(Guid.NewGuid(), 1, 0), default)).Status);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            rollbackPlot.ApplyAsync(owner, rollbackPlot.Address, TerrainFixtures.Patch1(), new(true)));
    }

    [Mongo]
    public async Task PatchRollbackRestartPreservesBaseHistoryAndChunks()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        using MongoClient mongo = Client();
        var db = mongo.GetDatabase("roh_terrain_restart_smoke");
        var repository = Repository(db);
        TerrainTileState baseState = TerrainFixtures.BaseState();
        ChunkActor owner = new(TerrainFixtures.OwnerId, TerrainFixtures.WorldId);
        var plot = new TerrainSandbox(repository, -1, 2, TerrainFixtures.OwnerId, baseState);
        ChunkAddress address = plot.Address;
        ChunkObject piece = new("52e09f52-b07d-4c11-91e2-5d0b66655919", "piece", 3, 1.5, 4);
        var chunks = TerrainFixtures.ChunkRepository(db);

        TerrainTileState first = TerrainFixtures.Apply(baseState, TerrainFixtures.Patch1());
        TerrainTileState second = TerrainFixtures.Apply(first, TerrainFixtures.Patch2());
        TerrainTileState third = TerrainFixtures.Apply(second, TerrainFixtures.Patch3());

        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            Assert.Null(await repository.LoadAsync(-1, 2, token));
            Assert.True(await chunks.TrySaveAsync(-1, 2, 0, [piece], token));

            AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch1(), token),
                TerrainFixtures.Mutation1, TerrainPatchStatus.Applied, 1);
            AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch2(), token),
                TerrainFixtures.Mutation2, TerrainPatchStatus.Applied, 2);
            AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch3(), token),
                TerrainFixtures.Mutation3, TerrainPatchStatus.Applied, 3);
            TerrainSnapshot? saved = await repository.LoadAsync(-1, 2, token);
            Assert.NotNull(saved);
            Assert.Equal(3, saved.Revision);
            Assert.Equal(TerrainStateCodec.Encode(third), TerrainStateCodec.Encode(saved.State));

            TerrainRollbackCommand rollback = new(TerrainFixtures.Rollback1, 3, 1);
            AssertReceipt(await plot.RollbackAsync(owner, address, rollback, token),
                TerrainFixtures.Rollback1, TerrainPatchStatus.Applied, 4);
            TerrainSnapshot? rolledBack = await repository.LoadAsync(-1, 2, token);
            Assert.Equal(4, rolledBack!.Revision);
            Assert.Equal(TerrainStateCodec.Encode(first), TerrainStateCodec.Encode(rolledBack.State));
            Assert.Equal(4, await RawCount(db, token));
            Assert.Equal(piece, Assert.Single((await chunks.LoadAsync(-1, 2, token))!.Objects));
        }
        else
        {
            TerrainSnapshot? restored = await repository.LoadAsync(-1, 2, token);
            Assert.NotNull(restored);
            Assert.Equal(4, restored.Revision);
            Assert.Equal(TerrainStateCodec.Encode(first), TerrainStateCodec.Encode(restored.State));
            Assert.Equal(4, await RawCount(db, token));

            var revision1 = await RawRevision(db, -1, 2, 1, token);
            var revision2 = await RawRevision(db, -1, 2, 2, token);
            var revision3 = await RawRevision(db, -1, 2, 3, token);
            var revision4 = await RawRevision(db, -1, 2, 4, token);
            Assert.NotNull(revision1);
            Assert.NotNull(revision2);
            Assert.NotNull(revision3);
            Assert.NotNull(revision4);
            Assert.Equal(StateHash(first), revision1["StateHash"].AsString);
            Assert.Equal(StateHash(second), revision2["StateHash"].AsString);
            Assert.Equal(StateHash(third), revision3["StateHash"].AsString);
            Assert.Equal(StateHash(first), revision4["StateHash"].AsString);
            Assert.Equal(TerrainStateCodec.Encode(first), revision1["State"].AsByteArray);

            ChunkSnapshot? chunk = await chunks.LoadAsync(-1, 2, token);
            Assert.NotNull(chunk);
            Assert.Equal(1, chunk.Revision);
            Assert.Equal(piece, Assert.Single(chunk.Objects));

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Repository(db, generatorVersion: 2).LoadAsync(-1, 2, token));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Repository(db, seed: 43).LoadAsync(-1, 2, token));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Repository(db, catalogVersion: 2).LoadAsync(-1, 2, token));
            Assert.Null(await Repository(db, baseVersion: 2).LoadAsync(-1, 2, token));

            Guid finalRollbackId = new("f8e5c6c0-1c4c-4d7e-9c5b-3f2110d09323");
            var rollbackPlot = new TerrainSandbox(Repository(db), -1, 2, TerrainFixtures.OwnerId,
                TerrainFixtures.BaseState());
            AssertReceipt(await rollbackPlot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(finalRollbackId, 4, 0), token),
                finalRollbackId, TerrainPatchStatus.Applied, 5);

            TerrainSnapshot? restoredBase = await repository.LoadAsync(-1, 2, token);
            Assert.Equal(5, restoredBase!.Revision);
            Assert.Equal(TerrainStateCodec.Encode(baseState),
                TerrainStateCodec.Encode(restoredBase.State));
            Assert.Equal(5, await RawCount(db, token));
            Assert.Equal(StateHash(first), (await RawRevision(db, -1, 2, 1, token))!["StateHash"].AsString);
            Assert.Equal(StateHash(second), (await RawRevision(db, -1, 2, 2, token))!["StateHash"].AsString);
            Assert.Equal(StateHash(third), (await RawRevision(db, -1, 2, 3, token))!["StateHash"].AsString);
            Assert.Equal(StateHash(first), (await RawRevision(db, -1, 2, 4, token))!["StateHash"].AsString);
            Assert.Equal(StateHash(baseState), (await RawRevision(db, -1, 2, 5, token))!["StateHash"].AsString);
            Assert.Equal(piece, Assert.Single((await chunks.LoadAsync(-1, 2, token))!.Objects));
            Assert.Equal(TerrainStateCodec.Encode(TerrainFixtures.BaseState()),
                TerrainStateCodec.Encode(baseState));
        }
    }

    [Mongo]
    public async Task PatchIdempotencyConflictsAndRollbacksAreDurable()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        using MongoClient mongo = Client();
        var db = mongo.GetDatabase($"roh_terrain_{Guid.NewGuid():N}");
        TestClock clock = new() { Now = 10_000 };
        TerrainTileState baseState = TerrainFixtures.BaseState();
        var repository = Repository(db);
        var plot = new TerrainSandbox(repository, -1, 2, TerrainFixtures.OwnerId, baseState, clock);
        ChunkActor owner = new(TerrainFixtures.OwnerId, TerrainFixtures.WorldId);
        ChunkAddress address = plot.Address;
        void NextTick() => clock.Now += 1000;

        TerrainTileState first = TerrainFixtures.Apply(baseState, TerrainFixtures.Patch1());
        TerrainTileState second = TerrainFixtures.Apply(first, TerrainFixtures.Patch2());
        TerrainTileState third = TerrainFixtures.Apply(second, TerrainFixtures.Patch3());

        NextTick();
        AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch1(), token),
            TerrainFixtures.Mutation1, TerrainPatchStatus.Applied, 1);
        AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch1(), token),
            TerrainFixtures.Mutation1, TerrainPatchStatus.Replayed, 1);
        var changed = new TerrainPatchCommand(TerrainFixtures.Mutation1, 0,
            [new TerrainHeightArea(0, 0, 1, 1, [0.7f])], [], [], []);
        AssertReceipt(await plot.ApplyAsync(owner, address, changed, token),
            TerrainFixtures.Mutation1, TerrainPatchStatus.MutationIdReused, 1);
        Assert.Equal(TerrainStateCodec.Encode(first),
            TerrainStateCodec.Encode((await repository.LoadAsync(-1, 2, token))!.State));
        Assert.Equal(1, await RawCount(db, token));

        NextTick();
        Guid staleMutation = Guid.NewGuid();
        AssertReceipt(await plot.ApplyAsync(owner, address,
                TerrainFixtures.Patch1(staleMutation, expected: 0), token),
            staleMutation, TerrainPatchStatus.Conflict, 1);
        Guid largeGapMutation = Guid.NewGuid();
        AssertReceipt(await plot.ApplyAsync(owner, address,
                TerrainFixtures.Patch1(largeGapMutation, expected: 2), token),
            largeGapMutation, TerrainPatchStatus.Conflict, 1);
        AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch2(), token),
            TerrainFixtures.Mutation2, TerrainPatchStatus.Applied, 2);
        AssertReceipt(await plot.ApplyAsync(owner, address, TerrainFixtures.Patch3(), token),
            TerrainFixtures.Mutation3, TerrainPatchStatus.Applied, 3);
        Assert.Equal(TerrainStateCodec.Encode(third),
            TerrainStateCodec.Encode((await repository.LoadAsync(-1, 2, token))!.State));

        TerrainRollbackCommand[] invalidRollbacks =
        [
            new(Guid.Empty, 3, 1),
            new(Guid.NewGuid(), 0, 0),
            new(Guid.NewGuid(), long.MaxValue, 0),
            new(Guid.NewGuid(), 3, -1),
            new(Guid.NewGuid(), 3, 3),
            new(Guid.NewGuid(), 3, 4)
        ];
        foreach (var command in invalidRollbacks)
        {
            NextTick();
            Assert.Equal(TerrainPatchStatus.Invalid,
                (await plot.RollbackAsync(owner, address, command, token)).Status);
        }

        NextTick();
        Guid staleRollback = Guid.NewGuid();
        AssertReceipt(await plot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(staleRollback, 2, 1), token),
            staleRollback, TerrainPatchStatus.Conflict, 3);

        TerrainRollbackCommand rollback = new(TerrainFixtures.Rollback1, 3, 1);
        AssertReceipt(await plot.RollbackAsync(owner, address, rollback, token),
            TerrainFixtures.Rollback1, TerrainPatchStatus.Applied, 4);
        var firstHash = StateHash(first);
        Assert.Equal(firstHash, StateHash((await repository.LoadAsync(-1, 2, token))!.State));
        Assert.Equal(4, await RawCount(db, token));
        Assert.Equal(firstHash, (await RawRevision(db, -1, 2, 1, token))!["StateHash"].AsString);
        Assert.Equal(StateHash(second), (await RawRevision(db, -1, 2, 2, token))!["StateHash"].AsString);
        Assert.Equal(StateHash(third), (await RawRevision(db, -1, 2, 3, token))!["StateHash"].AsString);
        Assert.Equal(firstHash, (await RawRevision(db, -1, 2, 4, token))!["StateHash"].AsString);

        NextTick();
        AssertReceipt(await plot.RollbackAsync(owner, address, rollback, token),
            TerrainFixtures.Rollback1, TerrainPatchStatus.Replayed, 4);
        AssertReceipt(await plot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(TerrainFixtures.Rollback1, 3, 2), token),
            TerrainFixtures.Rollback1, TerrainPatchStatus.MutationIdReused, 4);

        TerrainPatchCommand fourth = TerrainFixtures.Patch3(Guid.NewGuid(), expected: 4);
        TerrainTileState fourthState = TerrainFixtures.Apply(first, fourth);
        NextTick();
        AssertReceipt(await plot.ApplyAsync(owner, address, fourth, token),
            fourth.MutationId, TerrainPatchStatus.Applied, 5);
        Assert.Equal(TerrainStateCodec.Encode(fourthState),
            TerrainStateCodec.Encode((await repository.LoadAsync(-1, 2, token))!.State));

        NextTick();
        Guid rollbackTo4 = Guid.NewGuid();
        AssertReceipt(await plot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(rollbackTo4, 5, 4), token),
            rollbackTo4, TerrainPatchStatus.Applied, 6);
        Assert.Equal(TerrainStateCodec.Encode(first),
            TerrainStateCodec.Encode((await repository.LoadAsync(-1, 2, token))!.State));

        NextTick();
        Guid rollbackToBase = Guid.NewGuid();
        AssertReceipt(await plot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(rollbackToBase, 6, 0), token),
            rollbackToBase, TerrainPatchStatus.Applied, 7);
        TerrainSnapshot? final = await repository.LoadAsync(-1, 2, token);
        Assert.Equal(7, final!.Revision);
        Assert.Equal(TerrainStateCodec.Encode(TerrainFixtures.BaseState()),
            TerrainStateCodec.Encode(final.State));
        Assert.Equal(7, await RawCount(db, token));
        for (long revision = 1; revision <= 7; revision++)
            Assert.NotNull(await RawRevision(db, -1, 2, revision, token));
        Assert.Equal(firstHash, (await RawRevision(db, -1, 2, 1, token))!["StateHash"].AsString);
        Assert.Equal(StateHash(second), (await RawRevision(db, -1, 2, 2, token))!["StateHash"].AsString);
        Assert.Equal(StateHash(third), (await RawRevision(db, -1, 2, 3, token))!["StateHash"].AsString);

        Assert.Null(await Repository(db, baseVersion: 2).LoadAsync(-1, 2, token));
        var secondBase = new TerrainSandbox(Repository(db, baseVersion: 2), -1, 2,
            TerrainFixtures.OwnerId, baseState, clock);
        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await secondBase.ApplyAsync(owner, secondBase.Address, TerrainFixtures.Patch1(), token)).Status);
        Assert.Equal(7, (await repository.LoadAsync(-1, 2, token))!.Revision);
        Assert.Equal(1, (await Repository(db, baseVersion: 2)
            .LoadAsync(-1, 2, token))!.Revision);
        Assert.Equal(8, await RawCount(db, token));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Repository(db, seed: 7).LoadAsync(-1, 2, token));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Repository(db, catalogVersion: 2).LoadAsync(-1, 2, token));
    }

    [Mongo]
    public async Task MissingRollbackTargetAndCorruptedHistoryFailClosed()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        using MongoClient mongo = Client();
        var db = mongo.GetDatabase($"roh_terrain_{Guid.NewGuid():N}");
        TestClock clock = new() { Now = 10_000 };
        TerrainTileState baseState = TerrainFixtures.BaseState();
        var repository = Repository(db);
        var plot = new TerrainSandbox(repository, -1, 2, TerrainFixtures.OwnerId, baseState, clock);
        ChunkActor owner = new(TerrainFixtures.OwnerId, TerrainFixtures.WorldId);
        ChunkAddress address = plot.Address;
        void NextTick() => clock.Now += 1000;

        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await plot.ApplyAsync(owner, address, TerrainFixtures.Patch1(), token)).Status);
        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await plot.ApplyAsync(owner, address, TerrainFixtures.Patch2(), token)).Status);
        var collection = db.GetCollection<BsonDocument>("world_terrain");
        await collection.DeleteOneAsync(Builders<BsonDocument>.Filter.And(
            Builders<BsonDocument>.Filter.Eq("_id.WorldId", TerrainFixtures.WorldId),
            Builders<BsonDocument>.Filter.Eq("_id.BaseVersion", 1),
            Builders<BsonDocument>.Filter.Eq("_id.X", -1),
            Builders<BsonDocument>.Filter.Eq("_id.Z", 2),
            Builders<BsonDocument>.Filter.Eq("_id.Revision", 1L)), token);

        NextTick();
        Guid missingId = Guid.NewGuid();
        AssertReceipt(await plot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(missingId, 2, 1), token),
            missingId, TerrainPatchStatus.TargetNotFound, 2);
        Assert.Equal(1, await RawCount(db, token));
        Assert.Equal(StateHash(TerrainFixtures.Apply(
                TerrainFixtures.Apply(baseState, TerrainFixtures.Patch1()), TerrainFixtures.Patch2())),
            StateHash((await repository.LoadAsync(-1, 2, token))!.State));

        NextTick();
        Guid baseRollback = Guid.NewGuid();
        AssertReceipt(await plot.RollbackAsync(owner, address,
                new TerrainRollbackCommand(baseRollback, 2, 0), token),
            baseRollback, TerrainPatchStatus.Applied, 3);
        Assert.Equal(TerrainStateCodec.Encode(baseState),
            TerrainStateCodec.Encode((await repository.LoadAsync(-1, 2, token))!.State));
        Assert.Equal(2, await RawCount(db, token));

        var secondPlot = new TerrainSandbox(repository, 0, 0, TerrainFixtures.OwnerId, baseState, clock);
        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await secondPlot.ApplyAsync(owner, secondPlot.Address, TerrainFixtures.Patch1(), token)).Status);

        await collection.UpdateManyAsync(FilterDefinition<BsonDocument>.Empty,
            Builders<BsonDocument>.Update.Set("StateHash", new string('0', 64)),
            cancellationToken: token);
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.LoadAsync(-1, 2, token));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.LoadAsync(0, 0, token));
    }

    [Mongo]
    public async Task ConcurrentPatchesAppendOneWinnerAndReplayDuplicateMutations()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;
        using MongoClient mongo = Client();
        var db = mongo.GetDatabase($"roh_terrain_{Guid.NewGuid():N}");
        TestClock clock = new() { Now = 10_000 };
        TerrainTileState baseState = TerrainFixtures.BaseState();
        var repository = Repository(db);
        ChunkActor owner = new(TerrainFixtures.OwnerId, TerrainFixtures.WorldId);
        void NextTick() => clock.Now += 1000;

        var plot = new TerrainSandbox(repository, -1, 2, TerrainFixtures.OwnerId, baseState, clock);
        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await plot.ApplyAsync(owner, plot.Address, TerrainFixtures.Patch1(), token)).Status);
        TerrainTileState first = TerrainFixtures.Apply(baseState, TerrainFixtures.Patch1());
        TerrainPatchCommand patch2 = TerrainFixtures.Patch2(Guid.NewGuid(), expected: 1);
        TerrainPatchCommand patch3 = TerrainFixtures.Patch3(Guid.NewGuid(), expected: 1);

        NextTick();
        var race = await Task.WhenAll(
            plot.ApplyAsync(owner, plot.Address, patch2, token),
            plot.ApplyAsync(owner, plot.Address, patch3, token));
        var applied = Assert.Single(race, receipt => receipt.Status == TerrainPatchStatus.Applied);
        var conflict = Assert.Single(race, receipt => receipt.Status == TerrainPatchStatus.Conflict);
        Assert.Equal(2, applied.Revision);
        Assert.Equal(2, conflict.Revision);
        TerrainPatchCommand winning = applied.MutationId == patch2.MutationId ? patch2 : patch3;
        Assert.Equal(TerrainStateCodec.Encode(TerrainFixtures.Apply(first, winning)),
            TerrainStateCodec.Encode((await repository.LoadAsync(-1, 2, token))!.State));
        Assert.Equal(2, await RawCount(db, token));

        var duplicatePlot = new TerrainSandbox(repository, 1, 0, TerrainFixtures.OwnerId, baseState, clock);
        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await duplicatePlot.ApplyAsync(owner, duplicatePlot.Address, TerrainFixtures.Patch1(), token)).Status);
        TerrainPatchCommand duplicate = TerrainFixtures.Patch2(TerrainFixtures.Mutation2, expected: 1);
        NextTick();
        var duplicateRace = await Task.WhenAll(
            duplicatePlot.ApplyAsync(owner, duplicatePlot.Address, duplicate, token),
            duplicatePlot.ApplyAsync(owner, duplicatePlot.Address, duplicate, token));
        Assert.Single(duplicateRace, receipt => receipt.Status == TerrainPatchStatus.Applied);
        Assert.Single(duplicateRace, receipt => receipt.Status == TerrainPatchStatus.Replayed);
        Assert.All(duplicateRace, receipt => Assert.Equal(2, receipt.Revision));
        Assert.Equal(TerrainStateCodec.Encode(TerrainFixtures.Apply(first, duplicate)),
            TerrainStateCodec.Encode((await repository.LoadAsync(1, 0, token))!.State));
        Assert.Equal(4, await RawCount(db, token));

        var reusedPlot = new TerrainSandbox(repository, 2, 0, TerrainFixtures.OwnerId, baseState, clock);
        NextTick();
        Assert.Equal(TerrainPatchStatus.Applied,
            (await reusedPlot.ApplyAsync(owner, reusedPlot.Address, TerrainFixtures.Patch1(), token)).Status);
        Guid sharedId = Guid.NewGuid();
        TerrainPatchCommand reuseA = TerrainFixtures.Patch2(sharedId, expected: 1);
        TerrainPatchCommand reuseB = TerrainFixtures.Patch3(sharedId, expected: 1);
        NextTick();
        var reuseRace = await Task.WhenAll(
            reusedPlot.ApplyAsync(owner, reusedPlot.Address, reuseA, token),
            reusedPlot.ApplyAsync(owner, reusedPlot.Address, reuseB, token));
        Assert.Single(reuseRace, receipt => receipt.Status == TerrainPatchStatus.Applied);
        Assert.Single(reuseRace, receipt => receipt.Status == TerrainPatchStatus.MutationIdReused);
        Assert.All(reuseRace, receipt => Assert.Equal(2, receipt.Revision));
        TerrainTileState reusedState = (await repository.LoadAsync(2, 0, token))!.State;
        byte[] persisted = TerrainStateCodec.Encode(reusedState);
        Assert.True(persisted.SequenceEqual(
                TerrainStateCodec.Encode(TerrainFixtures.Apply(first, reuseA))) ||
            persisted.SequenceEqual(TerrainStateCodec.Encode(TerrainFixtures.Apply(first, reuseB))));

        NextTick();
        var replayA = await reusedPlot.ApplyAsync(owner, reusedPlot.Address, reuseA, token);
        var replayB = await reusedPlot.ApplyAsync(owner, reusedPlot.Address, reuseB, token);
        Assert.Equal(2, replayA.Revision);
        Assert.Equal(2, replayB.Revision);
        Assert.Contains(replayA.Status,
            new[] { TerrainPatchStatus.Replayed, TerrainPatchStatus.MutationIdReused });
        Assert.NotEqual(replayA.Status, replayB.Status);
        Assert.Equal(6, await RawCount(db, token));
    }
}
