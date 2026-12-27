using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.StandardModels.World;

namespace ROH.Service.World.Simulation;

public sealed record SettlementControl(bool Paused, long Revision, string ChangedBy, DateTime ChangedUtc);

public sealed record SettlementState(
    string SettlementId,
    string WorldId,
    int BaseVersion,
    string ClaimId,
    Guid OwnerId,
    ArchitectCulture Culture,
    int ChunkX,
    int ChunkZ,
    int WorkerCount,
    long WoodPerWorkerPerTick,
    long StonePerWorkerPerTick,
    int MaxRepairsPerTick,
    long LastProcessedTick,
    long TotalWoodGathered,
    long TotalStoneGathered,
    int TotalRepairsApplied)
{
    public SettlementControl? Control { get; init; }
    public SettlementProposal? Proposal { get; init; }
}

public sealed record SettlementTickReport(
    string SettlementId,
    long TickNumber,
    bool SkippedAsDuplicate,
    long WoodGathered,
    long StoneGathered,
    int RepairsApplied,
    int RepairsDeferred,
    bool LeaseBusy = false,
    bool Paused = false);

public interface ISettlementStore
{
    Task SaveAsync(SettlementState state, CancellationToken token);
    Task<SettlementState?> GetAsync(string settlementId, CancellationToken token);
    Task<bool> TryAcquireTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner,
        DateTime nowUtc, TimeSpan duration, CancellationToken token);
    Task ReleaseTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner, CancellationToken token);
    Task<bool> TryAdvanceTickAsync(string settlementId, long expectedLastProcessedTick, long tickNumber,
        string leaseOwner, long woodGathered, long stoneGathered, int repairsApplied, CancellationToken token);
}

public sealed partial class MongoSettlementStore : ISettlementStore
{
    private sealed record SettlementDoc(
        string Id, string WorldId, int BaseVersion, string ClaimId, string OwnerId, ArchitectCulture Culture,
        int ChunkX, int ChunkZ, int WorkerCount, long WoodPerWorkerPerTick, long StonePerWorkerPerTick,
        int MaxRepairsPerTick, long LastProcessedTick, long TotalWoodGathered, long TotalStoneGathered,
        int TotalRepairsApplied, long ActiveTickNumber, string? ActiveLeaseOwner, DateTime? ActiveLeaseExpiresUtc)
    {
        public SettlementControl? Control { get; init; }
        public SettlementProposal? Proposal { get; init; }
    }

    private readonly IMongoCollection<SettlementDoc> _collection;

    public MongoSettlementStore(IMongoDatabase database)
    {
        _collection = database.GetCollection<SettlementDoc>("world_settlements").WithWriteConcern(WriteConcern.WMajority);
    }

