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
    public AssetDistributionService Distribution { get; }

    public AssetArchitectAdminRuntime()
        : this(CreateStores())
    {
    }

    private AssetArchitectAdminRuntime((IAssetArchitectStore Architect, IAssetDistributionStore Distribution) stores)
        : this(new AssetArchitectSystem(stores.Architect), stores.Distribution)
    {
    }

    public AssetArchitectAdminRuntime(AssetArchitectSystem system)
        : this(system, new InMemoryAssetDistributionStore())
    {
    }

    public AssetArchitectAdminRuntime(AssetArchitectSystem system, IAssetDistributionStore distributionStore)
    {
        System = system ?? throw new ArgumentNullException(nameof(system));
        if (distributionStore is null) throw new ArgumentNullException(nameof(distributionStore));
        Distribution = new AssetDistributionService(system, distributionStore);
    }

    private static (IAssetArchitectStore Architect, IAssetDistributionStore Distribution) CreateStores()
    {
        string? connectionString = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("ROH_MONGO_PLAYER_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
            return (new InMemoryAssetArchitectStore(), new InMemoryAssetDistributionStore());
        string database = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_DATABASE") ?? "ROHWorld";
        MongoClient client = new(connectionString);
        MongoDB.Driver.IMongoDatabase db = client.GetDatabase(database);
        return (new MongoAssetArchitectStore(db), new MongoAssetDistributionStore(db));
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
