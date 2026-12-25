using MongoDB.Driver;

using ROH.Service.World.AssetArchitect;

namespace ROH.Site.Api;

/// <summary>
/// Shared Asset Architect runtime for the Blazor server process. Uses durable
/// MongoDB persistence when a world connection string is configured and falls
/// back to an in-memory store for local development. Initialization (catalog
/// loading and interrupted-request recovery) is performed once per process.
/// </summary>
public sealed class AssetArchitectAdminRuntime
{
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool _initialized;

    public AssetArchitectSystem System { get; }

    public AssetArchitectAdminRuntime()
        : this(new AssetArchitectSystem(CreateStore()))
    {
    }

    public AssetArchitectAdminRuntime(AssetArchitectSystem system)
    {
        System = system ?? throw new ArgumentNullException(nameof(system));
    }

    private static IAssetArchitectStore CreateStore()
    {
        string? connectionString = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("ROH_MONGO_PLAYER_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
            return new InMemoryAssetArchitectStore();
        string database = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_DATABASE") ?? "ROHWorld";
        MongoClient client = new(connectionString);
        return new MongoAssetArchitectStore(client.GetDatabase(database));
    }

    public async Task EnsureInitializedAsync(CancellationToken token)
    {
        if (_initialized) return;
        await _initGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            await System.InitializeAsync(token).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }
}
