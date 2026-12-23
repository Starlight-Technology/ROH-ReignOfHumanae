using ROH.StandardModels.World;

namespace ROH.Service.World.State;

// Supplied by the authenticated server session, never by a placement or sync request.
public sealed record ChunkActor(Guid CharacterId, string WorldId);

public sealed record ChunkAddress(WorldManifest World, int X, int Z);

public sealed record PlaceObject(Guid MutationId, long ExpectedRevision, string PrefabId, double LocalX, double LocalZ);

public enum ChunkStatus
{
    Denied, Invalid, Throttled, Incompatible, Conflict, MutationIdReused, Occupied, Full,
    Applied, Replayed, Snapshot, Delta, Unchanged
}

public sealed record PlacementResult(ChunkStatus Status, long? Revision = null, string? ObjectId = null);

public sealed record ChunkUpdate(ChunkStatus Status, long Revision, IReadOnlyList<ChunkObject> Objects,
    ChunkAddress? Address = null, long? FromRevision = null);

// A single flat development plot. The host sets the plot, approved catalog and membership.
// Keep one instance per plot so reconnecting does not reset the per-character request budget.
public sealed class ChunkSandbox
{
    private const int MaxDelta = 32;
    private readonly ChunkRepository _repository;
    private readonly Guid _owner;
    private readonly Dictionary<Guid, Budget> _members;
    private readonly TimeProvider _clock;

    public ChunkAddress Address { get; }

    public ChunkSandbox(ChunkRepository repository, int x, int z, Guid owner,
        IEnumerable<Guid> readers, TimeProvider? clock = null)
    {
        if (owner == Guid.Empty)
            throw new ArgumentException("A plot owner is required.", nameof(owner));

        _repository = repository;
        Address = new(repository.World, x, z);
        _owner = owner;
        _members = readers.Append(owner).Distinct().ToDictionary(id => id, _ => new Budget());
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<PlacementResult> PlaceAsync(ChunkActor actor, ChunkAddress address, PlaceObject command,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Authorize(actor, address, write: true) is { } error)
            return new(error);
        if (command.MutationId == Guid.Empty || command.ExpectedRevision is < 0 or long.MaxValue ||
            command.PrefabId is not { Length: > 0 and <= 64 } ||
            !double.IsFinite(command.LocalX) || !double.IsFinite(command.LocalZ))
            return new(ChunkStatus.Invalid);

        if (!_repository.Catalog.TryResolve(Address.World, command.PrefabId, out var prefab) ||
            !prefab.FitsInChunk(Address.World, command.LocalX, command.LocalZ))
            return new(ChunkStatus.Invalid);

        var state = await ReadAsync(token).ConfigureAwait(false);
        if (FindReceipt(state, actor, command) is { } previous)
            return previous;
        if (state.Revision != command.ExpectedRevision)
            return new(ChunkStatus.Conflict, state.Revision);
        if (state.Objects.Count >= WorldManifest.MaxChunkObjects)
            return new(ChunkStatus.Full);
        foreach (var other in state.Objects)
        {
            var bounds = _repository.Catalog.Resolve(Address.World, other.PrefabId);
            if (Math.Abs(command.LocalX - other.LocalX) < ((double)prefab.Width + bounds.Width) / 2 &&
                Math.Abs(command.LocalZ - other.LocalZ) < ((double)prefab.Depth + bounds.Depth) / 2)
                return new(ChunkStatus.Occupied);
        }

        ChunkObject item = new(Guid.NewGuid().ToString("D"), prefab.Id, command.LocalX, 0, command.LocalZ);
        Placement receipt = new(command.MutationId.ToString("D"), actor.CharacterId.ToString("D"),
            state.Revision + 1, item.ObjectId, _clock.GetUtcNow().UtcDateTime);
        if (await _repository.TryAppendAsync(address.X, address.Z, state.Revision, item, receipt, token)
            .ConfigureAwait(false))
            return new(ChunkStatus.Applied, receipt.Revision, item.ObjectId);

        // A concurrent copy may have won. Never silently rebase a different command.
        var winner = await ReadAsync(token).ConfigureAwait(false);
        return FindReceipt(winner, actor, command) ?? new(ChunkStatus.Conflict, winner.Revision);
    }

    public async Task<ChunkUpdate> SyncAsync(ChunkActor actor, ChunkAddress address, long? knownRevision,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Authorize(actor, address, write: false) is { } error)
            return new(error, 0, []);
        if (knownRevision < 0)
            return new(ChunkStatus.Invalid, 0, []);

        var state = await ReadAsync(token).ConfigureAwait(false);
        if (knownRevision == state.Revision)
            return new(ChunkStatus.Unchanged, state.Revision, [], Address, knownRevision);
        if (knownRevision is long known && state.Revision - known is > 0 and <= MaxDelta &&
            state.Revision - known <= state.Placements.Count)
        {
            int count = (int)(state.Revision - known);
            return new(ChunkStatus.Delta, state.Revision, state.Objects.TakeLast(count).ToArray(), Address, known);
        }

        // New client, unknown prefix, large gap or a client ahead of the server.
        return new(ChunkStatus.Snapshot, state.Revision, state.Objects, Address);
    }

    private async Task<ChunkSnapshot> ReadAsync(CancellationToken token) =>
        await _repository.LoadAsync(Address.X, Address.Z, token).ConfigureAwait(false) ?? new(0, []);

    private ChunkStatus? Authorize(ChunkActor actor, ChunkAddress address, bool write)
    {
        if (actor.CharacterId == Guid.Empty || actor.WorldId != Address.World.WorldId ||
            (write && actor.CharacterId != _owner) || !_members.TryGetValue(actor.CharacterId, out var budget))
            return ChunkStatus.Denied;
        if (!budget.TryAcquire(_clock))
            return ChunkStatus.Throttled;
        if (address.X != Address.X || address.Z != Address.Z || address.World is null ||
            !Address.World.IsCompatibleWith(address.World))
            return ChunkStatus.Incompatible;
        return null;
    }

    private static PlacementResult? FindReceipt(ChunkSnapshot state, ChunkActor actor, PlaceObject command)
    {
        string id = command.MutationId.ToString("D");
        var receipt = state.Placements.FirstOrDefault(p => p.MutationId == id);
        if (receipt is null)
            return null;

        int offset = (int)(state.Revision - receipt.Revision);
        var item = state.Objects[state.Objects.Count - 1 - offset];
        if (receipt.CharacterId != actor.CharacterId.ToString("D") || receipt.Revision - 1 != command.ExpectedRevision ||
            item.PrefabId != command.PrefabId || item.LocalX != command.LocalX || item.LocalZ != command.LocalZ)
            return new(ChunkStatus.MutationIdReused);

        return new(ChunkStatus.Replayed, receipt.Revision, item.ObjectId);
    }

    private sealed class Budget
    {
        private readonly Lock _gate = new();
        private long _start;
        private int _used;

        public bool TryAcquire(TimeProvider clock)
        {
            lock (_gate)
            {
                long now = clock.GetTimestamp();
                if (_used == 0 || clock.GetElapsedTime(_start, now) >= TimeSpan.FromSeconds(1))
                {
                    _start = now;
                    _used = 0;
                }
                if (_used >= 16)
                    return false;
                _used++;
                return true;
            }
        }
    }
}
