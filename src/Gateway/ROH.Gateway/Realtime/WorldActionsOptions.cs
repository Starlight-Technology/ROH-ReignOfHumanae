using MongoDB.Driver;

using ROH.Service.World.Building;
using ROH.Service.World.Gameplay;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Gateway.Realtime;

// Development-only world-action transport configuration. Nothing here is
// enabled in Production; the Gateway ignores World.* events without a handler.
public sealed class WorldActionsOptions
{
    public bool Enabled { get; set; }
    public string WorldId { get; set; } = "dev-world";
    public int BaseVersion { get; set; } = 1;
    public int GeneratorVersion { get; set; } = 1;
    public int Seed { get; set; } = 42;
    public int ChunkSizeMeters { get; set; } = 256;
    public int CatalogVersion { get; set; } = 1;
    public string[] PlayerCharacterIds { get; set; } = [];
    public string[] AdminCharacterIds { get; set; } = [];
    public bool SeedDevelopmentContent { get; set; } = true;
    public Dictionary<string, long> StartingResources { get; set; } = new(StringComparer.Ordinal)
    {
        ["wood"] = 500,
        ["stone"] = 500
    };
    public WorldActionClaimOptions[] Claims { get; set; } = [];
    public WorldActionCreatureOptions[] Creatures { get; set; } =
    [
        new WorldActionCreatureOptions { Id = "dev-crawler-1", TypeId = "frontier_crawler", X = 2 },
        new WorldActionCreatureOptions { Id = "dev-crawler-2", TypeId = "frontier_crawler", X = -2 }
    ];
    public WorldActionTerrainOptions Terrain { get; set; } = new();

    public bool ShouldEnable(bool isDevelopment) => isDevelopment && Enabled;

    public WorldActionService CreateService(IMongoDatabase database, TimeProvider? clock = null)
    {
        Validate();
        if (database == null)
            throw new ArgumentNullException(nameof(database));

        WorldManifest world = CreateWorld();
        TerrainSandbox? terrain = Terrain.Enabled
            ? new TerrainSandbox(new TerrainRepository(database, world), Terrain.X, Terrain.Z,
                Guid.ParseExact(Terrain.OwnerCharacterId, "D"), Terrain.CreateBaseState(), clock)
            : null;
        return new WorldActionService(this, new MongoBuildingStore(database, useTransactions: true),
            new MongoGameplayStore(database, useTransactions: true), terrain, clock);
    }

    public void Validate()
    {
        _ = CreateWorld();
        if (Enabled && PlayerCharacterIds is not { Length: > 0 })
            throw new InvalidOperationException("WorldActions requires an explicit list of player characters.");
        foreach (string id in PlayerCharacterIds ?? [])
            if (!Guid.TryParseExact(id, "D", out var playerId) || playerId == Guid.Empty)
                throw new InvalidOperationException("WorldActions.PlayerCharacterIds must contain character GUIDs.");

        foreach (string id in AdminCharacterIds ?? [])
        {
            if (!Guid.TryParseExact(id, "D", out Guid parsed) || parsed == Guid.Empty)
                throw new InvalidOperationException("WorldActions.AdminCharacterIds must contain character GUIDs.");
        }

        if (StartingResources is { Count: > 0 })
        {
            foreach (var pair in StartingResources)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 32 ||
                    pair.Key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                    throw new InvalidOperationException("WorldActions.StartingResources contains an invalid resource ID.");
                if (pair.Value < 0 || pair.Value > 1_000_000_000)
                    throw new InvalidOperationException("WorldActions.StartingResources amounts must be bounded and non-negative.");
            }
        }

        HashSet<string> claimIds = new(StringComparer.Ordinal);
        foreach (WorldActionClaimOptions claim in Claims ?? [])
        {
            if (claim == null || string.IsNullOrWhiteSpace(claim.ClaimId) || claim.ClaimId.Length > 64)
                throw new InvalidOperationException("WorldActions.Claims requires a valid claim ID.");
            if (!claimIds.Add(claim.ClaimId))
                throw new InvalidOperationException($"WorldActions.Claims contains duplicate claim '{claim.ClaimId}'.");
            if (!Guid.TryParseExact(claim.OwnerCharacterId, "D", out Guid owner) || owner == Guid.Empty)
                throw new InvalidOperationException($"WorldActions claim '{claim.ClaimId}' requires an owner character GUID.");
            if (!double.IsFinite(claim.MinX) || !double.IsFinite(claim.MinZ) ||
                !double.IsFinite(claim.MaxX) || !double.IsFinite(claim.MaxZ) ||
                claim.MinX >= claim.MaxX || claim.MinZ >= claim.MaxZ)
                throw new InvalidOperationException($"WorldActions claim '{claim.ClaimId}' has invalid bounds.");
            foreach (string builder in claim.AllowedBuilders ?? [])
                if (!Guid.TryParseExact(builder, "D", out var id) || id == Guid.Empty)
                    throw new InvalidOperationException("Allowed builders must be character GUIDs.");
            if (claim.MaxStructures <= 0)
                throw new InvalidOperationException($"WorldActions claim '{claim.ClaimId}' requires MaxStructures > 0.");
        }

