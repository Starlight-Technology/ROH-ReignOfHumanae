using MessagePack;

using ROH.Contracts.WebSocket;
using ROH.Gateway.Realtime;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.Realtime;

// Test-only message shapes. No additions to the public event catalog.
[MessagePackObject]
public sealed record SmokeSync(
    [property: Key(0)] Guid RequestId, [property: Key(1)] WorldManifest World,
    [property: Key(2)] int X, [property: Key(3)] int Z, [property: Key(4)] long? KnownRevision);

[MessagePackObject]
public sealed record SmokePlace(
    [property: Key(0)] Guid MutationId, [property: Key(1)] WorldManifest World,
    [property: Key(2)] int X, [property: Key(3)] int Z, [property: Key(4)] long ExpectedRevision,
    [property: Key(5)] string PrefabId, [property: Key(6)] double LocalX, [property: Key(7)] double LocalZ);

[MessagePackObject]
public sealed record SmokeReceipt(
    [property: Key(0)] Guid MutationId, [property: Key(1)] ChunkStatus Status,
    [property: Key(2)] long? Revision, [property: Key(3)] string? ObjectId);

[MessagePackObject]
public sealed record SmokeObject(
    [property: Key(0)] string ObjectId, [property: Key(1)] string PrefabId, [property: Key(2)] double LocalX,
    [property: Key(3)] double Y, [property: Key(4)] double LocalZ) : IChunkObject;

[MessagePackObject]
public sealed record SmokePage(
    [property: Key(0)] Guid RequestId, [property: Key(1)] ChunkStatus Status,
    [property: Key(2)] long? FromRevision, [property: Key(3)] long Revision,
    [property: Key(4)] int Offset, [property: Key(5)] int Total, [property: Key(6)] SmokeObject[] Objects);

internal sealed class ChunkSmokeTransport(RealtimeChunkSandbox chunks, IRealtimeSessionRegistry sessions)
    : IRealtimeSandboxHandler
{
    internal const string Sync = "Smoke.Sync";
    internal const string Place = "Smoke.Place";
    internal const string Receipt = "Smoke.Receipt";
    internal const string Page = "Smoke.Page";
    internal const int PageSize = ChunkTransfer.MaxPageObjects;
    private static readonly MessagePackSerializerOptions Options =
        MessagePackSerializerOptions.Standard.WithSecurity(MessagePackSecurity.UntrustedData);

    public async Task HandleAsync(RealtimeClientSession session, RealtimeEnvelope envelope, CancellationToken token)
    {
        if (envelope.Type == Place)
        {
            var request = Decode<SmokePlace>(envelope.Payload, 8);
            var result = request is null
                ? new PlacementResult(ChunkStatus.Invalid)
                : await chunks.PlaceAsync(session, new(request.World, request.X, request.Z),
                    new(request.MutationId, request.ExpectedRevision, request.PrefabId, request.LocalX, request.LocalZ), token);
            await ReplyAsync(session, Receipt, new SmokeReceipt(request?.MutationId ?? Guid.Empty, result.Status,
                result.Revision, result.ObjectId), token);
        }
        else if (envelope.Type == Sync)
        {
            var request = Decode<SmokeSync>(envelope.Payload, 5);
            var update = request is null || request.RequestId == Guid.Empty
                ? new ChunkUpdate(ChunkStatus.Invalid, 0, [])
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

    internal static IEnumerable<SmokePage> Pages(Guid id, ChunkUpdate update)
    {
        int total = update.Objects.Count;
        for (int offset = 0; offset == 0 || offset < total; offset += PageSize)
        {
            var objects = new SmokeObject[Math.Min(PageSize, total - offset)];
            for (int i = 0; i < objects.Length; i++)
            {
                var item = update.Objects[offset + i];
                objects[i] = new(item.ObjectId, item.PrefabId, item.LocalX, item.Y, item.LocalZ);
            }
            yield return new(id, update.Status, update.FromRevision, update.Revision, offset, total, objects);
        }
    }

    private static T? Decode<T>(byte[] payload, int fields) where T : class
    {
        // Both test requests use a fixed-size MessagePack array with fewer than 16 fields.
        if (payload is not { Length: > 0 and <= 1024 } || payload[0] != 0x90 + fields)
            return null;
        try
        {
            var value = MessagePackSerializer.Deserialize<T>(payload, Options, out int consumed);
            return consumed == payload.Length ? value : null;
        }
        catch (MessagePackSerializationException)
        {
            return null;
        }
    }

    private static Task ReplyAsync<T>(RealtimeClientSession session, string type, T value, CancellationToken token)
    {
        RealtimeEnvelope reply = new() { Type = type, Payload = MessagePackSerializer.Serialize(value) };
        if (MessagePackSerializer.Serialize(reply).Length > 64 * 1024)
            throw new InvalidDataException("Chunk response exceeds the smoke client's message limit.");
        return session.SendAsync(reply, token);
    }
}
