using MessagePack;

using System;

namespace Assets.Scripts.World
{
    // Development sandbox events and MessagePack payloads. The Gateway only handles
    // these events when the development chunk sandbox is explicitly enabled.
    public static class ChunkWireCodec
    {
        public const string SyncEvent = "Smoke.Sync";
        public const string PageEvent = "Smoke.Page";

        private const int MaximumPayloadBytes = 64 * 1024;
        private static readonly MessagePackSerializerOptions Options =
            MessagePackSerializerOptions.Standard.WithSecurity(MessagePackSecurity.UntrustedData);

        public static byte[] EncodeSyncRequest(ChunkSyncRequestData request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (request.RequestId == Guid.Empty)
                throw new ArgumentException("Missing request ID.", nameof(request));

            ChunkWorldInfo world = request.World;
            var wire = new ChunkWireSyncRequest
            {
                RequestId = request.RequestId,
                World = new ChunkWireManifest
                {
                    WorldId = world.WorldId,
                    BaseVersion = world.BaseVersion,
                    GeneratorVersion = world.GeneratorVersion,
                    Seed = world.Seed,
                    ChunkSizeMeters = world.ChunkSizeMeters,
                    CatalogVersion = world.CatalogVersion
                },
                X = request.X,
                Z = request.Z,
                KnownRevision = request.KnownRevision
            };
            return MessagePackSerializer.Serialize(wire, Options);
        }

        public static bool TryDecodePage(byte[] payload, out ChunkPageData page)
        {
            page = null!;
            if (payload == null || payload.Length == 0 || payload.Length > MaximumPayloadBytes)
                return false;

            try
            {
                ChunkWirePage? wire = MessagePackSerializer.Deserialize<ChunkWirePage>(payload, Options, out int consumed);
                if (wire == null || consumed != payload.Length || wire.Objects == null)
                    return false;

                var objects = new ChunkPiece[wire.Objects.Length];
                for (int i = 0; i < wire.Objects.Length; i++)
                {
                    ChunkWireObject? item = wire.Objects[i];
                    if (item == null || string.IsNullOrEmpty(item.PrefabId) ||
                        !Guid.TryParseExact(item.ObjectId, "D", out Guid id) || id == Guid.Empty)
                        return false;
                    objects[i] = new ChunkPiece(id, item.PrefabId, item.LocalX, item.Y, item.LocalZ);
                }

                page = new ChunkPageData(wire.RequestId, (ChunkUpdateStatus)wire.Status, wire.FromRevision,
                    wire.Revision, wire.Offset, wire.Total, objects);
                return true;
            }
            catch (MessagePackSerializationException)
            {
                return false;
            }
        }
    }
}
