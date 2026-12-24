using System.Net.WebSockets;

using MessagePack;

using ROH.Contracts.WebSocket;
using ROH.Service.World.State;
using ROH.StandardModels.World;

using Events = ROH.StandardModels.World.WorldActionEventTypes;

namespace ROH.Gateway.Realtime;

// One instance per isolated world. Serialize read/modify/write operations across
// sockets, but never hold the gate while waiting for a slow client's send.
public sealed class WorldActionHandler(WorldActionService actions, IRealtimeSessionRegistry sessions,
    int buildingChunkX, int buildingChunkZ)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static bool Handles(string type) => type is
        Events.BuildingPreview or Events.BuildingExecute or Events.CombatAttack or
        Events.CharacterState or Events.AcceptQuest or Events.TurnInQuest or Events.EquipItem;

    internal bool IsBuildingChunk(int x, int z) => x == buildingChunkX && z == buildingChunkZ;

    public async Task<ChunkUpdate> SyncBuildingsAsync(RealtimeClientSession session,
        ChunkSyncRequest request, CancellationToken token)
    {
        if (!IsActive(session) || !Guid.TryParseExact(session.CharacterId, "D", out var actor) ||
            !actions.AllowsPlayer(actor, session.WorldId) || !IsBuildingChunk(request.X, request.Z))
            return new(ChunkStatus.Denied, 0, []);
        if (!session.WorldActionRateLimiter.TryAcquire(out _))
            return new(ChunkStatus.Throttled, 0, []);

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!IsActive(session))
                return new(ChunkStatus.Denied, 0, []);
            return await actions.ReadBuildingChunkAsync(request, token).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task HandleAsync(RealtimeClientSession session, RealtimeEnvelope request, CancellationToken token)
    {
        if (!Handles(request.Type) || !IsActive(session))
            return;

        RealtimeEnvelope response;
        if (!session.WorldActionRateLimiter.TryAcquire(out _))
            response = Error(request.Type, "Too many world actions.");
        else if (!Guid.TryParseExact(session.CharacterId, "D", out var actor) ||
            !actions.AllowsPlayer(actor, session.WorldId) || session.AcceptedTransform is not { } position)
            response = Error(request.Type, "World actions unavailable for this session.");
        else
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!IsActive(session))
                    return;
                response = await DispatchAsync(actor, session.WorldId, position, request, token).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        if (MessagePackSerializer.Serialize(response).Length > ChunkSandboxHandler.MaximumMessageBytes)
            response = Error(request.Type, "World response exceeds the message limit.");
        if (IsActive(session))
            await session.SendAsync(response, token).ConfigureAwait(false);
    }

    private bool IsActive(RealtimeClientSession session) =>
        session.Socket.State == WebSocketState.Open && sessions.IsCurrent(session);

    private async Task<RealtimeEnvelope> DispatchAsync(Guid actor, string world, RealtimePlayerTransform position,
        RealtimeEnvelope request, CancellationToken token)
    {
        switch (request.Type)
        {
            case Events.BuildingPreview:
            case Events.BuildingExecute:
                var command = SandboxMessagePack.Decode<BuildingCommand>(request.Payload, 11);
                if (command is not { Type: BuildingCommandType.Place, TargetStructureId: null,
                    PrefabId.Length: > 0 and <= 64, ExpectedRevision: >= 0 and < WorldManifest.MaxChunkObjects,
                    RotationDegrees: 0, Y: 0 } || command.MutationId == Guid.Empty ||
                    !IsBuildingChunk(command.ChunkX, command.ChunkZ))
                    break;
                return request.Type == Events.BuildingPreview
                    ? Reply(Events.BuildingPreviewResult,
                        await actions.PreviewBuildingAsync(actor, world, position, command, token).ConfigureAwait(false))
                    : Reply(Events.BuildingReceipt,
                        await actions.ExecuteBuildingAsync(actor, world, position, command, token).ConfigureAwait(false));

            case Events.CombatAttack:
                var attack = SandboxMessagePack.Decode<WorldAttackRequest>(request.Payload, 2);
                if (attack is null)
                    break;
                return Reply(Events.CombatResult, await actions.AttackAsync(actor, world, position,
                    attack.MutationId, attack.CreatureId, token).ConfigureAwait(false));

            case Events.CharacterState when request.Payload is [0x90]:
                return Reply(Events.CharacterStateResult,
                    await actions.GetCharacterStateAsync(actor, world, token).ConfigureAwait(false));

            case Events.AcceptQuest:
            case Events.TurnInQuest:
                var quest = SandboxMessagePack.Decode<WorldQuestRequest>(request.Payload, 1);
                if (quest is null)
                    break;
                return Reply(Events.ActionStatus, request.Type == Events.AcceptQuest
                    ? await actions.AcceptQuestAsync(actor, world, quest.QuestId, token).ConfigureAwait(false)
                    : await actions.TurnInQuestAsync(actor, world, quest.QuestId, token).ConfigureAwait(false));

            case Events.EquipItem:
                var item = SandboxMessagePack.Decode<WorldItemRequest>(request.Payload, 1);
                if (item is null)
                    break;
                return Reply(Events.ActionStatus,
                    await actions.EquipItemAsync(actor, world, item.ItemId, token).ConfigureAwait(false));
        }

        return Error(request.Type, "Invalid world action.");
    }

    private static RealtimeEnvelope Error(string type, string reason) =>
        Reply(Events.ActionStatus, new WorldActionStatus(type, false, reason));

    private static RealtimeEnvelope Reply<T>(string type, T payload) =>
        new() { Type = type, Payload = MessagePackSerializer.Serialize(payload) };
}
