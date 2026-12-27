using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

using ROH.StandardModels.World;

namespace ROH.Service.World.State;

public sealed record TerrainSnapshot(long Revision, TerrainTileState State);

internal sealed record TerrainRevision(long Revision, TerrainTileState State, string MutationId,
    string CharacterId, string Kind, long ExpectedRevision, long? TargetRevision, string InputHash,
    int X, int Z, string? PlanId, int? PlanStepIndex);

// Append-only terrain revisions. Each document holds the complete encoded tile for
// one global revision; rollback appends a new revision instead of deleting history.
public sealed class TerrainRepository
{
    private const int Schema = 1;
    private const string PatchKind = "patch";
    private const string RollbackKind = "rollback";

    private sealed record RevisionKey(string WorldId, int BaseVersion, int X, int Z, long Revision);

    private sealed record Document(RevisionKey Id, int Schema, int GeneratorVersion, int Seed,
        int ChunkSizeMeters, int CatalogVersion, string MutationId, string CharacterId, string Kind,
        long ExpectedRevision, long? TargetRevision, string InputHash, string StateHash, byte[] State)
    {
        [BsonIgnoreIfNull]
        public string? PlanId { get; init; }
        [BsonIgnoreIfNull]
        public int? PlanStepIndex { get; init; }
        [BsonIgnoreIfNull]
        public DateTime? CreatedUtc { get; init; }
    }

    private readonly IMongoCollection<Document> _terrain;
    private readonly WorldManifest _world;
    private readonly Lock _gate = new();
    private Task? _indexes;

    internal WorldManifest World => _world;

    public TerrainRepository(IMongoDatabase database, WorldManifest world)
    {
        if (database == null)
            throw new ArgumentNullException(nameof(database));
        if (world == null)
            throw new ArgumentNullException(nameof(world));

        _terrain = database.GetCollection<Document>("world_terrain").WithWriteConcern(WriteConcern.WMajority);
        _world = world;
    }

    public async Task<TerrainSnapshot?> LoadAsync(int x, int z, CancellationToken token)
    {
        TerrainRevision? revision = await LoadLatestAsync(x, z, token).ConfigureAwait(false);
        return revision is null ? null : new TerrainSnapshot(revision.Revision, revision.State);
    }

    internal async Task<TerrainRevision?> LoadLatestAsync(int x, int z, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var document = await _terrain.Find(ChunkFilter(x, z))
            .SortByDescending(d => d.Id.Revision)
            .FirstOrDefaultAsync(token).ConfigureAwait(false);
        return document is null ? null : Restore(document);
    }

    internal async Task<TerrainRevision?> LoadRevisionAsync(int x, int z, long revision,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (revision <= 0)
            return null;
        var filter = Builders<Document>.Filter.And(ChunkFilter(x, z),
            Builders<Document>.Filter.Eq(d => d.Id.Revision, revision));
        var document = await _terrain.Find(filter).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return document is null ? null : Restore(document);
    }

    internal async Task<TerrainRevision?> FindMutationAsync(int x, int z, Guid mutationId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (mutationId == Guid.Empty)
            throw new ArgumentException("Mutation ID is required.", nameof(mutationId));
        var filter = Builders<Document>.Filter.And(ChunkFilter(x, z),
            Builders<Document>.Filter.Eq(d => d.MutationId, mutationId.ToString("D")));
        var document = await _terrain.Find(filter).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return document is null ? null : Restore(document);
    }

    internal async Task<IReadOnlyList<TerrainRevision>> ListPlanMutationsAsync(int x, int z,
        Guid architectId, string planId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (architectId == Guid.Empty)
            throw new ArgumentException("Architect ID is required.", nameof(architectId));
        if (string.IsNullOrWhiteSpace(planId) || planId.Length > 64)
            throw new ArgumentException("Plan ID is required.", nameof(planId));

        var filter = Builders<Document>.Filter.And(ChunkFilter(x, z),
            Builders<Document>.Filter.Eq(d => d.CharacterId, architectId.ToString("D")),
            Builders<Document>.Filter.Eq(d => d.Kind, PatchKind),
            Builders<Document>.Filter.Eq(d => d.PlanId, planId));
        var documents = await _terrain.Find(filter)
            .SortBy(d => d.Id.Revision)
            .ToListAsync(token).ConfigureAwait(false);
        return documents.Select(Restore).ToArray();
    }