    public async Task SaveAsync(SettlementState s, CancellationToken token)
    {
        // Ordinary simulation saves must never overwrite an operator decision or clear a lease.
        var update = Builders<SettlementDoc>.Update
            .Set(d => d.ClaimId, s.ClaimId).Set(d => d.OwnerId, s.OwnerId.ToString("D"))
            .Set(d => d.Culture, s.Culture).Set(d => d.ChunkX, s.ChunkX).Set(d => d.ChunkZ, s.ChunkZ)
            .Set(d => d.WorkerCount, s.WorkerCount).Set(d => d.WoodPerWorkerPerTick, s.WoodPerWorkerPerTick)
            .Set(d => d.StonePerWorkerPerTick, s.StonePerWorkerPerTick).Set(d => d.MaxRepairsPerTick, s.MaxRepairsPerTick)
            .Set(d => d.LastProcessedTick, s.LastProcessedTick).Set(d => d.TotalWoodGathered, s.TotalWoodGathered)
            .Set(d => d.TotalStoneGathered, s.TotalStoneGathered).Set(d => d.TotalRepairsApplied, s.TotalRepairsApplied)
            .SetOnInsert(d => d.ActiveTickNumber, 0);
        await _collection.UpdateOneAsync(d => d.Id == s.SettlementId && d.WorldId == s.WorldId && d.BaseVersion == s.BaseVersion,
            update, new UpdateOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    private static SettlementState Map(SettlementDoc d) => new(
        d.Id, d.WorldId, d.BaseVersion, d.ClaimId, Guid.Parse(d.OwnerId), d.Culture,
        d.ChunkX, d.ChunkZ, d.WorkerCount, d.WoodPerWorkerPerTick, d.StonePerWorkerPerTick,
        d.MaxRepairsPerTick, d.LastProcessedTick, d.TotalWoodGathered, d.TotalStoneGathered, d.TotalRepairsApplied)
    {
        Control = d.Control,
        Proposal = d.Proposal
    };

    public async Task<SettlementState?> GetAsync(string settlementId, CancellationToken token)
    {
        var d = await _collection.Find(x => x.Id == settlementId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return d is null ? null : Map(d);
    }

    public async Task<IReadOnlyList<SettlementState>> ListAsync(string worldId, int baseVersion, string? afterId,
        int limit, CancellationToken token)
    {
        var filter = Builders<SettlementDoc>.Filter.Where(d => d.WorldId == worldId && d.BaseVersion == baseVersion);
        if (afterId is not null)
            filter &= Builders<SettlementDoc>.Filter.Gt(d => d.Id, afterId);
        var rows = await _collection.Find(filter).SortBy(d => d.Id).Limit(Math.Clamp(limit, 1, 100))
            .ToListAsync(token).ConfigureAwait(false);
        return rows.Select(Map).ToArray();
    }

    public async Task<bool> TrySetPausedAsync(string worldId, int baseVersion, string settlementId,
        long expectedRevision, bool paused, Guid administrator, CancellationToken token)
    {
        if (administrator == Guid.Empty || expectedRevision < 0 || expectedRevision == long.MaxValue)
            return false;

        // Older settlements have no control field and start enabled at revision zero.
        var filter = Builders<SettlementDoc>.Filter.Where(d =>
            d.Id == settlementId && d.WorldId == worldId && d.BaseVersion == baseVersion);
        if (expectedRevision == 0)
        {
            if (!paused) return false;
            filter &= Builders<SettlementDoc>.Filter.Eq(d => d.Control, null);
        }
        else
        {
            filter &= Builders<SettlementDoc>.Filter.Where(d =>
                d.Control!.Revision == expectedRevision && d.Control.Paused == !paused);
        }
        var control = new SettlementControl(paused, expectedRevision + 1, administrator.ToString("D"), DateTime.UtcNow);
        var update = Builders<SettlementDoc>.Update.Set(d => d.Control, control);
        var result = await _collection.UpdateOneAsync(filter, update, cancellationToken: token).ConfigureAwait(false);
        return result.ModifiedCount == 1;
    }

    public async Task<bool> TryAcquireTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner,
        DateTime nowUtc, TimeSpan duration, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(leaseOwner))
            throw new ArgumentException("A lease owner is required.", nameof(leaseOwner));
        if (duration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration));
        if (tickNumber <= 0)
            throw new ArgumentOutOfRangeException(nameof(tickNumber));

        DateTime now = nowUtc.ToUniversalTime();
        DateTime expires = now.Add(duration);
        var available = Builders<SettlementDoc>.Filter.Or(
            Builders<SettlementDoc>.Filter.Eq(d => d.ActiveLeaseOwner, null),
            Builders<SettlementDoc>.Filter.Lte(d => d.ActiveLeaseExpiresUtc, now));
        var filter = Builders<SettlementDoc>.Filter.Eq(d => d.Id, settlementId)
            & Builders<SettlementDoc>.Filter.Lt(d => d.LastProcessedTick, tickNumber)
            // An already leased tick may finish. No new lease can start during a pause.
            & Builders<SettlementDoc>.Filter.Ne(d => d.Control!.Paused, true)
            & available;
        var update = Builders<SettlementDoc>.Update
            .Set(d => d.ActiveTickNumber, tickNumber)
            .Set(d => d.ActiveLeaseOwner, leaseOwner)
            .Set(d => d.ActiveLeaseExpiresUtc, expires);
        var result = await _collection.UpdateOneAsync(filter, update, cancellationToken: token).ConfigureAwait(false);
        return result.MatchedCount == 1;
    }

