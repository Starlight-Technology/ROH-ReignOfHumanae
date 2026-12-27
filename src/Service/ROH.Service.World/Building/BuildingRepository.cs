using MongoDB.Driver;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Service.World.Building;

public sealed record BuildingAuditEntry(
    string Id,
    string WorldId,
    int BaseVersion,
    string MutationId,
    string CommandFingerprint,
    Guid ActorId,
    BuildingActorRole ActorRole,
    BuildingCommandType CommandType,
    string StructureId,
    long Revision,
    BuildingStatus Status,
    string Reason,
    DateTime CreatedUtc);

public sealed record ResourceWallet(
    string Id,
    Guid OwnerId,
    string WorldId,
    Dictionary<string, long> Balances,
    long Revision);

public interface IBuildingStore
{
    Task SaveClaimAsync(LandClaim claim, CancellationToken token);
    Task<LandClaim?> GetClaimAtAsync(string worldId, int baseVersion, double worldX, double worldZ, CancellationToken token);
    Task<LandClaim?> GetClaimByIdAsync(string claimId, CancellationToken token);
    Task<IReadOnlyList<LandClaim>> ListClaimsAsync(string worldId, int baseVersion, CancellationToken token);

    Task SetBalanceAsync(Guid ownerId, string worldId, string resourceId, long amount, CancellationToken token);
    Task<long> GetBalanceAsync(Guid ownerId, string worldId, string resourceId, CancellationToken token);
    Task<bool> TryDebitResourcesAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> cost, CancellationToken token);
    Task CreditResourcesAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> refund, CancellationToken token);
    Task CreditResourcesOnceAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> amounts, string operationId, CancellationToken token);

    Task<long> GetChunkRevisionAsync(string worldId, int baseVersion, int chunkX, int chunkZ, CancellationToken token);
    Task<IReadOnlyList<PlacedStructure>> ListChunkStructuresAsync(string worldId, int baseVersion, int chunkX, int chunkZ, bool includeRemoved, CancellationToken token);
    Task<IReadOnlyList<PlacedStructure>> ListClaimStructuresAsync(string claimId, bool includeRemoved, CancellationToken token);
    Task<IReadOnlyList<string>> ListPlanStructureIdsAsync(string worldId, int baseVersion,
        Guid architectId, string planId, int limit, CancellationToken token);
    Task<PlacedStructure?> GetStructureAsync(string structureId, CancellationToken token);
    Task<bool> TryUpsertStructureAsync(PlacedStructure structure, long expectedRevision, CancellationToken token);

    Task<BuildingAuditEntry?> FindReceiptAsync(string worldId, int baseVersion, string mutationId, CancellationToken token);
    Task<bool> TryRecordReceiptAsync(BuildingAuditEntry entry, CancellationToken token);
    Task<IReadOnlyList<BuildingAuditEntry>> ListAuditAsync(string worldId, int baseVersion, int limit, CancellationToken token);
}

public sealed class MongoBuildingStore : IBuildingStore, ITransactionalStore<IBuildingStore>
{
    private sealed record ClaimDocument(
        string Id,
        string WorldId,
        int BaseVersion,
        string OwnerId,
        BuildingActorRole OwnerRole,
        double MinX,
        double MinZ,
        double MaxX,
        double MaxZ,
        bool IsProtected,
        int MaxStructures,
        string[] AllowedBuilders);

    private sealed record StructureDocument(
        string Id,
        string WorldId,
        int BaseVersion,
        string ClaimId,
        string PrefabId,
        string OwnerId,
        BuildingActorRole OwnerRole,
        int ChunkX,
        int ChunkZ,
        double LocalX,
        double Y,
        double LocalZ,
        float RotationDegrees,
        int Health,
        int MaxHealth,
        int Tier,
        long Revision,
        bool IsRemoved,
        DateTime UpdatedUtc)
    {
        public ArchitectPlacement? ArchitectPlacement { get; init; }
    }

    private sealed record ChunkHeadDocument(string Id, string WorldId, int BaseVersion, int ChunkX, int ChunkZ, long Revision);

    private sealed record WalletDocument(
        string Id,
        string OwnerId,
        string WorldId,
        Dictionary<string, long> Balances,
        long Revision,
        string[] AppliedOperations);

    private sealed record ReceiptDocument(
        string Id,
        string WorldId,
        int BaseVersion,
        string MutationId,
        string CommandFingerprint,
        string ActorId,
        BuildingActorRole ActorRole,
        BuildingCommandType CommandType,
        string StructureId,
        long Revision,
        BuildingStatus Status,
        string Reason,
        DateTime CreatedUtc);

