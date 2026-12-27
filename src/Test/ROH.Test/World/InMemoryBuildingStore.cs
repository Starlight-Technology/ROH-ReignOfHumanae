using ROH.Service.World.Building;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public sealed class InMemoryBuildingStore : IBuildingStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LandClaim> _claims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlacedStructure> _structures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _heads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, long>> _wallets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _appliedCreditOperations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BuildingAuditEntry> _receipts = new(StringComparer.Ordinal);

    private static string WalletId(string worldId, Guid ownerId) => $"{worldId}:{ownerId:D}";
    private static string HeadId(string worldId, int baseVersion, int cx, int cz) => $"{worldId}:{baseVersion}:{cx}:{cz}";
    private static string ReceiptId(string worldId, int baseVersion, string mutationId) => $"{worldId}:{baseVersion}:{mutationId}";

    public Task SaveClaimAsync(LandClaim claim, CancellationToken token)
    {
        lock (_gate) _claims[claim.ClaimId] = claim;
        return Task.CompletedTask;
    }

    public Task<LandClaim?> GetClaimAtAsync(string worldId, int baseVersion, double worldX, double worldZ, CancellationToken token)
    {
        lock (_gate)
        {
            var claim = _claims.Values
                .Where(c => c.WorldId == worldId && c.BaseVersion == baseVersion && c.Contains(worldX, worldZ))
                .OrderByDescending(c => c.OwnerRole == BuildingActorRole.Player)
                .ThenByDescending(c => c.IsProtected)
                .FirstOrDefault();
            return Task.FromResult(claim);
        }
    }

    public Task<LandClaim?> GetClaimByIdAsync(string claimId, CancellationToken token)
    {
        lock (_gate) return Task.FromResult(_claims.GetValueOrDefault(claimId));
    }

    public Task<IReadOnlyList<LandClaim>> ListClaimsAsync(string worldId, int baseVersion, CancellationToken token)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<LandClaim>>(_claims.Values.Where(c => c.WorldId == worldId && c.BaseVersion == baseVersion).ToArray());
    }

    public Task SetBalanceAsync(Guid ownerId, string worldId, string resourceId, long amount, CancellationToken token)
    {
        lock (_gate)
        {
            string id = WalletId(worldId, ownerId);
            if (!_wallets.TryGetValue(id, out var map))
                _wallets[id] = map = new(StringComparer.Ordinal);
            map[resourceId] = Math.Max(0, amount);
        }
        return Task.CompletedTask;
    }

    public Task<long> GetBalanceAsync(Guid ownerId, string worldId, string resourceId, CancellationToken token)
    {
        lock (_gate)
        {
            if (_wallets.TryGetValue(WalletId(worldId, ownerId), out var map) && map.TryGetValue(resourceId, out long value))
                return Task.FromResult(value);
            return Task.FromResult(0L);
        }
    }

    public Task<bool> TryDebitResourcesAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> cost, CancellationToken token)
    {
        lock (_gate)
        {
            string id = WalletId(worldId, ownerId);
            if (!_wallets.TryGetValue(id, out var map)) return Task.FromResult(false);
            var grouped = cost.GroupBy(c => c.ResourceId, StringComparer.Ordinal).Select(g => (g.Key, Amount: g.Sum(x => x.Amount))).ToArray();
            foreach (var (key, amount) in grouped)
                if (amount > 0 && (!map.TryGetValue(key, out long have) || have < amount))
                    return Task.FromResult(false);
            foreach (var (key, amount) in grouped)
                if (amount > 0) map[key] -= amount;
            return Task.FromResult(true);
        }
    }

    public Task CreditResourcesAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> refund, CancellationToken token)
    {
        lock (_gate)
        {
            string id = WalletId(worldId, ownerId);
            if (!_wallets.TryGetValue(id, out var map))
                _wallets[id] = map = new(StringComparer.Ordinal);
            foreach (var item in refund)
                if (item.Amount > 0) map[item.ResourceId] = map.GetValueOrDefault(item.ResourceId) + item.Amount;
        }
        return Task.CompletedTask;
    }

    public Task CreditResourcesOnceAsync(Guid ownerId, string worldId, IReadOnlyList<ResourceAmount> amounts, string operationId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(operationId))
            throw new ArgumentException("Operation id is required.", nameof(operationId));
        lock (_gate)
        {
            string operationKey = $"{worldId}:{ownerId:D}:{operationId}";
            if (!_appliedCreditOperations.Add(operationKey)) return Task.CompletedTask;
            string id = WalletId(worldId, ownerId);
            if (!_wallets.TryGetValue(id, out var map))
                _wallets[id] = map = new(StringComparer.Ordinal);
            foreach (var group in amounts.GroupBy(a => a.ResourceId, StringComparer.Ordinal))
            {
                long total = group.Sum(a => a.Amount);
                if (total > 0) map[group.Key] = map.GetValueOrDefault(group.Key) + total;
            }
        }
        return Task.CompletedTask;
    }

    public Task<long> GetChunkRevisionAsync(string worldId, int baseVersion, int chunkX, int chunkZ, CancellationToken token)
    {
        lock (_gate) return Task.FromResult(_heads.GetValueOrDefault(HeadId(worldId, baseVersion, chunkX, chunkZ)));
    }

    public Task<IReadOnlyList<PlacedStructure>> ListChunkStructuresAsync(string worldId, int baseVersion, int chunkX, int chunkZ, bool includeRemoved, CancellationToken token)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<PlacedStructure>>(_structures.Values
                .Where(s => s.WorldId == worldId && s.BaseVersion == baseVersion && s.ChunkX == chunkX && s.ChunkZ == chunkZ && (includeRemoved || !s.IsRemoved))
                .ToArray());
        }
    }

    public Task<IReadOnlyList<PlacedStructure>> ListClaimStructuresAsync(string claimId, bool includeRemoved, CancellationToken token)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<PlacedStructure>>(_structures.Values
                .Where(s => s.ClaimId == claimId && (includeRemoved || !s.IsRemoved))
                .ToArray());
    }

    public Task<IReadOnlyList<string>> ListPlanStructureIdsAsync(string worldId, int baseVersion,
        Guid architectId, string planId, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult<IReadOnlyList<string>>(_structures.Values
                .Where(s => s.WorldId == worldId && s.BaseVersion == baseVersion && s.OwnerId == architectId &&
                    !s.IsRemoved && s.OwnerRole != BuildingActorRole.Player && s.ArchitectPlacement?.PlanId == planId)
                .OrderByDescending(s => s.ArchitectPlacement!.StepIndex).ThenBy(s => s.StructureId, StringComparer.Ordinal)
                .Take(Math.Clamp(limit, 1, 500)).Select(s => s.StructureId).ToArray());
    }

    public Task<PlacedStructure?> GetStructureAsync(string structureId, CancellationToken token)
    {
        lock (_gate) return Task.FromResult(_structures.GetValueOrDefault(structureId));
    }

    public Task<bool> TryUpsertStructureAsync(PlacedStructure structure, long expectedRevision, CancellationToken token)
    {
        lock (_gate)
        {
            string headId = HeadId(structure.WorldId, structure.BaseVersion, structure.ChunkX, structure.ChunkZ);
            long current = _heads.GetValueOrDefault(headId);
            if (current != expectedRevision) return Task.FromResult(false);
            long next = current + 1;
            _heads[headId] = next;
            _structures[structure.StructureId] = structure with { Revision = next };
            return Task.FromResult(true);
        }
    }

    public Task<BuildingAuditEntry?> FindReceiptAsync(string worldId, int baseVersion, string mutationId, CancellationToken token)
    {
        lock (_gate) return Task.FromResult(_receipts.GetValueOrDefault(ReceiptId(worldId, baseVersion, mutationId)));
    }

    public Task<bool> TryRecordReceiptAsync(BuildingAuditEntry entry, CancellationToken token)
    {
        lock (_gate)
        {
            string id = ReceiptId(entry.WorldId, entry.BaseVersion, entry.MutationId);
            if (_receipts.ContainsKey(id)) return Task.FromResult(false);
            _receipts[id] = entry;
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<BuildingAuditEntry>> ListAuditAsync(string worldId, int baseVersion, int limit, CancellationToken token)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<BuildingAuditEntry>>(_receipts.Values
                .Where(r => r.WorldId == worldId && r.BaseVersion == baseVersion)
                .OrderByDescending(r => r.CreatedUtc)
                .Take(Math.Clamp(limit, 1, 500))
                .ToArray());
    }

    public void ForceStructureHealth(string structureId, int health)
    {
        lock (_gate)
        {
            if (_structures.TryGetValue(structureId, out var s))
                _structures[structureId] = s with { Health = health };
        }
    }
}
