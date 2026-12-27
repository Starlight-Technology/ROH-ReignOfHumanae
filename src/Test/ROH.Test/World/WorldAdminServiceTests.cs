using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using Moq;
using ROH.Service.Authentication;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.Service.World.Simulation;
using ROH.Service.World.State;
using ROH.Site.Api;
using ROH.Site.Interfaces.Helpers;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class WorldAdminServiceTests
{
    private readonly string _key = Guid.NewGuid().ToString("N");
    private readonly Guid _admin = Guid.NewGuid();
    private readonly Mock<ICustomAuthenticationStateProvider> _auth = new();
    private static readonly CancellationToken Token = CancellationToken.None;

    private string Issue(Guid id, bool expired = false)
    {
        var jwt = new JwtSecurityToken(JwtTokenValidator.Issuer, JwtTokenValidator.Audience,
            [new Claim("jti", id.ToString()), new Claim("role", "admin")],
            expires: DateTime.UtcNow.AddMinutes(expired ? -5 : 5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(_key)),
                SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private SettlementState Village(string id) => new(id, "test", 1, "plot", _admin,
        ArchitectCulture.Human, -2, 3, 2, 1, 2, 1, 0, 0, 0, 0);

    [Fact]
    public async Task EveryOperationValidatesCurrentTokenBeforeDatabaseAccess()
    {
        var access = new WorldAdminAccess(_admin.ToString(), _key);
        var db = new Lazy<IMongoDatabase?>(() => null);
        var service = new WorldAdminService(_auth.Object, access, db, new ArchitectSandbox(true, "test", access));
        string valid = Issue(_admin);
        Assert.Equal(_admin, access.Authenticate(valid));
        Assert.Null(new WorldAdminAccess("invalid", _key).Authenticate(valid));
        Assert.Null(new WorldAdminAccess(null, _key).Authenticate(valid));
        Assert.Null(new WorldAdminAccess(_admin.ToString(), null).Authenticate(valid));
        Assert.Null(new WorldAdminAccess(_admin.ToString(), Guid.NewGuid().ToString("N")).Authenticate(valid));
        foreach (string denied in new[] { "", "invalid", Issue(Guid.NewGuid()), Issue(_admin, expired: true) })
        {
            _auth.Setup(a => a.GetToken()).ReturnsAsync(denied);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(Token));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(new("test", 1), null, Token));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetPausedAsync(Village("one"), true, Token));
            foreach (bool approve in new[] { true, false })
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                    service.ReviewProposalAsync(new("test", 1), "one", Guid.NewGuid().ToString("N"), approve, Token));
        }
        Assert.False(db.IsValueCreated);
        _auth.Setup(a => a.GetToken()).ReturnsAsync(valid);
        Assert.Null(await service.ListAsync(Token));
    }

    [Fact]
    public async Task SandboxRequiresDevelopmentExplicitWorldAndConfiguredAdmins()
    {
        var access = new WorldAdminAccess(_admin.ToString(), _key);
        Assert.False(new ArchitectSandbox(false, "test", access).Enabled);
        Assert.False(new ArchitectSandbox(true, " ", access).Enabled);
        Assert.False(new ArchitectSandbox(true, "test", new WorldAdminAccess(null, _key)).Enabled);
        var sandbox = new ArchitectSandbox(true, "test", access);
        Assert.True(sandbox.Allows(new("test", 1)));
        var db = new Lazy<IMongoDatabase?>(() => throw new InvalidOperationException());
        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(_admin));
        var service = new WorldAdminService(_auth.Object, access, db, sandbox);
        foreach (var scope in new[] { new WorldScope("test", 2), new WorldScope("other", 1) })
            Assert.False(await service.ReviewProposalAsync(scope, "one", Guid.NewGuid().ToString("N"), true, Token));
        Assert.False(db.IsValueCreated);
    }

    [Mongo]
    public async Task ArchitectReviewUsesCurrentAdminAndDeniesApprovalWithoutReplicaSet()
    {
        using var client = new MongoClient($"mongodb://127.0.0.1:{Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")}/?directConnection=true");
        var db = client.GetDatabase("roh_plan_admin_" + Guid.NewGuid().ToString("N"));
        var store = new MongoSettlementStore(db);
        var buildings = new MongoBuildingStore(db);
        Guid owner = Guid.NewGuid();
        await store.SaveAsync(Village("mine") with { OwnerId = owner, Culture = ArchitectCulture.Dwarven }, Token);
        await buildings.SaveClaimAsync(new LandClaim("plot", "test", 1, owner, BuildingActorRole.NpcArchitect,
            -512, 768, -256, 1024, false, 10, []), Token);
        await buildings.SetBalanceAsync(owner, "test", "wood", 100, Token);
        await buildings.SetBalanceAsync(owner, "test", "stone", 100, Token);
        var access = new WorldAdminAccess(_admin.ToString(), _key);
        var sandbox = new ArchitectSandbox(true, "test", access);
        Assert.Equal(1, await sandbox.Scheduler(db).ScheduleAsync(Token));
        var service = new WorldAdminService(_auth.Object, access, new(() => db), sandbox);
        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(_admin));
        var scope = new WorldScope("test", 1);
        var details = await service.ReadAsync(scope, null, Token);
        Assert.True(details.PlanningEnabled);
        Assert.Equal(Environment.GetEnvironmentVariable("ROH_SMOKE_REPLICA_SET") == "rohSmoke", details.CanApply);
        var proposal = Assert.Single(details.Settlements).Proposal!;
        Assert.Equal("forge_anvil", proposal.Buildings[0].PrefabId);
        Task<bool> Review(bool approve) => service.ReviewProposalAsync(scope, "mine", proposal.PlanId, approve, Token);
        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(owner));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Review(true));
        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(_admin));
        if (!details.CanApply) Assert.False(await Review(true));
        Assert.True(await Review(details.CanApply));
        var reviewed = (await store.GetAsync("mine", Token))!.Proposal!;
        Assert.Equal(details.CanApply ? ProposalStatus.Applied : ProposalStatus.Rejected, reviewed.Status);
        Assert.Equal(_admin.ToString("D"), reviewed.ReviewerId);
    }

    [Mongo]
    public async Task InventoryCountsSavedChunksAndEachTerrainRevisionWithoutSettlements()
    {
        using var client = new MongoClient($"mongodb://127.0.0.1:{Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")}/?directConnection=true");
        var db = client.GetDatabase("roh_world_inventory_" + Guid.NewGuid().ToString("N"));
        var world = new WorldManifest(TerrainFixtures.WorldId, 1, 1, 42, 256, 1);
        var plot = new TerrainSandbox(new TerrainRepository(db, world), -1, 2, TerrainFixtures.OwnerId, TerrainFixtures.BaseState());
        var owner = new ChunkActor(TerrainFixtures.OwnerId, world.WorldId);
        Assert.True(await TerrainFixtures.ChunkRepository(db).TrySaveAsync(-1, 2, 0, [], Token));
        Assert.Equal(TerrainPatchStatus.Applied, (await plot.ApplyAsync(owner, plot.Address, TerrainFixtures.Patch1(), Token)).Status);
        Assert.Equal(TerrainPatchStatus.Applied, (await plot.ApplyAsync(owner, plot.Address, TerrainFixtures.Patch2(), Token)).Status);

        var summary = Assert.Single(await new MongoWorldOverview(db).ListAsync(Token));
        Assert.Equal(new WorldSummary(new(world.WorldId, 1), 1, 2, 0, 0, 0), summary);
    }

    [Mongo]
    public async Task ScopedInventoryAndReviewUsePersistedStateAndRecheckIdentityOnConfirmation()
    {
        using var client = new MongoClient($"mongodb://127.0.0.1:{Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")}/?directConnection=true");
        var db = client.GetDatabase("roh_world_admin_" + Guid.NewGuid().ToString("N"));
        var store = new MongoSettlementStore(db);
        var buildings = new MongoBuildingStore(db);
        var service = new WorldAdminService(_auth.Object, new WorldAdminAccess(_admin.ToString(), _key), new(() => db));
        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(_admin));
        Assert.Empty((await service.ListAsync(Token))!);
        for (int i = 0; i < 11; i++)
            await store.SaveAsync(Village($"a{i:D2}"), Token);
        await store.SaveAsync(Village("new-base") with { BaseVersion = 2 }, Token);
        await buildings.SaveClaimAsync(new LandClaim("plot", "test", 1, _admin, BuildingActorRole.Player,
            0, 0, 80, 80, true, 10, []), Token);
        await buildings.SetBalanceAsync(_admin, "test", "wood", 100, Token);
        await buildings.SetBalanceAsync(_admin, "test", "stone", 100, Token);
        var pipeline = new BuildingPipeline(buildings, new WorldManifest("test", 1, 1, 42, 256, 1),
            BuildingCatalog.CreateDevelopmentDefault(1));
        var actor = new BuildingActor(_admin, "test", BuildingActorRole.Player, 20, 0, 20);
        var place = new BuildingCommand(Guid.NewGuid(), BuildingCommandType.Place, 0, "house_basic", null, 0, 0, 20, 0, 20, 0);
        Assert.Equal(BuildingStatus.Applied, (await pipeline.ExecuteAsync(actor, place, Token)).Status);

        var worlds = await service.ListAsync(Token);
        Assert.Equal(new WorldSummary(new("test", 2), 0, 0, 0, 0, 1), worlds![0]);
        Assert.Equal(new WorldSummary(new("test", 1), 0, 0, 1, 1, 11), worlds[1]);
        Assert.Empty((await service.ReadAsync(worlds[0].Scope, null, Token)).RecentChanges);
        var page = await service.ReadAsync(worlds[1].Scope, null, Token);
        Assert.Single(page.RecentChanges);
        Assert.True(page.HasMore);
        Assert.Equal(10, page.Settlements.Count);
        var next = await service.ReadAsync(worlds[1].Scope, page.Settlements.Last().SettlementId, Token);
        Assert.False(next.HasMore);
        var village = Assert.Single(next.Settlements);
        Assert.Equal("a10", village.SettlementId);

        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(Guid.NewGuid()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetPausedAsync(village, true, Token));
        Assert.Null((await store.GetAsync("a10", Token))!.Control);
        _auth.Setup(a => a.GetToken()).ReturnsAsync(Issue(_admin));
        Assert.True(await service.SetPausedAsync(village, true, Token));
        Assert.False(await service.SetPausedAsync(village, true, Token));
        Assert.Equal(_admin.ToString("D"), (await store.GetAsync("a10", Token))!.Control!.ChangedBy);
    }
}
