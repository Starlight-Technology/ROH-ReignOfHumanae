using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.StandardModels.World;

namespace ROH.Service.World.Simulation;

public enum ProposalStatus { Blocked, Pending, Rejected, Applied }

public sealed record ProposedBuilding(string PrefabId, double LocalX, double LocalZ, float RotationDegrees);
public sealed record ProposedCost(string ResourceId, long Amount);

public sealed record SettlementProposal(
    string PlanId, ProposalStatus Status, DateTime CreatedUtc, string OwnerId, string ClaimId,
    ArchitectCulture Culture, int ChunkX, int ChunkZ, long ChunkRevision,
    ProposedBuilding[] Buildings, ProposedCost[] Costs, BuildingStatus? Blocker = null,
    string? ReviewerId = null, DateTime? ReviewedUtc = null);

public sealed partial class MongoSettlementStore
{
    internal async Task<IReadOnlyList<SettlementState>> DueAsync(WorldManifest world, DateTime retryBefore,
        int limit, CancellationToken token)
    {
        var rows = await _collection.Find(d => d.WorldId == world.WorldId && d.BaseVersion == world.BaseVersion &&
                d.Control!.Paused != true && d.WorkerCount > 0 &&
                (d.Proposal == null || (d.Proposal.Status == ProposalStatus.Blocked && d.Proposal.CreatedUtc <= retryBefore)))
            .SortBy(d => d.Proposal!.CreatedUtc).ThenBy(d => d.Id).Limit(limit)
            .ToListAsync(token).ConfigureAwait(false);
        return rows.Select(Map).ToArray();
    }

    internal async Task<bool> TryProposeAsync(SettlementState state, SettlementProposal proposal, CancellationToken token)
    {
        var filter = Builders<SettlementDoc>.Filter.Where(d => d.Id == state.SettlementId &&
            d.WorldId == state.WorldId && d.BaseVersion == state.BaseVersion && d.Control!.Paused != true &&
            d.WorkerCount > 0 && d.ClaimId == state.ClaimId && d.OwnerId == state.OwnerId.ToString("D") &&
            d.Culture == state.Culture && d.ChunkX == state.ChunkX && d.ChunkZ == state.ChunkZ);
        filter &= state.Proposal is null
            ? Builders<SettlementDoc>.Filter.Eq(d => d.Proposal, null)
            : Builders<SettlementDoc>.Filter.Where(d => d.Proposal!.PlanId == state.Proposal.PlanId &&
                d.Proposal.Status == ProposalStatus.Blocked);
        var result = await _collection.UpdateOneAsync(filter,
            Builders<SettlementDoc>.Update.Set(d => d.Proposal, proposal), cancellationToken: token);
        return result.ModifiedCount == 1;
    }

    private static FilterDefinition<SettlementDoc> Pending(WorldManifest world, string id, string planId) =>
        Builders<SettlementDoc>.Filter.Where(d => d.WorldId == world.WorldId && d.BaseVersion == world.BaseVersion &&
            d.Id == id && d.Proposal!.PlanId == planId && d.Proposal.Status == ProposalStatus.Pending);

    internal async Task<SettlementState?> ForApprovalAsync(IClientSessionHandle session, WorldManifest world,
        string id, string planId, CancellationToken token)
    {
        var doc = await _collection.Find(session, Pending(world, id, planId)).FirstOrDefaultAsync(token);
        return doc is null ? null : Map(doc);
    }

    internal async Task<bool> TryReviewAsync(IClientSessionHandle? session, WorldManifest world,
        string id, string planId, ProposalStatus status, Guid reviewer, DateTime now, CancellationToken token)
    {
        var filter = Pending(world, id, planId);
        var update = Builders<SettlementDoc>.Update.Set(d => d.Proposal!.Status, status)
            .Set(d => d.Proposal!.ReviewerId, reviewer.ToString("D")).Set(d => d.Proposal!.ReviewedUtc, now);
        var result = session is null
            ? await _collection.UpdateOneAsync(filter, update, cancellationToken: token)
            : await _collection.UpdateOneAsync(session, filter, update, cancellationToken: token);
        return result.ModifiedCount == 1;
    }
}
