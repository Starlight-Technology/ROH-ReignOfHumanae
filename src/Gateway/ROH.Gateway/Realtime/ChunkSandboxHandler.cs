using MessagePack;

using ROH.Contracts.WebSocket;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Gateway.Realtime;

// Development sandbox transport. Registered only when the Gateway runs in
// Development with an explicitly enabled and validated ChunkSandbox section.
public sealed class ChunkSandboxHandler(RealtimeChunkSandbox chunks, IRealtimeSessionRegistry sessions,
    WorldActionHandler? buildings = null)
    : IRealtimeSandboxHandler
{
    public const string Sync = "Smoke.Sync";
    public const string Place = "Smoke.Place";
    public const string Receipt = "Smoke.Receipt";
    public const string Page = "Smoke.Page";
    public const int PageSize = ChunkTransfer.MaxPageObjects;
    public const int MaximumMessageBytes = 64 * 1024;

    public async Task HandleAsync(RealtimeClientSession session, RealtimeEnvelope envelope, CancellationToken token)
    {
        if (envelope.Type == Place)
        {
            var request = SandboxMessagePack.Decode<ChunkPlaceRequest>(envelope.Payload, 8);
            var result = request is null
                ? new PlacementResult(ChunkStatus.Invalid)
                : buildings?.IsBuildingChunk(request.X, request.Z) == true
                    ? new PlacementResult(ChunkStatus.Denied)
                    : await chunks.PlaceAsync(session, new(request.World, request.X, request.Z),
                        new(request.MutationId, request.ExpectedRevision, request.PrefabId, request.LocalX, request.LocalZ), token);
            await ReplyAsync(session, Receipt, new ChunkPlacementReceipt(request?.MutationId ?? Guid.Empty,
                result.Status, result.Revision, result.ObjectId), token);
        }
        else if (envelope.Type == Sync)
        {
            var request = SandboxMessagePack.Decode<ChunkSyncRequest>(envelope.Payload, 5);
            var update = request is null || request.RequestId == Guid.Empty
                ? new ChunkUpdate(ChunkStatus.Invalid, 0, [])
                : buildings?.IsBuildingChunk(request.X, request.Z) == true
                    ? await buildings.SyncBuildingsAsync(session, request, token)
                    : await chunks.SyncAsync(session, new(request.World, request.X, request.Z), request.KnownRevision, token);

            // Page a single read. A concurrent placement must never change the revision mid-transfer.
            foreach (var page in Pages(request?.RequestId ?? Guid.Empty, update))
            {
                if (!sessions.IsCurrent(session))
                    return;
                await ReplyAsync(session, Page, page, token);
            }
        }
    }

    public static IEnumerable<ChunkPage> Pages(Guid id, ChunkUpdate update)
    {
        int total = update.Objects.Count;
        for (int offset = 0; offset == 0 || offset < total; offset += PageSize)
        {
            var objects = new ChunkWireObject[Math.Min(PageSize, total - offset)];
            for (int i = 0; i < objects.Length; i++)
            {
                var item = update.Objects[offset + i];
                objects[i] = new(item.ObjectId, item.PrefabId, item.LocalX, item.Y, item.LocalZ);
            }
            yield return new(id, update.Status, update.FromRevision, update.Revision, offset, total, objects);
        }
    }

    private static Task ReplyAsync<T>(RealtimeClientSession session, string type, T value, CancellationToken token)
    {
        RealtimeEnvelope reply = new() { Type = type, Payload = MessagePackSerializer.Serialize(value) };
        if (MessagePackSerializer.Serialize(reply).Length > MaximumMessageBytes)
            throw new InvalidDataException("Chunk response exceeds the client's message limit.");
        return session.SendAsync(reply, token);
    }
}