    private readonly MongoWorldCollection<ClaimDocument> _claims;
    private readonly MongoWorldCollection<StructureDocument> _structures;
    private readonly MongoWorldCollection<ChunkHeadDocument> _heads;
    private readonly MongoWorldCollection<WalletDocument> _wallets;
    private readonly MongoWorldCollection<ReceiptDocument> _receipts;

    private readonly IMongoDatabase _database;
    private readonly bool _inTransaction;
    public bool UseTransactions { get; }

    public MongoBuildingStore(IMongoDatabase database) : this(database, useTransactions: false) { }

    public MongoBuildingStore(IMongoDatabase database, bool useTransactions)
        : this(database, null) => UseTransactions = useTransactions;

    internal MongoBuildingStore(IMongoDatabase database, IClientSessionHandle? session)
    {
        _database = database;
        _inTransaction = session is not null;
        _claims = new(database.GetCollection<ClaimDocument>("world_claims").WithWriteConcern(WriteConcern.WMajority), session);
        _structures = new(database.GetCollection<StructureDocument>("world_structures").WithWriteConcern(WriteConcern.WMajority), session);
        _heads = new(database.GetCollection<ChunkHeadDocument>("world_build_heads").WithWriteConcern(WriteConcern.WMajority), session);
        _wallets = new(database.GetCollection<WalletDocument>("world_wallets").WithWriteConcern(WriteConcern.WMajority), session);
        _receipts = new(database.GetCollection<ReceiptDocument>("world_build_receipts").WithWriteConcern(WriteConcern.WMajority), session);
    }

    Task<TResult> ITransactionalStore<IBuildingStore>.RunAsync<TResult>(
        Func<IBuildingStore, CancellationToken, Task<TResult>> operation, CancellationToken token) =>
        MongoWorldTransaction.RunAsync(_database.Client,
            (session, ct) => operation(new MongoBuildingStore(_database, session), ct), token);

    private static string WalletId(string worldId, Guid ownerId) => $"{worldId}:{ownerId:D}";
    private static string HeadId(string worldId, int baseVersion, int cx, int cz) => $"{worldId}:{baseVersion}:{cx}:{cz}";
    private static string ReceiptId(string worldId, int baseVersion, string mutationId) => $"{worldId}:{baseVersion}:{mutationId}";

