using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

using ROH.StandardModels.World;

namespace ROH.Service.World.State;

// Only server-authored, axis-aligned objects wholly contained in one chunk.
public sealed record ChunkObject(string ObjectId, string PrefabId, double LocalX, double Y, double LocalZ) : IChunkObject;

internal sealed record Placement(string MutationId, string CharacterId, long Revision, string ObjectId, DateTime CreatedUtc);

public sealed record ChunkSnapshot(long Revision, IReadOnlyList<ChunkObject> Objects)
{
    internal IReadOnlyList<Placement> Placements { get; init; } = [];
}

public sealed class ChunkRepository
{
    private const int SnapshotSchema = 1;
    private const int PlacementSchema = 2;

    private sealed record ChunkKey(string WorldId, int BaseVersion, int X, int Z);
    private sealed record Document(ChunkKey Id, int Schema, int GeneratorVersion, int Seed,
        int ChunkSizeMeters, int CatalogVersion, long Revision, ChunkObject[] Objects)
    {
        [BsonIgnoreIfNull]
        public Placement[]? Placements { get; init; }
    }

    private readonly IMongoCollection<Document> _chunks;
    private readonly WorldManifest _world;
    private readonly PrefabCatalog _catalog;

    internal WorldManifest World => _world;
    internal PrefabCatalog Catalog => _catalog;

    public ChunkRepository(IMongoDatabase database, WorldManifest world, PrefabCatalog catalog)
    {
        if (catalog.Version != world.CatalogVersion)
            throw new ArgumentException("Unexpected catalog version.", nameof(catalog));

        _chunks = database.GetCollection<Document>("world_chunks").WithWriteConcern(WriteConcern.WMajority);
        _world = world;
        _catalog = catalog;
    }

    public async Task<ChunkSnapshot?> LoadAsync(int x, int z, CancellationToken token)
    {
        var key = new ChunkKey(_world.WorldId, _world.BaseVersion, x, z);
        var document = await _chunks.Find(d => d.Id == key).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (document is null)
            return null;
        if (document.Schema is not (SnapshotSchema or PlacementSchema) || document.GeneratorVersion != _world.GeneratorVersion ||
            document.Seed != _world.Seed || document.ChunkSizeMeters != _world.ChunkSizeMeters ||
            document.CatalogVersion != _world.CatalogVersion || document.Revision <= 0)
            throw new InvalidDataException("Incompatible chunk. Migration is required.");

        Validate(document.Objects);
        ValidateHistory(document);
        return new ChunkSnapshot(document.Revision, Array.AsReadOnly(document.Objects))
        {
            Placements = Array.AsReadOnly(document.Placements ?? [])
        };
    }

    // Import snapshots only. Once a placement is recorded, replacing the history is forbidden.
    public async Task<bool> TrySaveAsync(int x, int z, long expectedRevision,
        IReadOnlyCollection<ChunkObject> objects, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expectedRevision < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        if (objects.Count > WorldManifest.MaxChunkObjects)
            throw new ArgumentOutOfRangeException(nameof(objects));
        var copy = objects.ToArray();
        Validate(copy);
        var key = new ChunkKey(_world.WorldId, _world.BaseVersion, x, z);
        Document next = new(key, SnapshotSchema, _world.GeneratorVersion, _world.Seed, _world.ChunkSizeMeters,
            _world.CatalogVersion, checked(expectedRevision + 1), copy);
        if (expectedRevision == 0)
            return await TryInsertAsync(next, token).ConfigureAwait(false);

        var result = await _chunks.ReplaceOneAsync(d => d.Id == key && d.Revision == expectedRevision &&
            d.Schema == next.Schema && d.GeneratorVersion == next.GeneratorVersion && d.Seed == next.Seed &&
            d.ChunkSizeMeters == next.ChunkSizeMeters && d.CatalogVersion == next.CatalogVersion,
            next, cancellationToken: token).ConfigureAwait(false);
        return result.MatchedCount == 1;
    }

    // The caller validates occupancy against expectedRevision. One conditional document write
    // publishes the object, its receipt and the new revision together, even on standalone Mongo.
    internal async Task<bool> TryAppendAsync(int x, int z, long expectedRevision, ChunkObject item,
        Placement receipt, CancellationToken token)
    {
        var key = new ChunkKey(_world.WorldId, _world.BaseVersion, x, z);
        if (expectedRevision == 0)
        {
            Document first = new(key, PlacementSchema, _world.GeneratorVersion, _world.Seed, _world.ChunkSizeMeters,
                _world.CatalogVersion, 1, [item]) { Placements = [receipt] };
            return await TryInsertAsync(first, token).ConfigureAwait(false);
        }

        var update = Builders<Document>.Update.Set(d => d.Schema, PlacementSchema)
            .Inc(d => d.Revision, 1L)
            .Push(d => d.Objects, item)
            .Push(d => d.Placements!, receipt);
        var result = await _chunks.UpdateOneAsync(d => d.Id == key && d.Revision == expectedRevision &&
            (d.Schema == SnapshotSchema || d.Schema == PlacementSchema) &&
            d.GeneratorVersion == _world.GeneratorVersion && d.Seed == _world.Seed &&
            d.ChunkSizeMeters == _world.ChunkSizeMeters && d.CatalogVersion == _world.CatalogVersion,
            update, cancellationToken: token).ConfigureAwait(false);
        return result.MatchedCount == 1;
    }

    private async Task<bool> TryInsertAsync(Document document, CancellationToken token)
    {
        try
        {
            await _chunks.InsertOneAsync(document, cancellationToken: token).ConfigureAwait(false);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    // Each placement appends exactly one object after any imported snapshot prefix.
    private static void ValidateHistory(Document document)
    {
        if (document.Schema == SnapshotSchema && document.Placements is null)
            return;
        if (document.Schema != PlacementSchema || document.Placements is not { Length: > 0 } history ||
            history.Length > document.Objects.Length || history.Length > document.Revision)
            throw new InvalidDataException("Incompatible placement history.");

        HashSet<string> ids = new(StringComparer.Ordinal);
        for (int i = 0; i < history.Length; i++)
        {
            var entry = history[i];
            if (entry is null || entry.Revision != document.Revision - history.Length + i + 1 ||
                entry.ObjectId != document.Objects[document.Objects.Length - history.Length + i].ObjectId ||
                !Guid.TryParseExact(entry.MutationId, "D", out var id) || id == Guid.Empty ||
                entry.MutationId != id.ToString("D") || !ids.Add(entry.MutationId) ||
                !Guid.TryParseExact(entry.CharacterId, "D", out var actor) || actor == Guid.Empty)
                throw new InvalidDataException("Invalid placement receipt.");
        }
    }

    private void Validate(ChunkObject[] objects)
    {
        if (objects.Length > WorldManifest.MaxChunkObjects)
            throw new InvalidDataException("Too many objects in chunk.");

        HashSet<Guid> ids = [];
        foreach (var item in objects)
        {
            if (item is null || !Guid.TryParseExact(item.ObjectId, "D", out var id) || id == Guid.Empty || !ids.Add(id))
                throw new InvalidDataException("Missing or duplicate object ID.");

            var prefab = _catalog.Resolve(_world, item.PrefabId);
            if (!double.IsFinite(item.Y) || !prefab.FitsInChunk(_world, item.LocalX, item.LocalZ))
                throw new InvalidDataException("Object must fit within a single chunk.");
        }
    }
}