    public async Task ReleaseTickLeaseAsync(string settlementId, long tickNumber, string leaseOwner, CancellationToken token)
    {
        var filter = Builders<SettlementDoc>.Filter.Eq(d => d.Id, settlementId)
            & Builders<SettlementDoc>.Filter.Eq(d => d.ActiveTickNumber, tickNumber)
            & Builders<SettlementDoc>.Filter.Eq(d => d.ActiveLeaseOwner, leaseOwner);
        var update = Builders<SettlementDoc>.Update
            .Set(d => d.ActiveTickNumber, 0)
            .Unset(d => d.ActiveLeaseOwner)
            .Unset(d => d.ActiveLeaseExpiresUtc);
        await _collection.UpdateOneAsync(filter, update, cancellationToken: token).ConfigureAwait(false);
    }

    public async Task<bool> TryAdvanceTickAsync(string settlementId, long expectedLastProcessedTick, long tickNumber,
        string leaseOwner, long woodGathered, long stoneGathered, int repairsApplied, CancellationToken token)
    {
        var filter = Builders<SettlementDoc>.Filter.Eq(d => d.Id, settlementId)
            & Builders<SettlementDoc>.Filter.Eq(d => d.LastProcessedTick, expectedLastProcessedTick)
            & Builders<SettlementDoc>.Filter.Eq(d => d.ActiveTickNumber, tickNumber)
            & Builders<SettlementDoc>.Filter.Eq(d => d.ActiveLeaseOwner, leaseOwner);
        var update = Builders<SettlementDoc>.Update
            .Set(d => d.LastProcessedTick, tickNumber)
            .Inc(d => d.TotalWoodGathered, woodGathered)
            .Inc(d => d.TotalStoneGathered, stoneGathered)
            .Inc(d => d.TotalRepairsApplied, repairsApplied)
            .Set(d => d.ActiveTickNumber, 0)
            .Unset(d => d.ActiveLeaseOwner)
            .Unset(d => d.ActiveLeaseExpiresUtc);
        var result = await _collection.UpdateOneAsync(filter, update, cancellationToken: token).ConfigureAwait(false);
        return result.MatchedCount == 1;
    }
}

/// <summary>
/// Bounded, idempotent abstract simulation tick for unloaded/offline settlements.
/// Gathers worker resources and repairs damaged structures through the shared
/// BuildingPipeline. A per-tick lease limits concurrent workers per settlement,
/// while deterministic operation IDs and CAS advancement make retries after a
/// crash safe. Expired leases can be reclaimed by another worker after timeout.
/// </summary>
public sealed class LivingWorldSimulator
{
    private readonly ISettlementStore _settlements;
    private readonly IBuildingStore _buildings;
    private readonly BuildingPipeline _pipeline;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _leaseDuration;