    public async Task SaveClaimAsync(LandClaim claim, CancellationToken token)
    {
        var doc = new ClaimDocument(claim.ClaimId, claim.WorldId, claim.BaseVersion, claim.OwnerId.ToString("D"),
            claim.OwnerRole, claim.MinX, claim.MinZ, claim.MaxX, claim.MaxZ,
            claim.IsProtected, claim.MaxStructures, claim.AllowedBuilders);
        await _claims.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<LandClaim?> GetClaimAtAsync(string worldId, int baseVersion, double worldX, double worldZ, CancellationToken token)
    {
        var docs = await _claims.Find(d => d.WorldId == worldId && d.BaseVersion == baseVersion &&
            d.MinX <= worldX && d.MaxX >= worldX && d.MinZ <= worldZ && d.MaxZ >= worldZ)
            .ToListAsync(token).ConfigureAwait(false);
        // Prefer player-protected claims if claims ever overlap defensively.
        var chosen = docs.OrderByDescending(d => d.OwnerRole == BuildingActorRole.Player)
            .ThenByDescending(d => d.IsProtected)
            .FirstOrDefault();
        return chosen is null ? null : MapClaim(chosen);
    }

    internal async Task<bool> OverlapsOtherClaimAsync(LandClaim claim, double x, double z,
        double halfWidth, double halfDepth, CancellationToken token) =>
        await _claims.Find(d => d.WorldId == claim.WorldId && d.BaseVersion == claim.BaseVersion &&
            d.Id != claim.ClaimId && d.MinX < x + halfWidth && d.MaxX > x - halfWidth &&
            d.MinZ < z + halfDepth && d.MaxZ > z - halfDepth)
            .Limit(1).FirstOrDefaultAsync(token).ConfigureAwait(false) is not null;

    public async Task<LandClaim?> GetClaimByIdAsync(string claimId, CancellationToken token)
    {
        var doc = await _claims.Find(d => d.Id == claimId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc is null ? null : MapClaim(doc);
    }

    public async Task<IReadOnlyList<LandClaim>> ListClaimsAsync(string worldId, int baseVersion, CancellationToken token)
    {
        var docs = await _claims.Find(d => d.WorldId == worldId && d.BaseVersion == baseVersion).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(MapClaim).ToArray();
    }

    public async Task SetBalanceAsync(Guid ownerId, string worldId, string resourceId, long amount, CancellationToken token)
    {
        string id = WalletId(worldId, ownerId);
        var doc = await _wallets.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (doc is null)
        {
            var balances = new Dictionary<string, long>(StringComparer.Ordinal) { [resourceId] = Math.Max(0, amount) };
            await _wallets.InsertOneAsync(new WalletDocument(id, ownerId.ToString("D"), worldId, balances, 1, []), cancellationToken: token).ConfigureAwait(false);
            return;
        }
        var update = Builders<WalletDocument>.Update
            .Set($"Balances.{resourceId}", Math.Max(0, amount))
            .Inc(d => d.Revision, 1L);
        await _wallets.UpdateOneAsync(d => d.Id == id, update, cancellationToken: token).ConfigureAwait(false);
    }

    public async Task<long> GetBalanceAsync(Guid ownerId, string worldId, string resourceId, CancellationToken token)
    {
        string id = WalletId(worldId, ownerId);
        var doc = await _wallets.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (doc is null) return 0;
        return doc.Balances.TryGetValue(resourceId, out long value) ? value : 0;
    }

    public async Task<bool> TryDebitResourcesAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> cost, CancellationToken token)
    {
        if (cost.Count == 0) return true;
        var grouped = cost.GroupBy(c => c.ResourceId, StringComparer.Ordinal)
            .Select(g => new ResourceAmount(g.Key, g.Sum(x => x.Amount)))
            .Where(g => g.Amount > 0)
            .ToArray();
        if (grouped.Length == 0) return true;

        string id = WalletId(worldId, ownerId);
        var filter = Builders<WalletDocument>.Filter.Eq(d => d.Id, id);
        var updateDefs = new List<UpdateDefinition<WalletDocument>>();
        foreach (var item in grouped)
        {
            filter &= Builders<WalletDocument>.Filter.Gte($"Balances.{item.ResourceId}", item.Amount);
            updateDefs.Add(Builders<WalletDocument>.Update.Inc($"Balances.{item.ResourceId}", -item.Amount));
        }
        updateDefs.Add(Builders<WalletDocument>.Update.Inc(d => d.Revision, 1L));
        var result = await _wallets.UpdateOneAsync(filter, Builders<WalletDocument>.Update.Combine(updateDefs), cancellationToken: token)
            .ConfigureAwait(false);
        return result.MatchedCount == 1;
    }

    public async Task CreditResourcesAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> refund, CancellationToken token)
    {
        var grouped = refund.GroupBy(c => c.ResourceId, StringComparer.Ordinal)
            .Select(g => new ResourceAmount(g.Key, g.Sum(x => x.Amount)))
            .Where(g => g.Amount > 0)
            .ToArray();
        if (grouped.Length == 0) return;

        string id = WalletId(worldId, ownerId);
        var existing = await _wallets.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (existing is null)
        {
            var balances = grouped.ToDictionary(g => g.ResourceId, g => g.Amount, StringComparer.Ordinal);
            try
            {
                await _wallets.InsertOneAsync(new WalletDocument(id, ownerId.ToString("D"), worldId, balances, 1, []), cancellationToken: token).ConfigureAwait(false);
                return;
            }
            catch (MongoWriteException ex) when (!_inTransaction && ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                // Fall through to atomic increment.
            }
        }
        var updates = grouped.Select(g => Builders<WalletDocument>.Update.Inc($"Balances.{g.ResourceId}", g.Amount)).ToList();
        updates.Add(Builders<WalletDocument>.Update.Inc(d => d.Revision, 1L));
        await _wallets.UpdateOneAsync(d => d.Id == id, Builders<WalletDocument>.Update.Combine(updates), cancellationToken: token).ConfigureAwait(false);
    }

    public async Task CreditResourcesOnceAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> amounts, string operationId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            throw new ArgumentException("Operation id is required.", nameof(operationId));

        var grouped = amounts.GroupBy(c => c.ResourceId, StringComparer.Ordinal)
            .Select(g => new ResourceAmount(g.Key, g.Sum(x => x.Amount)))
            .Where(g => g.Amount > 0)
            .ToArray();
        if (grouped.Length == 0) return;

