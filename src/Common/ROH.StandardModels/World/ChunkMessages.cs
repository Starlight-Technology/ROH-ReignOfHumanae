using MessagePack;

using System;

namespace ROH.StandardModels.World
{
    public enum ChunkStatus
    {
        Denied, Invalid, Throttled, Incompatible, Conflict, MutationIdReused, Occupied, Full,
        Applied, Replayed, Snapshot, Delta, Unchanged
    }

    // Development sandbox messages. The Gateway only handles them when the
    // development chunk sandbox is explicitly enabled and configured.
    [MessagePackObject]
    public sealed class ChunkSyncRequest
    {
        [Key(0)] public Guid RequestId { get; }
        [Key(1)] public WorldManifest World { get; }
        [Key(2)] public int X { get; }
        [Key(3)] public int Z { get; }
        [Key(4)] public long? KnownRevision { get; }

        public ChunkSyncRequest(Guid requestId, WorldManifest world, int x, int z, long? knownRevision)
        {
            RequestId = requestId;
            World = world;
            X = x;
            Z = z;
            KnownRevision = knownRevision;
        }
    }

    [MessagePackObject]
    public sealed class ChunkPlaceRequest
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public WorldManifest World { get; }
        [Key(2)] public int X { get; }
        [Key(3)] public int Z { get; }
        [Key(4)] public long ExpectedRevision { get; }
        [Key(5)] public string PrefabId { get; }
        [Key(6)] public double LocalX { get; }
        [Key(7)] public double LocalZ { get; }

        public ChunkPlaceRequest(Guid mutationId, WorldManifest world, int x, int z, long expectedRevision,
            string prefabId, double localX, double localZ)
        {
            MutationId = mutationId;
            World = world;
            X = x;
            Z = z;
            ExpectedRevision = expectedRevision;
            PrefabId = prefabId;
            LocalX = localX;
            LocalZ = localZ;
        }
    }

    [MessagePackObject]
    public sealed class ChunkPlacementReceipt
    {
        [Key(0)] public Guid MutationId { get; }
        [Key(1)] public ChunkStatus Status { get; }
        [Key(2)] public long? Revision { get; }
        [Key(3)] public string? ObjectId { get; }

        public ChunkPlacementReceipt(Guid mutationId, ChunkStatus status, long? revision, string? objectId)
        {
            MutationId = mutationId;
            Status = status;
            Revision = revision;
            ObjectId = objectId;
        }
    }

    [MessagePackObject]
    public sealed class ChunkWireObject : IChunkObject, IEquatable<ChunkWireObject>
    {
        [Key(0)] public string ObjectId { get; }
        [Key(1)] public string PrefabId { get; }
        [Key(2)] public double LocalX { get; }
        [Key(3)] public double Y { get; }
        [Key(4)] public double LocalZ { get; }

        public ChunkWireObject(string objectId, string prefabId, double localX, double y, double localZ)
        {
            ObjectId = objectId;
            PrefabId = prefabId;
            LocalX = localX;
            Y = y;
            LocalZ = localZ;
        }

        public bool Equals(ChunkWireObject? other) =>
            !(other is null) && ObjectId == other.ObjectId && PrefabId == other.PrefabId &&
            LocalX == other.LocalX && Y == other.Y && LocalZ == other.LocalZ;

        public override bool Equals(object? obj) => Equals(obj as ChunkWireObject);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = ObjectId.GetHashCode();
                hash = hash * 31 + PrefabId.GetHashCode();
                hash = hash * 31 + LocalX.GetHashCode();
                hash = hash * 31 + Y.GetHashCode();
                return hash * 31 + LocalZ.GetHashCode();
            }
        }
    }

    [MessagePackObject]
    public sealed class ChunkPage
    {
        [Key(0)] public Guid RequestId { get; }
        [Key(1)] public ChunkStatus Status { get; }
        [Key(2)] public long? FromRevision { get; }
        [Key(3)] public long Revision { get; }
        [Key(4)] public int Offset { get; }
        [Key(5)] public int Total { get; }
        [Key(6)] public ChunkWireObject[] Objects { get; }

        public ChunkPage(Guid requestId, ChunkStatus status, long? fromRevision, long revision,
            int offset, int total, ChunkWireObject[] objects)
        {
            RequestId = requestId;
            Status = status;
            FromRevision = fromRevision;
            Revision = revision;
            Offset = offset;
            Total = total;
            Objects = objects;
        }
    }
}
