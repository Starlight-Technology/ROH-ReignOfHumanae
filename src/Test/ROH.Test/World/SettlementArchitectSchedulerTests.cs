using MongoDB.Bson;
using MongoDB.Driver;
using ROH.Service.World.Architect;
using ROH.Service.World.Building;
using ROH.Service.World.Simulation;
using ROH.StandardModels.World;
using Xunit;

namespace ROH.Test.World;

public sealed class SettlementArchitectSchedulerTests
{
    private static readonly WorldManifest World = new("sandbox", 1, 1, 42, 256, 1);
    private static readonly Guid Admin = Guid.Parse("230f01f1-0f91-4097-a923-21ba343228f2");
    private static readonly Guid Owner = Guid.Parse("130f01f1-0f91-4097-a923-21ba343228f2");
    private static readonly CancellationToken Token = CancellationToken.None;
    private static MongoClient Client() =>
        new($"mongodb://127.0.0.1:{Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")}/?directConnection=true");
    private static SettlementState Settlement(string id = "village") =>
        new(id, "sandbox", 1, "npc", Owner, ArchitectCulture.Demon, -1, 0, 2, 1, 1, 1, 0, 0, 0, 0);

    private static async Task SeedAsync(IMongoDatabase db)
    {
        var store = new MongoBuildingStore(db);
        await store.SaveClaimAsync(new("npc", "sandbox", 1, Owner, BuildingActorRole.NpcArchitect,
            -160, 0, -32, 128, false, 5, []), Token);
        await store.SetBalanceAsync(Owner, "sandbox", "wood", 50, Token);
        await store.SetBalanceAsync(Owner, "sandbox", "stone", 50, Token);
        await new MongoSettlementStore(db).SaveAsync(Settlement(), Token);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Mongo]
    public async Task BoundedBatchesSkipPausedAndUnstaffedSettlementsAndRecheckBlockedProposals()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_schedule_" + Guid.NewGuid().ToString("N"));
        var clock = new Clock();
        var scheduler = new SettlementArchitectScheduler(db, World, clock);
        var settlements = new MongoSettlementStore(db);
        var buildings = new MongoBuildingStore(db);
        await SeedAsync(db);
        await settlements.SaveAsync(Settlement("empty") with { WorkerCount = 0 }, Token);
        await settlements.SaveAsync(Settlement("other-base") with { BaseVersion = 2 }, Token);
        await settlements.SaveAsync(Settlement("paused"), Token);
        Assert.True(await settlements.TrySetPausedAsync("sandbox", 1, "paused", 0, true, Admin, Token));
        for (int i = 0; i < SettlementArchitectScheduler.BatchSize; i++)
            await settlements.SaveAsync(Settlement("a" + i) with { ClaimId = "unknown" }, Token);

        // Each step can afford stone independently, but the pair needs 15.
        await buildings.SetBalanceAsync(Owner, "sandbox", "stone", 10, Token);
        Assert.Equal(SettlementArchitectScheduler.BatchSize, await scheduler.ScheduleAsync(Token));
        Assert.Equal(1, await scheduler.ScheduleAsync(Token));
        Assert.Equal(0, await scheduler.ScheduleAsync(Token));
        foreach (var id in new[] { "empty", "paused", "other-base" })
            Assert.Null((await settlements.GetAsync(id, Token))!.Proposal);
        var blocked = (await settlements.GetAsync("village", Token))!.Proposal!;
        Assert.Equal(BuildingStatus.InsufficientResources, blocked.Blocker);

        await buildings.SetBalanceAsync(Owner, "sandbox", "stone", 50, Token);
        // Player plot touches only the footprint, not the center of the landmark.
        await buildings.SaveClaimAsync(new("player", "sandbox", 1, Guid.NewGuid(), BuildingActorRole.Player,
            -95.5, 63, -94, 65, true, 3, []), Token);
        clock.Now = clock.Now.AddMinutes(6);
        await scheduler.ScheduleAsync(Token);
        await scheduler.ScheduleAsync(Token);
        Assert.Equal(BuildingStatus.ProtectedZone, (await settlements.GetAsync("village", Token))!.Proposal!.Blocker);
        Assert.Empty(await buildings.ListClaimStructuresAsync("npc", true, Token));
    }

    [Mongo]
    public async Task OnlyOnePreviewSurvivesConcurrentSchedulersAndRejectionIsTerminal()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_schedule_" + Guid.NewGuid().ToString("N"));
        await SeedAsync(db);
        var scheduler = new SettlementArchitectScheduler(db, World);
        var store = new MongoSettlementStore(db);
        var results = await Task.WhenAll(scheduler.ScheduleAsync(Token), new SettlementArchitectScheduler(db, World).ScheduleAsync(Token));
        Assert.Equal(1, results.Sum());
        var proposed = (await store.GetAsync("village", Token))!.Proposal!;
        Assert.Equal(ProposalStatus.Pending, proposed.Status);
        Assert.Equal(new[] { "brazier_obsidian", "house_basic" }, proposed.Buildings.Select(b => b.PrefabId));
        Assert.Equal(15, proposed.Costs.Single(c => c.ResourceId == "stone").Amount);
        Assert.False(await scheduler.ReviewAsync("village", proposed.PlanId, Guid.Empty, false, Token));
        Assert.True(await scheduler.ReviewAsync("village", proposed.PlanId, Admin, false, Token));
        Assert.False(await scheduler.ReviewAsync("village", proposed.PlanId, Admin, false, Token));
        Assert.Equal(0, await scheduler.ScheduleAsync(Token));
        Assert.Equal(ProposalStatus.Rejected, (await store.GetAsync("village", Token))!.Proposal!.Status);
        Assert.Equal(50, await new MongoBuildingStore(db).GetBalanceAsync(Owner, "sandbox", "stone", Token));
    }

    [AtomicWorldTests.ReplicaSet]
    public async Task ApprovalCommitsBothStepsOnlyOnceAndSurvivesRestart()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_scheduled_approval");
        var scheduler = new SettlementArchitectScheduler(db, World);
        var settlements = new MongoSettlementStore(db);
        var store = new MongoBuildingStore(db);
        if (Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") != "1")
        {
            await SeedAsync(db);
            Assert.Equal(1, await scheduler.ScheduleAsync(Token));
            var id = (await settlements.GetAsync("village", Token))!.Proposal!.PlanId;
            Task<bool> Approve() => scheduler.ReviewAsync("village", id, Admin, true, Token);
            Assert.True(await settlements.TrySetPausedAsync("sandbox", 1, "village", 0, true, Admin, Token));
            Assert.False(await Approve());
            Assert.True(await settlements.TrySetPausedAsync("sandbox", 1, "village", 1, false, Admin, Token));
            Assert.Single(await Task.WhenAll(Approve(), Approve()), ok => ok);
        }
        var reviewed = (await settlements.GetAsync("village", Token))!.Proposal!;
        Assert.Equal(ProposalStatus.Applied, reviewed.Status);
        Assert.Equal(Admin.ToString("D"), reviewed.ReviewerId);
        Assert.False(await scheduler.ReviewAsync("village", reviewed.PlanId, Admin, true, Token));
        Assert.Equal(0, await scheduler.ScheduleAsync(Token));
        Assert.Equal(35, await store.GetBalanceAsync(Owner, "sandbox", "stone", Token));
        Assert.Equal(30, await store.GetBalanceAsync(Owner, "sandbox", "wood", Token));
        var structures = await store.ListClaimStructuresAsync("npc", false, Token);
        Assert.Equal(2, structures.Count);
        Assert.All(structures, s =>
        {
            Assert.Equal(reviewed.PlanId, s.ArchitectPlacement!.PlanId);
            Assert.Equal(BuildingActorRole.NpcArchitect, s.OwnerRole);
        });
    }

    [AtomicWorldTests.ReplicaSet]
    public async Task SecondReceiptFailureRollsBackReviewAndBothStepsAndStaleCostsCannotBeApproved()
    {
        using var client = Client();
        var db = client.GetDatabase("roh_failed_approval_" + Guid.NewGuid().ToString("N"));
        var scheduler = new SettlementArchitectScheduler(db, World);
        var settlements = new MongoSettlementStore(db);
        var store = new MongoBuildingStore(db);
        await SeedAsync(db);
        await scheduler.ScheduleAsync(Token);
        var id = (await settlements.GetAsync("village", Token))!.Proposal!.PlanId;
        var second = DeterministicArchitectPlanner.DeterministicId(id, World.Seed, 1);
        await db.CreateCollectionAsync("world_build_receipts", new CreateCollectionOptions<BsonDocument>
        {
            Validator = Builders<BsonDocument>.Filter.Ne("MutationId", second.ToString("D"))
        }, Token);
        Task<bool> Approve() => scheduler.ReviewAsync("village", id, Admin, true, Token);
        Assert.Equal(121, (await Assert.ThrowsAsync<MongoWriteException>(Approve)).WriteError.Code);
        Assert.Equal(ProposalStatus.Pending, (await settlements.GetAsync("village", Token))!.Proposal!.Status);
        Assert.Equal(50, await store.GetBalanceAsync(Owner, "sandbox", "stone", Token));
        Assert.Equal(0, await store.GetChunkRevisionAsync("sandbox", 1, -1, 0, Token));
        Assert.Empty(await store.ListClaimStructuresAsync("npc", true, Token));
        await store.SetBalanceAsync(Owner, "sandbox", "wood", 0, Token);
        Assert.False(await Approve());
        Assert.Equal(ProposalStatus.Blocked, (await settlements.GetAsync("village", Token))!.Proposal!.Status);
    }
}
