using ROH.Service.World.State;
using ROH.StandardModels.World;

using System.Net.WebSockets;

namespace ROH.Gateway.Realtime;

// Development host only. Call after the Gateway has restored the session's world.
public sealed class RealtimeChunkSandbox(IRealtimeSessionRegistry sessions, ChunkSandbox sandbox)
{
    public Task<PlacementResult> PlaceAsync(RealtimeClientSession session, ChunkAddress address,
        PlaceObject command, CancellationToken token) =>
        CurrentActor(session) is { } actor
            ? sandbox.PlaceAsync(actor, address, command, token)
            : Task.FromResult(new PlacementResult(ChunkStatus.Denied));

    public Task<ChunkUpdate> SyncAsync(RealtimeClientSession session, ChunkAddress address,
        long? knownRevision, CancellationToken token) =>
        CurrentActor(session) is { } actor
            ? sandbox.SyncAsync(actor, address, knownRevision, token)
            : Task.FromResult(new ChunkUpdate(ChunkStatus.Denied, 0, []));

    private ChunkActor? CurrentActor(RealtimeClientSession session) =>
        sessions.IsCurrent(session) && session.Socket.State == WebSocketState.Open &&
        Guid.TryParseExact(session.CharacterId, "D", out Guid id)
            ? new(id, session.WorldId)
            : null;
}