    public LivingWorldSimulator(
        ISettlementStore settlements,
        IBuildingStore buildings,
        BuildingPipeline pipeline,
        TimeProvider? clock = null,
        TimeSpan? leaseDuration = null)
    {
        _settlements = settlements ?? throw new ArgumentNullException(nameof(settlements));
        _buildings = buildings ?? throw new ArgumentNullException(nameof(buildings));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _clock = clock ?? TimeProvider.System;
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(30);
        if (_leaseDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
    }

    public async Task<SettlementTickReport> AdvanceTickAsync(string settlementId, long tickNumber, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (tickNumber <= 0) throw new ArgumentOutOfRangeException(nameof(tickNumber));

        var state = await _settlements.GetAsync(settlementId, token).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Settlement '{settlementId}' not found.");

        if (tickNumber <= state.LastProcessedTick)
            return new SettlementTickReport(settlementId, tickNumber, true, 0, 0, 0, 0);

        if (state.Control?.Paused == true)
            return new SettlementTickReport(settlementId, tickNumber, false, 0, 0, 0, 0, Paused: true);

        string leaseOwner = Guid.NewGuid().ToString("N");
        DateTime nowUtc = _clock.GetUtcNow().UtcDateTime;
        if (!await _settlements.TryAcquireTickLeaseAsync(settlementId, tickNumber, leaseOwner, nowUtc, _leaseDuration, token)
                .ConfigureAwait(false))
        {
            var latest = await _settlements.GetAsync(settlementId, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"Settlement '{settlementId}' not found.");
            if (tickNumber <= latest.LastProcessedTick)
                return new SettlementTickReport(settlementId, tickNumber, true, 0, 0, 0, 0);
            if (latest.Control?.Paused == true)
                return new SettlementTickReport(settlementId, tickNumber, false, 0, 0, 0, 0, Paused: true);
            return new SettlementTickReport(settlementId, tickNumber, false, 0, 0, 0, 0, LeaseBusy: true);
        }

        bool leaseResolved = false;
        try
        {
            int workers = Math.Max(0, state.WorkerCount);
            long wood = Math.Max(0, state.WoodPerWorkerPerTick) * workers;
            long stone = Math.Max(0, state.StonePerWorkerPerTick) * workers;

            var gathered = new List<ResourceAmount>();
            if (wood > 0) gathered.Add(new ResourceAmount("wood", wood));
            if (stone > 0) gathered.Add(new ResourceAmount("stone", stone));
            if (gathered.Count > 0)
            {
                string gatherOperationId = $"settlement:{settlementId}:tick:{tickNumber}:gather";
                await _buildings.CreditResourcesOnceAsync(state.OwnerId, state.WorldId, gathered, gatherOperationId, token)
                    .ConfigureAwait(false);
            }

            var structures = (await _buildings.ListClaimStructuresAsync(state.ClaimId, includeRemoved: false, token)
                    .ConfigureAwait(false))
                .OrderBy(s => s.StructureId, StringComparer.Ordinal)
                .ToArray();
            var actor = new BuildingActor(state.OwnerId, state.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);

            int repairsApplied = 0;
            int repairsDeferred = 0;
            int budget = Math.Max(0, state.MaxRepairsPerTick);

            foreach (var target in structures)
            {
                Guid mutationId = DeterministicArchitectPlanner.DeterministicId(
                    $"tick:{settlementId}:{tickNumber}:structure:{target.StructureId}", 0, 0);
                var previousReceipt = await _buildings.FindReceiptAsync(target.WorldId, target.BaseVersion,
                    mutationId.ToString("D"), token).ConfigureAwait(false);
                if (previousReceipt is not null)
                {
                    // A retry after a crash must count already-applied repairs against this tick's quota.
                    repairsApplied++;
                    continue;
                }
                if (target.Health >= target.MaxHealth) continue;
                if (repairsApplied >= budget)
                {
                    repairsDeferred++;
                    continue;
                }
                long rev = await _buildings.GetChunkRevisionAsync(target.WorldId, target.BaseVersion, target.ChunkX, target.ChunkZ, token).ConfigureAwait(false);
                var cmd = new BuildingCommand(mutationId, BuildingCommandType.Repair, rev, null, target.StructureId,
                    target.ChunkX, target.ChunkZ, target.LocalX, target.Y, target.LocalZ, target.RotationDegrees);
                var receipt = await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false);
                if (receipt.Status == BuildingStatus.Applied || receipt.Status == BuildingStatus.Replayed)
                    repairsApplied++;
                else
                    repairsDeferred++;
            }

            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (await _settlements.TryAdvanceTickAsync(settlementId, state.LastProcessedTick, tickNumber,
                        leaseOwner, wood, stone, repairsApplied, token).ConfigureAwait(false))
                {
                    leaseResolved = true;
                    return new SettlementTickReport(settlementId, tickNumber, false, wood, stone, repairsApplied, repairsDeferred);
                }

                state = await _settlements.GetAsync(settlementId, token).ConfigureAwait(false)
                    ?? throw new KeyNotFoundException($"Settlement '{settlementId}' not found.");
                if (tickNumber <= state.LastProcessedTick)
                {
                    leaseResolved = true;
                    return new SettlementTickReport(settlementId, tickNumber, true, 0, 0, 0, 0);
                }
            }
            throw new InvalidOperationException($"Could not advance settlement '{settlementId}' tick {tickNumber} after bounded retries.");
        }
        finally
        {
            if (!leaseResolved)
            {
                try
                {
                    await _settlements.ReleaseTickLeaseAsync(settlementId, tickNumber, leaseOwner, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                    // Lease expiration remains the recovery fallback if an explicit release fails.
                }
            }
        }
    }
}