        string id = WalletId(worldId, ownerId);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var filter = Builders<WalletDocument>.Filter.Eq(d => d.Id, id)
                & Builders<WalletDocument>.Filter.Not(
                    Builders<WalletDocument>.Filter.AnyEq(d => d.AppliedOperations, operationId));
            var updates = grouped.Select(g => Builders<WalletDocument>.Update.Inc($"Balances.{g.ResourceId}", g.Amount)).ToList();
            updates.Add(Builders<WalletDocument>.Update.Inc(d => d.Revision, 1L));
            updates.Add(Builders<WalletDocument>.Update.AddToSet(d => d.AppliedOperations, operationId));
            var result = await _wallets.UpdateOneAsync(filter, Builders<WalletDocument>.Update.Combine(updates), cancellationToken: token)
                .ConfigureAwait(false);
            if (result.MatchedCount == 1) return;

            var existing = await _wallets.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (existing is not null)
            {
                if (existing.AppliedOperations != null &&
                    existing.AppliedOperations.Contains(operationId, StringComparer.Ordinal))
                    return;
                continue;
            }

            var balances = grouped.ToDictionary(g => g.ResourceId, g => g.Amount, StringComparer.Ordinal);
            try
            {
                await _wallets.InsertOneAsync(
                    new WalletDocument(id, ownerId.ToString("D"), worldId, balances, 1, [operationId]),
                    cancellationToken: token).ConfigureAwait(false);
                return;
            }
            catch (MongoWriteException ex) when (!_inTransaction && ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                // Another writer created the wallet concurrently; retry the conditional update.
            }
        }
        throw new InvalidOperationException($"Could not apply wallet operation '{operationId}' after bounded retries.");
    }

    public async Task<long> GetChunkRevisionAsync(string worldId, int baseVersion, int chunkX, int chunkZ, CancellationToken token)
    {
        string id = HeadId(worldId, baseVersion, chunkX, chunkZ);
        var doc = await _heads.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc?.Revision ?? 0;
    }

    public async Task<IReadOnlyList<PlacedStructure>> ListChunkStructuresAsync(string worldId, int baseVersion, int chunkX, int chunkZ, bool includeRemoved, CancellationToken token)
    {
        var filter = Builders<StructureDocument>.Filter.Eq(d => d.WorldId, worldId) &
                     Builders<StructureDocument>.Filter.Eq(d => d.BaseVersion, baseVersion) &
                     Builders<StructureDocument>.Filter.Eq(d => d.ChunkX, chunkX) &
                     Builders<StructureDocument>.Filter.Eq(d => d.ChunkZ, chunkZ);
        if (!includeRemoved)
            filter &= Builders<StructureDocument>.Filter.Eq(d => d.IsRemoved, false);
        var docs = await _structures.Find(filter).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(MapStructure).ToArray();
    }

    public async Task<IReadOnlyList<PlacedStructure>> ListClaimStructuresAsync(string claimId, bool includeRemoved, CancellationToken token)
    {
        var filter = Builders<StructureDocument>.Filter.Eq(d => d.ClaimId, claimId);
        if (!includeRemoved)
            filter &= Builders<StructureDocument>.Filter.Eq(d => d.IsRemoved, false);
        var docs = await _structures.Find(filter).ToListAsync(token).ConfigureAwait(false);
        return docs.Select(MapStructure).ToArray();
    }

    public async Task<IReadOnlyList<string>> ListPlanStructureIdsAsync(string worldId, int baseVersion,
        Guid architectId, string planId, int limit, CancellationToken token)
    {
        string ownerId = architectId.ToString("D");
        var docs = await _structures.Find(d => d.WorldId == worldId && d.BaseVersion == baseVersion &&
                d.OwnerId == ownerId && !d.IsRemoved && d.OwnerRole != BuildingActorRole.Player &&
                d.ArchitectPlacement != null && d.ArchitectPlacement.PlanId == planId)
            .SortByDescending(d => d.ArchitectPlacement!.StepIndex).ThenBy(d => d.Id)
            .Limit(Math.Clamp(limit, 1, 500)).Project(d => d.Id)
            .ToListAsync(token).ConfigureAwait(false);
        return docs;
    }

    public async Task<PlacedStructure?> GetStructureAsync(string structureId, CancellationToken token)
    {
        var doc = await _structures.Find(d => d.Id == structureId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc is null ? null : MapStructure(doc);
    }

    public async Task<bool> TryUpsertStructureAsync(PlacedStructure structure, long expectedRevision, CancellationToken token)
    {
        string headId = HeadId(structure.WorldId, structure.BaseVersion, structure.ChunkX, structure.ChunkZ);
        long nextRevision = checked(expectedRevision + 1);

        if (expectedRevision == 0)
        {
            try
            {
                await _heads.InsertOneAsync(new ChunkHeadDocument(headId, structure.WorldId, structure.BaseVersion,
                    structure.ChunkX, structure.ChunkZ, nextRevision), cancellationToken: token).ConfigureAwait(false);
            }
            catch (MongoWriteException ex) when (!_inTransaction && ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                return false;
            }
        }
        else
        {
            var headResult = await _heads.UpdateOneAsync(
                d => d.Id == headId && d.Revision == expectedRevision,
                Builders<ChunkHeadDocument>.Update.Set(d => d.Revision, nextRevision),
                cancellationToken: token).ConfigureAwait(false);
            if (headResult.MatchedCount != 1)
                return false;
        }

        var doc = new StructureDocument(
            structure.StructureId, structure.WorldId, structure.BaseVersion, structure.ClaimId,
            structure.PrefabId, structure.OwnerId.ToString("D"), structure.OwnerRole,
            structure.ChunkX, structure.ChunkZ, structure.LocalX, structure.Y, structure.LocalZ,
            structure.RotationDegrees, structure.Health, structure.MaxHealth, structure.Tier,
            nextRevision, structure.IsRemoved, structure.UpdatedUtc)
        {
            ArchitectPlacement = structure.ArchitectPlacement
        };
        await _structures.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
        return true;
    }

    public async Task<BuildingAuditEntry?> FindReceiptAsync(string worldId, int baseVersion, string mutationId, CancellationToken token)
    {
        string id = ReceiptId(worldId, baseVersion, mutationId);
        var doc = await _receipts.Find(d => d.Id == id).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return doc is null ? null : MapReceipt(doc);
    }

    public async Task<bool> TryRecordReceiptAsync(BuildingAuditEntry entry, CancellationToken token)
    {
        var doc = new ReceiptDocument(
            ReceiptId(entry.WorldId, entry.BaseVersion, entry.MutationId),
            entry.WorldId, entry.BaseVersion, entry.MutationId, entry.CommandFingerprint,
            entry.ActorId.ToString("D"), entry.ActorRole, entry.CommandType, entry.StructureId,
            entry.Revision, entry.Status, entry.Reason, entry.CreatedUtc);
        try
        {
            await _receipts.InsertOneAsync(doc, cancellationToken: token).ConfigureAwait(false);
            return true;
        }
        catch (MongoWriteException ex) when (!_inTransaction && ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<BuildingAuditEntry>> ListAuditAsync(string worldId, int baseVersion, int limit, CancellationToken token)
    {
        var docs = await _receipts.Find(d => d.WorldId == worldId && d.BaseVersion == baseVersion)
            .SortByDescending(d => d.CreatedUtc)
            .Limit(Math.Clamp(limit, 1, 500))
            .ToListAsync(token).ConfigureAwait(false);
        return docs.Select(MapReceipt).ToArray();
    }

    private static LandClaim MapClaim(ClaimDocument d) => new(
        d.Id, d.WorldId, d.BaseVersion, Guid.Parse(d.OwnerId), d.OwnerRole,
        d.MinX, d.MinZ, d.MaxX, d.MaxZ, d.IsProtected, d.MaxStructures, d.AllowedBuilders ?? []);

    private static PlacedStructure MapStructure(StructureDocument d) => new(
        d.Id, d.WorldId, d.BaseVersion, d.ClaimId, d.PrefabId, Guid.Parse(d.OwnerId), d.OwnerRole,
        d.ChunkX, d.ChunkZ, d.LocalX, d.Y, d.LocalZ, d.RotationDegrees,
        d.Health, d.MaxHealth, d.Tier, d.Revision, d.IsRemoved, d.UpdatedUtc)
    {
        ArchitectPlacement = d.ArchitectPlacement
    };

    private static BuildingAuditEntry MapReceipt(ReceiptDocument d) => new(
        d.Id, d.WorldId, d.BaseVersion, d.MutationId, d.CommandFingerprint, Guid.Parse(d.ActorId),
        d.ActorRole, d.CommandType, d.StructureId, d.Revision, d.Status, d.Reason, d.CreatedUtc);
}