    internal async Task<bool> TryAppendAsync(int x, int z, long expectedRevision, Guid mutationId,
        Guid characterId, bool rollback, long? targetRevision, string inputHash, TerrainTileState state,
        DateTime createdUtc, CancellationToken token, string? planId = null, int? planStepIndex = null)
    {
        token.ThrowIfCancellationRequested();
        if (expectedRevision < 0 || expectedRevision == long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        if (mutationId == Guid.Empty)
            throw new ArgumentException("Mutation ID is required.", nameof(mutationId));
        if (characterId == Guid.Empty)
            throw new ArgumentException("Character ID is required.", nameof(characterId));
        if (state == null)
            throw new ArgumentNullException(nameof(state));
        if (rollback)
        {
            if (targetRevision is not long target || target < 0 || target >= expectedRevision)
                throw new ArgumentOutOfRangeException(nameof(targetRevision));
        }
        else
        {
            if (targetRevision.HasValue)
                throw new ArgumentException("Patch commands cannot carry a rollback target.", nameof(targetRevision));
            if (!IsHash(inputHash))
                throw new ArgumentException("Invalid command hash.", nameof(inputHash));
        }
        if (planId is not null)
        {
            if (rollback)
                throw new ArgumentException("Rollback commands cannot carry plan metadata.", nameof(planId));
            if (string.IsNullOrWhiteSpace(planId) || planId.Length > 64)
                throw new ArgumentException("Invalid plan ID.", nameof(planId));
            if (planStepIndex is not >= 0)
                throw new ArgumentOutOfRangeException(nameof(planStepIndex));
        }
        else if (planStepIndex is not null)
        {
            throw new ArgumentException("Plan step index requires a plan ID.", nameof(planStepIndex));
        }

        await EnsureIndexesAsync(token).ConfigureAwait(false);
        byte[] payload = TerrainStateCodec.Encode(state);
        var key = new RevisionKey(_world.WorldId, _world.BaseVersion, x, z, expectedRevision + 1);
        Document document = new(key, Schema, _world.GeneratorVersion, _world.Seed, _world.ChunkSizeMeters,
            _world.CatalogVersion, mutationId.ToString("D"), characterId.ToString("D"),
            rollback ? RollbackKind : PatchKind, expectedRevision, targetRevision,
            rollback ? string.Empty : inputHash, TerrainStateCodec.Hash(payload), payload)
        {
            PlanId = planId,
            PlanStepIndex = planStepIndex,
            CreatedUtc = createdUtc
        };
        try
        {
            await _terrain.InsertOneAsync(document, cancellationToken: token).ConfigureAwait(false);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    private async Task EnsureIndexesAsync(CancellationToken token)
    {
        Task task;
        lock (_gate)
        {
            if (_indexes is null || _indexes.IsFaulted || _indexes.IsCanceled)
                _indexes = CreateIndexesAsync();
            task = _indexes;
        }
        await task.WaitAsync(token).ConfigureAwait(false);
    }

    private async Task CreateIndexesAsync()
    {
        var keys = Builders<Document>.IndexKeys
            .Ascending(d => d.Id.WorldId)
            .Ascending(d => d.Id.BaseVersion)
            .Ascending(d => d.Id.X)
            .Ascending(d => d.Id.Z)
            .Ascending(d => d.MutationId);
        var model = new CreateIndexModel<Document>(keys, new CreateIndexOptions
        {
            Unique = true,
            Name = "terrain_mutation"
        });
        await _terrain.Indexes.CreateOneAsync(model).ConfigureAwait(false);
    }

    private FilterDefinition<Document> ChunkFilter(int x, int z)
    {
        var filter = Builders<Document>.Filter;
        return filter.And(
            filter.Eq(d => d.Id.WorldId, _world.WorldId),
            filter.Eq(d => d.Id.BaseVersion, _world.BaseVersion),
            filter.Eq(d => d.Id.X, x),
            filter.Eq(d => d.Id.Z, z));
    }

    private TerrainRevision Restore(Document document)
    {
        if (document.Schema != Schema || document.GeneratorVersion != _world.GeneratorVersion ||
            document.Seed != _world.Seed || document.ChunkSizeMeters != _world.ChunkSizeMeters ||
            document.CatalogVersion != _world.CatalogVersion || document.Id.Revision <= 0 ||
            document.Id.WorldId != _world.WorldId || document.Id.BaseVersion != _world.BaseVersion)
            throw new InvalidDataException("Incompatible terrain. Migration is required.");

        if (!IsGuid(document.MutationId) || !IsGuid(document.CharacterId) ||
            document.ExpectedRevision < 0 || document.ExpectedRevision == long.MaxValue ||
            document.Id.Revision != document.ExpectedRevision + 1)
            throw new InvalidDataException("Invalid terrain mutation receipt.");

        if (document.Kind == PatchKind)
        {
            if (document.TargetRevision.HasValue || !IsHash(document.InputHash))
                throw new InvalidDataException("Invalid terrain patch receipt.");
            if ((document.PlanId is null) != (document.PlanStepIndex is null))
                throw new InvalidDataException("Incomplete terrain plan metadata.");
            if (document.PlanId is not null &&
                (string.IsNullOrWhiteSpace(document.PlanId) || document.PlanId.Length > 64 ||
                 document.PlanStepIndex is not >= 0))
                throw new InvalidDataException("Invalid terrain plan metadata.");
        }
        else if (document.Kind == RollbackKind)
        {
            if (document.TargetRevision is not long target || target < 0 ||
                target >= document.ExpectedRevision || document.InputHash.Length != 0)
                throw new InvalidDataException("Invalid terrain rollback receipt.");
            if (document.PlanId is not null || document.PlanStepIndex is not null)
                throw new InvalidDataException("Rollback receipt cannot carry plan metadata.");
        }
        else
        {
            throw new InvalidDataException("Invalid terrain mutation kind.");
        }

        if (document.State == null || document.State.Length < TerrainPatchSpec.HeaderBytes ||
            document.State.Length > TerrainPatchSpec.MaxStateBytes ||
            !IsHash(document.StateHash) || TerrainStateCodec.Hash(document.State) != document.StateHash)
            throw new InvalidDataException("Terrain state hash mismatch.");

        TerrainTileState state = TerrainStateCodec.Decode(document.State);
        return new TerrainRevision(document.Id.Revision, state, document.MutationId, document.CharacterId,
            document.Kind, document.ExpectedRevision, document.TargetRevision, document.InputHash,
            document.Id.X, document.Id.Z, document.PlanId, document.PlanStepIndex);
    }

    private static bool IsGuid(string? value) =>
        Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && value == id.ToString("D");

    private static bool IsHash(string? value)
    {
        if (value == null || value.Length != 64)
            return false;
        foreach (char c in value)
            if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                return false;
        return true;
    }
}
