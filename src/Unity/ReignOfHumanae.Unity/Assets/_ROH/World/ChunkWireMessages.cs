using MessagePack;

using System;

namespace Assets.Scripts.World
{
    // Wire shapes mirror ROH.StandardModels.World.ChunkMessages with fixed keys.
    [MessagePackObject]
    public sealed class ChunkWireManifest
    {
        [Key(0)] public string WorldId = "";
        [Key(1)] public int BaseVersion;
        [Key(2)] public int GeneratorVersion;
        [Key(3)] public int Seed;
        [Key(4)] public int ChunkSizeMeters;
        [Key(5)] public int CatalogVersion;
    }

    [MessagePackObject]
    public sealed class ChunkWireSyncRequest
    {
        [Key(0)] public Guid RequestId;
        [Key(1)] public ChunkWireManifest World = new ChunkWireManifest();
        [Key(2)] public int X;
        [Key(3)] public int Z;
        [Key(4)] public long? KnownRevision;
    }

    [MessagePackObject]
    public sealed class ChunkWireObject
    {
        [Key(0)] public string ObjectId = "";
        [Key(1)] public string PrefabId = "";
        [Key(2)] public double LocalX;
        [Key(3)] public double Y;
        [Key(4)] public double LocalZ;
    }

    [MessagePackObject]
    public sealed class ChunkWirePage
    {
        [Key(0)] public Guid RequestId;
        [Key(1)] public int Status;
        [Key(2)] public long? FromRevision;
        [Key(3)] public long Revision;
        [Key(4)] public int Offset;
        [Key(5)] public int Total;
        [Key(6)] public ChunkWireObject[] Objects = Array.Empty<ChunkWireObject>();
    }
}
