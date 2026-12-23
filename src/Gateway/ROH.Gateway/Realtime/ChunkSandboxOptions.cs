using MongoDB.Driver;

using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Gateway.Realtime;

// Development-only plot configuration. Nothing here is enabled in Production.
public sealed class ChunkSandboxOptions
{
    public bool Enabled { get; set; }
    public string WorldId { get; set; } = "dev-sandbox";
    public int BaseVersion { get; set; } = 1;
    public int GeneratorVersion { get; set; } = 1;
    public int Seed { get; set; } = 42;
    public int ChunkSizeMeters { get; set; } = 256;
    public int CatalogVersion { get; set; } = 1;
    public int X { get; set; }
    public int Z { get; set; }
    public string OwnerCharacterId { get; set; } = string.Empty;
    public string[] ReaderCharacterIds { get; set; } = [];
    public ChunkSandboxPrefabOptions[] Prefabs { get; set; } = [];

    public bool ShouldEnable(bool isDevelopment) => isDevelopment && Enabled;

    public void Validate()
    {
        _ = CreateWorld();
        _ = CreateCatalog();
        if (!Guid.TryParseExact(OwnerCharacterId, "D", out _))
            throw new InvalidOperationException("ChunkSandbox.OwnerCharacterId must be a character GUID.");
        foreach (string reader in ReaderCharacterIds ?? [])
            if (!Guid.TryParseExact(reader, "D", out _))
                throw new InvalidOperationException("ChunkSandbox.ReaderCharacterIds must contain character GUIDs.");
    }

    public ChunkSandbox CreateSandbox(IMongoDatabase database)
    {
        Validate();
        Guid owner = Guid.ParseExact(OwnerCharacterId, "D");
        Guid[] readers = (ReaderCharacterIds ?? []).Select(reader => Guid.ParseExact(reader, "D")).ToArray();
        ChunkRepository repository = new(database, CreateWorld(), CreateCatalog());
        return new ChunkSandbox(repository, X, Z, owner, readers);
    }

    private WorldManifest CreateWorld() =>
        new(WorldId, BaseVersion, GeneratorVersion, Seed, ChunkSizeMeters, CatalogVersion);

    private PrefabCatalog CreateCatalog()
    {
        if (Prefabs is not { Length: > 0 })
            throw new InvalidOperationException("ChunkSandbox.Prefabs must define at least one approved prefab.");
        return new PrefabCatalog(CatalogVersion, Prefabs.Select(prefab =>
            new PrefabDefinition(prefab.Id, prefab.Width, prefab.Height, prefab.Depth)).ToArray());
    }
}

public sealed class ChunkSandboxPrefabOptions
{
    public string Id { get; set; } = string.Empty;
    public float Width { get; set; }
    public float Height { get; set; }
    public float Depth { get; set; }
}
