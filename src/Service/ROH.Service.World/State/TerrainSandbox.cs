using ROH.StandardModels.World;

namespace ROH.Service.World.State;

// Single-chunk terrain plot with server-authoritative validation, idempotency and
// rate limits. Commands never alter the deterministic base tile in place.
public sealed class TerrainSandbox
{
    private readonly TerrainRepository _repository;
    private readonly TerrainTileState _baseState;
    private readonly Guid _owner;
    private readonly Budget _budget = new();
    private readonly TimeProvider _clock;

    public ChunkAddress Address { get; }

    public TerrainSandbox(TerrainRepository repository, int x, int z, Guid owner,
        TerrainTileState baseState, TimeProvider? clock = null)
    {
        if (repository == null)
            throw new ArgumentNullException(nameof(repository));
        if (owner == Guid.Empty)
            throw new ArgumentException("A plot owner is required.", nameof(owner));

        _repository = repository;
        _baseState = baseState ?? throw new ArgumentNullException(nameof(baseState));
        _owner = owner;
        Address = new(repository.World, x, z);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<TerrainPatchReceipt> ApplyAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (command == null)
            throw new ArgumentNullException(nameof(command));
        if (Authorize(actor, address) is { } error)
            return new(command.MutationId, error, 0);
        if (!TerrainPatchEngine.Validate(_baseState.Spec, command))
            return new(command.MutationId, TerrainPatchStatus.Invalid, 0);

        string inputHash = TerrainPatchEngine.HashCommand(command);
        TerrainRevision? stored = await _repository.LoadLatestAsync(Address.X, Address.Z, token)
            .ConfigureAwait(false);
        EnsureCompatibleSpec(stored);
        TerrainRevision? previous = await _repository.FindMutationAsync(Address.X, Address.Z,
            command.MutationId, token).ConfigureAwait(false);
        if (previous != null)
            return Replay(previous, actor, command, inputHash);

        long currentRevision = stored?.Revision ?? 0;
        if (currentRevision != command.ExpectedRevision)
            return new(command.MutationId, TerrainPatchStatus.Conflict, currentRevision);
        TerrainTileState currentState = stored?.State ?? _baseState;
        if (!TerrainPatchEngine.TryApply(currentState, command, out TerrainTileState? next))
            return new(command.MutationId, TerrainPatchStatus.Invalid, currentRevision);

        if (await _repository.TryAppendAsync(Address.X, Address.Z, currentRevision, command.MutationId,
            actor.CharacterId, rollback: false, targetRevision: null, inputHash, next!,
            _clock.GetUtcNow().UtcDateTime, token).ConfigureAwait(false))
            return new(command.MutationId, TerrainPatchStatus.Applied, currentRevision + 1);

        TerrainRevision? winner = await _repository.FindMutationAsync(Address.X, Address.Z,
            command.MutationId, token).ConfigureAwait(false);
        if (winner != null)
            return Replay(winner, actor, command, inputHash);
        TerrainRevision? latest = await _repository.LoadLatestAsync(Address.X, Address.Z, token)
            .ConfigureAwait(false);
        return new(command.MutationId, TerrainPatchStatus.Conflict, latest?.Revision ?? 0);
    }

