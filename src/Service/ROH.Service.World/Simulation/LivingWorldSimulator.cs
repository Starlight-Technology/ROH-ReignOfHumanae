using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.StandardModels.World;

namespace ROH.Service.World.Simulation;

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
    int TotalRepairsApplied);

public sealed record SettlementTickReport(
    string SettlementId,
    long TickNumber,
    bool SkippedAsDuplicate,
    long WoodGathered,
    long StoneGathered,
    int RepairsApplied,
    int RepairsDeferred);

public interface ISettlementStore
{
    Task SaveAsync(SettlementState state, CancellationToken token);
    Task<SettlementState?> GetAsync(string settlementId, CancellationToken token);
}

public sealed class MongoSettlementStore : ISettlementStore
{
    private sealed record SettlementDoc(
        string Id, string WorldId, int BaseVersion, string ClaimId, string OwnerId, ArchitectCulture Culture,
        int ChunkX, int ChunkZ, int WorkerCount, long WoodPerWorkerPerTick, long StonePerWorkerPerTick,
        int MaxRepairsPerTick, long LastProcessedTick, long TotalWoodGathered, long TotalStoneGathered, int TotalRepairsApplied);

    private readonly IMongoCollection<SettlementDoc> _collection;

    public MongoSettlementStore(IMongoDatabase database)
    {
        _collection = database.GetCollection<SettlementDoc>("world_settlements").WithWriteConcern(WriteConcern.WMajority);
    }

    public async Task SaveAsync(SettlementState s, CancellationToken token)
    {
        var doc = new SettlementDoc(s.SettlementId, s.WorldId, s.BaseVersion, s.ClaimId, s.OwnerId.ToString("D"),
            s.Culture, s.ChunkX, s.ChunkZ, s.WorkerCount, s.WoodPerWorkerPerTick, s.StonePerWorkerPerTick,
            s.MaxRepairsPerTick, s.LastProcessedTick, s.TotalWoodGathered, s.TotalStoneGathered, s.TotalRepairsApplied);
        await _collection.ReplaceOneAsync(d => d.Id == doc.Id, doc, new ReplaceOptions { IsUpsert = true }, token).ConfigureAwait(false);
    }

    public async Task<SettlementState?> GetAsync(string settlementId, CancellationToken token)
    {
        var d = await _collection.Find(x => x.Id == settlementId).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return d is null ? null : new SettlementState(
            d.Id, d.WorldId, d.BaseVersion, d.ClaimId, Guid.Parse(d.OwnerId), d.Culture,
            d.ChunkX, d.ChunkZ, d.WorkerCount, d.WoodPerWorkerPerTick, d.StonePerWorkerPerTick,
            d.MaxRepairsPerTick, d.LastProcessedTick, d.TotalWoodGathered, d.TotalStoneGathered, d.TotalRepairsApplied);
    }
}

/// <summary>
/// Bounded, idempotent abstract simulation tick for unloaded/offline settlements.
/// Gathers worker resources and repairs damaged structures through the shared
/// BuildingPipeline without requiring online players, Unity, or an LLM.
/// </summary>
public sealed class LivingWorldSimulator
{
    private readonly ISettlementStore _settlements;
    private readonly IBuildingStore _buildings;
    private readonly BuildingPipeline _pipeline;

    public LivingWorldSimulator(ISettlementStore settlements, IBuildingStore buildings, BuildingPipeline pipeline)
    {
        _settlements = settlements ?? throw new ArgumentNullException(nameof(settlements));
        _buildings = buildings ?? throw new ArgumentNullException(nameof(buildings));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
    }

    public async Task<SettlementTickReport> AdvanceTickAsync(string settlementId, long tickNumber, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (tickNumber <= 0) throw new ArgumentOutOfRangeException(nameof(tickNumber));

        var state = await _settlements.GetAsync(settlementId, token).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Settlement '{settlementId}' not found.");

        if (tickNumber <= state.LastProcessedTick)
            return new SettlementTickReport(settlementId, tickNumber, true, 0, 0, 0, 0);

        int workers = Math.Max(0, state.WorkerCount);
        long wood = Math.Max(0, state.WoodPerWorkerPerTick) * workers;
        long stone = Math.Max(0, state.StonePerWorkerPerTick) * workers;

        var gathered = new List<ResourceAmount>();
        if (wood > 0) gathered.Add(new ResourceAmount("wood", wood));
        if (stone > 0) gathered.Add(new ResourceAmount("stone", stone));
        if (gathered.Count > 0)
            await _buildings.CreditResourcesAsync(state.OwnerId, state.WorldId, gathered, token).ConfigureAwait(false);

        var structures = await _buildings.ListClaimStructuresAsync(state.ClaimId, includeRemoved: false, token).ConfigureAwait(false);
        var damaged = structures.Where(s => s.Health < s.MaxHealth).OrderBy(s => s.Health).ToArray();
        var actor = new BuildingActor(state.OwnerId, state.WorldId, BuildingActorRole.NpcArchitect, 0, 0, 0);

        int repairsApplied = 0;
        int repairsDeferred = 0;
        int budget = Math.Max(0, state.MaxRepairsPerTick);

        foreach (var target in damaged)
        {
            if (repairsApplied >= budget)
            {
                repairsDeferred++;
                continue;
            }
            long rev = await _buildings.GetChunkRevisionAsync(target.WorldId, target.BaseVersion, target.ChunkX, target.ChunkZ, token).ConfigureAwait(false);
            var mutationId = DeterministicArchitectPlanner.DeterministicId($"tick:{settlementId}:{tickNumber}", 0, repairsApplied);
            var cmd = new BuildingCommand(mutationId, BuildingCommandType.Repair, rev, null, target.StructureId,
                target.ChunkX, target.ChunkZ, target.LocalX, target.Y, target.LocalZ, target.RotationDegrees);
            var receipt = await _pipeline.ExecuteAsync(actor, cmd, token).ConfigureAwait(false);
            if (receipt.Status == BuildingStatus.Applied)
                repairsApplied++;
            else
                repairsDeferred++;
        }

        await _settlements.SaveAsync(state with
        {
            LastProcessedTick = tickNumber,
            TotalWoodGathered = state.TotalWoodGathered + wood,
            TotalStoneGathered = state.TotalStoneGathered + stone,
            TotalRepairsApplied = state.TotalRepairsApplied + repairsApplied
        }, token).ConfigureAwait(false);

        return new SettlementTickReport(settlementId, tickNumber, false, wood, stone, repairsApplied, repairsDeferred);
    }
}
