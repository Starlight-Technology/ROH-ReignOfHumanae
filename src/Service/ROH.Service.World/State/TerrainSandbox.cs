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
    public TerrainPatchSpec BaseSpec => _baseState.Spec;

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

    public Task<TerrainPatchReceipt> ApplyAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, CancellationToken token) =>
        ApplyCoreAsync(actor, address, command, null, null, token);

    internal Task<TerrainPatchReceipt> ApplyPlannedAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, string planId, int stepIndex, CancellationToken token)
    {
        if (command == null)
            throw new ArgumentNullException(nameof(command));
        if (string.IsNullOrWhiteSpace(planId) || planId.Length > 64 || stepIndex < 0)
            return Task.FromResult(new TerrainPatchReceipt(command.MutationId, TerrainPatchStatus.Invalid, 0));
        return ApplyCoreAsync(actor, address, command, planId, stepIndex, token);
    }

    private async Task<TerrainPatchReceipt> ApplyCoreAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, string? planId, int? planStepIndex, CancellationToken token)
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
            return Replay(previous, actor, command, inputHash, planId, planStepIndex);

        long currentRevision = stored?.Revision ?? 0;
        if (currentRevision != command.ExpectedRevision)
            return new(command.MutationId, TerrainPatchStatus.Conflict, currentRevision);
        TerrainTileState currentState = stored?.State ?? _baseState;
        if (!TerrainPatchEngine.TryApply(currentState, command, out TerrainTileState? next))
            return new(command.MutationId, TerrainPatchStatus.Invalid, currentRevision);

        if (await _repository.TryAppendAsync(Address.X, Address.Z, currentRevision, command.MutationId,
            actor.CharacterId, rollback: false, targetRevision: null, inputHash, next!,
            _clock.GetUtcNow().UtcDateTime, token, planId, planStepIndex).ConfigureAwait(false))
            return new(command.MutationId, TerrainPatchStatus.Applied, currentRevision + 1);

        TerrainRevision? winner = await _repository.FindMutationAsync(Address.X, Address.Z,
            command.MutationId, token).ConfigureAwait(false);
        if (winner != null)
            return Replay(winner, actor, command, inputHash, planId, planStepIndex);
        TerrainRevision? latest = await _repository.LoadLatestAsync(Address.X, Address.Z, token)
            .ConfigureAwait(false);
        return new(command.MutationId, TerrainPatchStatus.Conflict, latest?.Revision ?? 0);
    }

    public Task<TerrainPatchReceipt> PreviewAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, CancellationToken token) =>
        PreviewCoreAsync(actor, address, command, null, null, token);

    internal Task<TerrainPatchReceipt> PreviewPlannedAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, string planId, int stepIndex, CancellationToken token)
    {
        if (command == null)
            throw new ArgumentNullException(nameof(command));
        if (string.IsNullOrWhiteSpace(planId) || planId.Length > 64 || stepIndex < 0)
            return Task.FromResult(new TerrainPatchReceipt(command.MutationId, TerrainPatchStatus.Invalid, 0));
        return PreviewCoreAsync(actor, address, command, planId, stepIndex, token);
    }

    private async Task<TerrainPatchReceipt> PreviewCoreAsync(ChunkActor actor, ChunkAddress address,
        TerrainPatchCommand command, string? planId, int? planStepIndex, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (command == null)
            throw new ArgumentNullException(nameof(command));
        if (AuthorizeIdentity(actor) is { } identityError)
            return new(command.MutationId, identityError, 0);
        if (AuthorizeAddress(address) is { } addressError)
            return new(command.MutationId, addressError, 0);
        if (!TerrainPatchEngine.Validate(_baseState.Spec, command))
            return new(command.MutationId, TerrainPatchStatus.Invalid, 0);

        string inputHash = TerrainPatchEngine.HashCommand(command);
        TerrainRevision? stored = await _repository.LoadLatestAsync(Address.X, Address.Z, token)
            .ConfigureAwait(false);
        EnsureCompatibleSpec(stored);
        long currentRevision = stored?.Revision ?? 0;
        TerrainRevision? previous = await _repository.FindMutationAsync(Address.X, Address.Z,
            command.MutationId, token).ConfigureAwait(false);
        if (previous != null)
            return Replay(previous, actor, command, inputHash, planId, planStepIndex);
        if (currentRevision != command.ExpectedRevision)
            return new(command.MutationId, TerrainPatchStatus.Conflict, currentRevision);
        if (!TerrainPatchEngine.TryApply(stored?.State ?? _baseState, command, out _))
            return new(command.MutationId, TerrainPatchStatus.Invalid, currentRevision);
        return new(command.MutationId, TerrainPatchStatus.PreviewApproved, currentRevision);
    }

    internal Task<TerrainRevision?> FindMutationAsync(Guid mutationId, CancellationToken token) =>
        _repository.FindMutationAsync(Address.X, Address.Z, mutationId, token);

    internal async Task<long> GetLatestRevisionAsync(CancellationToken token) =>
        (await _repository.LoadLatestAsync(Address.X, Address.Z, token).ConfigureAwait(false))?.Revision ?? 0;

    internal Task<IReadOnlyList<TerrainRevision>> ListPlanMutationsAsync(Guid architectId, string planId,
        CancellationToken token) =>
        _repository.ListPlanMutationsAsync(Address.X, Address.Z, architectId, planId, token);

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
        if (AuthorizeIdentity(actor) is { } identityError)
            return identityError;
        if (!_budget.TryAcquire(_clock))
            return TerrainPatchStatus.Throttled;
        return AuthorizeAddress(address);
    }

    private TerrainPatchStatus? AuthorizeIdentity(ChunkActor actor)
    {
        if (actor.CharacterId == Guid.Empty || actor.WorldId != Address.World.WorldId ||
            actor.CharacterId != _owner)
            return TerrainPatchStatus.Denied;
        return null;
    }

    private TerrainPatchStatus? AuthorizeAddress(ChunkAddress? address)
    {
        if (address is null || address.X != Address.X || address.Z != Address.Z || address.World == null ||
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
        TerrainPatchCommand command, string inputHash, string? planId, int? planStepIndex)
    {
        if (previous.Kind != "patch" || previous.CharacterId != actor.CharacterId.ToString("D") ||
            previous.ExpectedRevision != command.ExpectedRevision || previous.InputHash != inputHash ||
            previous.PlanId != planId || previous.PlanStepIndex != planStepIndex)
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
