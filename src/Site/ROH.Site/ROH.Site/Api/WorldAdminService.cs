using MongoDB.Driver;
using ROH.Service.Authentication;
using ROH.Service.World.AssetArchitect;
using ROH.Service.World.Building;
using ROH.Service.World.Simulation;
using ROH.Service.World.State;
using ROH.Site.Interfaces.Helpers;

namespace ROH.Site.Api;

public sealed class WorldAdminAccess(string? accountIds, string? signingKey)
{
    // Reuse the account ID parser, never the Asset Architect permissions.
    private readonly AssetArchitectAdminPolicy _admins = AssetArchitectAdminPolicy.FromConfiguration(accountIds);

    public bool IsConfigured => _admins.AdminCount > 0 && !string.IsNullOrWhiteSpace(signingKey) &&
        signingKey.Length >= 32 && signingKey != AssetArchitectAdminAccess.DevelopmentTokenKey && signingKey.All(c => c <= 127);

    public Guid? Authenticate(string? jwt)
    {
        if (!IsConfigured)
            return null;
        return JwtTokenValidator.TryValidate(jwt, signingKey, out var identity) && identity is not null &&
            _admins.IsAdmin(identity.AccountId) ? identity.AccountId : null;
    }
}

public sealed record WorldDetails(IReadOnlyList<SettlementState> Settlements, bool HasMore,
    IReadOnlyList<BuildingAuditEntry> RecentChanges, bool PlanningEnabled, bool CanApply);

public sealed class WorldAdminService(ICustomAuthenticationStateProvider authentication,
    WorldAdminAccess access, Lazy<IMongoDatabase?> database, ArchitectSandbox? sandbox = null)
{
    public static IMongoDatabase? Connect()
    {
        string? connection = Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connection)) return null;
        return new MongoClient(connection).GetDatabase(
            Environment.GetEnvironmentVariable("ROH_MONGO_WORLD_DATABASE") ?? "ROHWorld");
    }

    private async Task<Guid> RequireAdminAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return access.Authenticate(await authentication.GetToken()) ?? throw new UnauthorizedAccessException();
    }

    public async Task<IReadOnlyList<WorldSummary>?> ListAsync(CancellationToken token)
    {
        await RequireAdminAsync(token);
        if (database.Value is null) return null;
        return await new MongoWorldOverview(database.Value).ListAsync(token);
    }

    public async Task<WorldDetails> ReadAsync(WorldScope scope, string? afterId, CancellationToken token)
    {
        await RequireAdminAsync(token);
        var db = database.Value ?? throw new InvalidOperationException();
        const int pageSize = 10;
        var rows = await new MongoSettlementStore(db).ListAsync(scope.WorldId, scope.BaseVersion, afterId, pageSize + 1, token);
        var audit = await new MongoBuildingStore(db).ListAuditAsync(scope.WorldId, scope.BaseVersion, 10, token);
        bool enabled = sandbox?.Allows(scope) == true;
        bool canApply = enabled && await ArchitectSandbox.SupportsApprovalAsync(db, token);
        return new WorldDetails(rows.Take(pageSize).ToArray(), rows.Count > pageSize, audit, enabled, canApply);
    }

    public async Task<bool> ReviewProposalAsync(WorldScope scope, string settlementId, string planId,
        bool approve, CancellationToken token)
    {
        Guid actor = await RequireAdminAsync(token);
        if (sandbox is null || !sandbox.Allows(scope) || database.Value is not { } db) return false;
        if (approve && !await ArchitectSandbox.SupportsApprovalAsync(db, token)) return false;
        return await sandbox.Scheduler(db).ReviewAsync(settlementId, planId, actor, approve, token);
    }

    public async Task<bool> SetPausedAsync(SettlementState settlement, bool paused, CancellationToken token)
    {
        Guid actor = await RequireAdminAsync(token);
        var db = database.Value ?? throw new InvalidOperationException();
        return await new MongoSettlementStore(db).TrySetPausedAsync(settlement.WorldId, settlement.BaseVersion,
            settlement.SettlementId, settlement.Control?.Revision ?? 0, paused, actor, token);
    }
}