    public async Task<TerrainPatchReceipt> RollbackAsync(ChunkActor actor, ChunkAddress address,
        TerrainRollbackCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (command == null)
            throw new ArgumentNullException(nameof(command));
        if (Authorize(actor, address) is { } error)
            return new(command.MutationId, error, 0);
        if (command.MutationId == Guid.Empty || command.ExpectedRevision <= 0 ||
            command.ExpectedRevision == long.MaxValue || command.TargetRevision < 0 ||
            command.TargetRevision >= command.ExpectedRevision)
            return new(command.MutationId, TerrainPatchStatus.Invalid, 0);

        TerrainRevision? stored = await _repository.LoadLatestAsync(Address.X, Address.Z, token)
            .ConfigureAwait(false);
        EnsureCompatibleSpec(stored);
        TerrainRevision? previous = await _repository.FindMutationAsync(Address.X, Address.Z,
            command.MutationId, token).ConfigureAwait(false);
        if (previous != null)
            return Replay(previous, actor, command);

        long currentRevision = stored?.Revision ?? 0;
        if (currentRevision != command.ExpectedRevision)
            return new(command.MutationId, TerrainPatchStatus.Conflict, currentRevision);

        TerrainTileState? targetState;
        if (command.TargetRevision == 0)
        {
            targetState = _baseState;
        }
        else
        {
            TerrainRevision? target = await _repository.LoadRevisionAsync(Address.X, Address.Z,
                command.TargetRevision, token).ConfigureAwait(false);
            if (target == null)
                return new(command.MutationId, TerrainPatchStatus.TargetNotFound, currentRevision);
            targetState = target.State;
        }
        if (!stored!.State.Spec.IsCompatibleWith(targetState.Spec))
            throw new InvalidDataException("Terrain revision spec does not match the chunk.");

        if (await _repository.TryAppendAsync(Address.X, Address.Z, currentRevision, command.MutationId,
            actor.CharacterId, rollback: true, targetRevision: command.TargetRevision, string.Empty,
            targetState.Clone(), _clock.GetUtcNow().UtcDateTime, token).ConfigureAwait(false))
            return new(command.MutationId, TerrainPatchStatus.Applied, currentRevision + 1);

        TerrainRevision? winner = await _repository.FindMutationAsync(Address.X, Address.Z,
            command.MutationId, token).ConfigureAwait(false);
        if (winner != null)
            return Replay(winner, actor, command);
        TerrainRevision? latest = await _repository.LoadLatestAsync(Address.X, Address.Z, token)
            .ConfigureAwait(false);
        return new(command.MutationId, TerrainPatchStatus.Conflict, latest?.Revision ?? 0);
    }

    private TerrainPatchStatus? Authorize(ChunkActor actor, ChunkAddress address)
    {
        if (actor.CharacterId == Guid.Empty || actor.WorldId != Address.World.WorldId ||
            actor.CharacterId != _owner)
            return TerrainPatchStatus.Denied;
        if (!_budget.TryAcquire(_clock))
            return TerrainPatchStatus.Throttled;
        if (address.X != Address.X || address.Z != Address.Z || address.World == null ||
            !Address.World.IsCompatibleWith(address.World))
            return TerrainPatchStatus.Incompatible;
        return null;
    }

    private void EnsureCompatibleSpec(TerrainRevision? stored)
    {
        if (stored != null && !_baseState.Spec.IsCompatibleWith(stored.State.Spec))
            throw new InvalidDataException("Stored terrain spec does not match the base chunk.");
    }

    private TerrainPatchReceipt Replay(TerrainRevision previous, ChunkActor actor,
        TerrainPatchCommand command, string inputHash)
    {
        if (previous.Kind != "patch" || previous.CharacterId != actor.CharacterId.ToString("D") ||
            previous.ExpectedRevision != command.ExpectedRevision || previous.InputHash != inputHash)
            return new(command.MutationId, TerrainPatchStatus.MutationIdReused, previous.Revision);
        return new(command.MutationId, TerrainPatchStatus.Replayed, previous.Revision);
    }

    private TerrainPatchReceipt Replay(TerrainRevision previous, ChunkActor actor,
        TerrainRollbackCommand command)
    {
        if (previous.Kind != "rollback" || previous.CharacterId != actor.CharacterId.ToString("D") ||
            previous.ExpectedRevision != command.ExpectedRevision ||
            previous.TargetRevision != command.TargetRevision)
            return new(command.MutationId, TerrainPatchStatus.MutationIdReused, previous.Revision);
        return new(command.MutationId, TerrainPatchStatus.Replayed, previous.Revision);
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
