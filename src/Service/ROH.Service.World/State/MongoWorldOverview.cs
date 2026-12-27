using MongoDB.Bson;
using MongoDB.Driver;

namespace ROH.Service.World.State;

public sealed record WorldScope(string WorldId, int BaseVersion);

public sealed record WorldSummary(WorldScope Scope, long Chunks, long TerrainRevisions, long Claims,
    long Structures, long Settlements);

/// <summary>Read-only inventory of persisted world data. No snapshots or terrain blobs leave MongoDB.</summary>
public sealed class MongoWorldOverview(IMongoDatabase database)
{
    public const int Limit = 100;

    public async Task<IReadOnlyList<WorldSummary>> ListAsync(CancellationToken token)
    {
        var chunks = await CountsAsync("world_chunks", "_id.", token);
        var terrain = await CountsAsync("world_terrain", "_id.", token);
        var claims = await CountsAsync("world_claims", "", token);
        var structures = await CountsAsync("world_structures", "", token, new BsonDocument("IsRemoved", false));
        var settlements = await CountsAsync("world_settlements", "", token);

        // The first N of the sorted union are contained in the first N of each source.
        return chunks.Keys.Union(terrain.Keys).Union(claims.Keys).Union(structures.Keys).Union(settlements.Keys)
            .OrderBy(k => k.WorldId, StringComparer.Ordinal).ThenByDescending(k => k.BaseVersion)
            .Take(Limit + 1)
            .Select(k => new WorldSummary(k, chunks.GetValueOrDefault(k), terrain.GetValueOrDefault(k),
                claims.GetValueOrDefault(k), structures.GetValueOrDefault(k), settlements.GetValueOrDefault(k)))
            .ToArray();
    }

    private async Task<Dictionary<WorldScope, long>> CountsAsync(string collection, string prefix,
        CancellationToken token, BsonDocument? filter = null)
    {
        var key = new BsonDocument { { "world", "$" + prefix + "WorldId" }, { "version", "$" + prefix + "BaseVersion" } };
        var rows = await database.GetCollection<BsonDocument>(collection)
            .Aggregate(new AggregateOptions { MaxTime = TimeSpan.FromSeconds(5) })
            .Match(filter ?? new BsonDocument())
            .Group(new BsonDocument { { "_id", key }, { "count", new BsonDocument("$sum", 1) } })
            .Sort(new BsonDocument { { "_id.world", 1 }, { "_id.version", -1 } })
            .Limit(Limit + 1)
            .ToListAsync(token).ConfigureAwait(false);
        return rows.ToDictionary(row => new WorldScope(row["_id"]["world"].AsString, row["_id"]["version"].AsInt32),
            row => row["count"].ToInt64());
    }
}
