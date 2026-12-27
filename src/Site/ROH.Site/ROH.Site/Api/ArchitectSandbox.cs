using MongoDB.Bson;
using MongoDB.Driver;
using ROH.Service.World.Simulation;
using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Site.Api;

/// <summary>Explicit opt-in for one flat development world using the development catalog.</summary>
public sealed class ArchitectSandbox
{
    private readonly WorldManifest? _world;

    public ArchitectSandbox(bool development, string? worldId, WorldAdminAccess access)
    {
        if (development && access.IsConfigured && !string.IsNullOrWhiteSpace(worldId))
            _world = new WorldManifest(worldId.Trim(), 1, 1, 42, 256, 1);
    }

    public bool Enabled => _world is not null;

    public bool Allows(WorldScope scope) =>
        _world?.WorldId == scope.WorldId && _world?.BaseVersion == scope.BaseVersion;

    public SettlementArchitectScheduler Scheduler(IMongoDatabase db) =>
        new(db, _world ?? throw new InvalidOperationException("Sandbox disabled."));

    public static async Task<bool> SupportsApprovalAsync(IMongoDatabase db, CancellationToken token)
    {
        var result = await db.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: token);
        return result.Contains("setName");
    }
}

public sealed class ArchitectWorker(ArchitectSandbox sandbox, Lazy<IMongoDatabase?> database,
    ILogger<ArchitectWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!sandbox.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                if (database.Value is not { } db)
                {
                    logger.LogWarning("Architect scheduling requires a world database");
                    return;
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                int count = await sandbox.Scheduler(db).ScheduleAsync(deadline.Token);
                if (count > 0)
                    logger.LogInformation("Evaluated {Count} settlement plans", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // Never log a connection string or stop the Site for a failed planning pass.
                logger.LogWarning("Architect scheduling failed ({ErrorType})", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