        HashSet<string> creatureIds = new(StringComparer.Ordinal);
        foreach (WorldActionCreatureOptions creature in Creatures ?? [])
        {
            if (creature == null || string.IsNullOrWhiteSpace(creature.Id) || creature.Id.Length > 64)
                throw new InvalidOperationException("WorldActions.Creatures requires a valid creature ID.");
            if (!creatureIds.Add(creature.Id))
                throw new InvalidOperationException($"WorldActions.Creatures contains duplicate creature '{creature.Id}'.");
            if (string.IsNullOrWhiteSpace(creature.TypeId) || creature.TypeId.Length > 64)
                throw new InvalidOperationException($"WorldActions creature '{creature.Id}' requires a TypeId.");
            if (!double.IsFinite(creature.X) || !double.IsFinite(creature.Y) || !double.IsFinite(creature.Z))
                throw new InvalidOperationException($"WorldActions creature '{creature.Id}' has non-finite coordinates.");
            if (creature.MaxHp <= 0 || creature.Defense < 0 || creature.XpReward < 0 || !double.IsFinite(creature.RespawnSeconds) ||
                creature.RespawnSeconds is <= 0 or > 86400)
                throw new InvalidOperationException($"WorldActions creature '{creature.Id}' has invalid stats.");
        }

        Terrain.Validate();
    }

    private WorldManifest CreateWorld() =>
        new(WorldId, BaseVersion, GeneratorVersion, Seed, ChunkSizeMeters, CatalogVersion);
}

public sealed class WorldActionClaimOptions
{
    public string ClaimId { get; set; } = string.Empty;
    public string OwnerCharacterId { get; set; } = string.Empty;
    public double MinX { get; set; }
    public double MinZ { get; set; }
    public double MaxX { get; set; }
    public double MaxZ { get; set; }
    public bool IsProtected { get; set; } = true;
    public int MaxStructures { get; set; } = 10;
    public string[] AllowedBuilders { get; set; } = [];

    public LandClaim ToClaim(WorldManifest world)
    {
        Guid owner = Guid.ParseExact(OwnerCharacterId, "D");
        string[] allowed = (AllowedBuilders ?? [])
            .Select(value => Guid.ParseExact(value, "D").ToString("D"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new LandClaim(ClaimId, world.WorldId, world.BaseVersion, owner,
            BuildingActorRole.Player, MinX, MinZ, MaxX, MaxZ, IsProtected, MaxStructures, allowed);
    }
}

public sealed class WorldActionCreatureOptions
{
    public string Id { get; set; } = string.Empty;
    public string TypeId { get; set; } = "frontier_crawler";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public int MaxHp { get; set; } = 20;
    public int Defense { get; set; } = 2;
    public int XpReward { get; set; } = 50;
    public double RespawnSeconds { get; set; } = 10;

    public CreatureState ToState(string worldId) => new(
        Id, worldId, TypeId, X, Y, Z, MaxHp, MaxHp, Defense, XpReward, RespawnSeconds, true, null, 0);
}

public sealed class WorldActionTerrainOptions
{
    public bool Enabled { get; set; }
    public string OwnerCharacterId { get; set; } = string.Empty;
    public int X { get; set; }
    public int Z { get; set; }
    public int HeightResolution { get; set; } = 4;
    public int PaintResolution { get; set; } = 2;
    public int PaintLayers { get; set; } = 2;
    public int HoleResolution { get; set; } = 3;
    public int DetailResolution { get; set; } = 2;
    public int DetailLayers { get; set; } = 1;

    public void Validate()
    {
        if (!Enabled)
            return;
        if (!Guid.TryParseExact(OwnerCharacterId, "D", out Guid owner) || owner == Guid.Empty)
            throw new InvalidOperationException("WorldActions.Terrain.OwnerCharacterId must be a character GUID.");
        _ = CreateSpec();
    }

    public TerrainPatchSpec CreateSpec() => new(
        HeightResolution, PaintResolution, PaintLayers, HoleResolution, DetailResolution, DetailLayers);

    public TerrainTileState CreateBaseState()
    {
        TerrainPatchSpec spec = CreateSpec();
        return new TerrainTileState(spec, new float[spec.HeightCount], new byte[spec.PaintCount],
            new byte[spec.HoleCount], new byte[spec.DetailCount]);
    }
}
