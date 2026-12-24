using System.Net.WebSockets;

using Moq;

using ROH.Gateway.Realtime;
using ROH.Service.World.Building;
using ROH.Service.World.Gameplay;
using ROH.StandardModels.World;

using Events = ROH.StandardModels.World.WorldActionEventTypes;

namespace ROH.Test.Realtime;

public class WorldActionTests
{
    [Fact]
    public void WorldActionsRequireDevelopmentOptInAndExplicitPlayers()
    {
        WorldActionsOptions options = new();
        Assert.False(options.ShouldEnable(true));
        options.Enabled = true;
        Assert.False(options.ShouldEnable(false));
        Assert.True(options.ShouldEnable(true));
        Assert.Throws<InvalidOperationException>(options.Validate);
        options.PlayerCharacterIds = [Guid.Empty.ToString()];
        Assert.Throws<InvalidOperationException>(options.Validate);

        var player = Guid.NewGuid();
        var admin = Guid.NewGuid();
        options.PlayerCharacterIds = [player.ToString()];
        options.AdminCharacterIds = [admin.ToString()];
        var service = new WorldActionService(options, Mock.Of<IBuildingStore>(), Mock.Of<IGameplayStore>());
        Assert.True(service.AllowsPlayer(player, options.WorldId));
        Assert.False(service.AllowsPlayer(player, "another"));
        Assert.False(service.AllowsPlayer(admin, options.WorldId));
        Assert.False(service.AllowsPlayer(Guid.NewGuid(), options.WorldId));
    }

    [Fact]
    public async Task WrongWorldOrUnlistedCharacterCannotReadStateOrAttack()
    {
        var id = Guid.NewGuid();
        WorldActionsOptions options = new() { Enabled = true, PlayerCharacterIds = [id.ToString()] };
        var service = new WorldActionService(options, new Mock<IBuildingStore>(MockBehavior.Strict).Object,
            new Mock<IGameplayStore>(MockBehavior.Strict).Object);
        var state = await service.GetCharacterStateAsync(id, "other", CancellationToken.None);
        Assert.False(state.Success);
        var attack = await service.AttackAsync(Guid.NewGuid(), options.WorldId, new(0, 0, 0, 0, 0, 0, 1),
            Guid.NewGuid(), "crawler", CancellationToken.None);
        Assert.Equal(ROH.StandardModels.Gameplay.CombatResultStatus.Denied, attack.Status);
    }

    [Fact]
    public async Task BuildingSyncRejectsWrongAddressAndIncompleteRevisionEvenForCurrentReader()
    {
        var actor = Guid.NewGuid().ToString();
        WorldActionsOptions options = new() { Enabled = true, PlayerCharacterIds = [actor] };
        var store = new Mock<IBuildingStore>(MockBehavior.Strict);
        var service = new WorldActionService(options, store.Object, Mock.Of<IGameplayStore>());
        var sessions = new RealtimeSessionRegistry();
        var socket = new Mock<WebSocket>();
        socket.SetupGet(s => s.State).Returns(WebSocketState.Open);
        var session = new RealtimeClientSession(new("account", actor, "reader", options.WorldId,
            new(0, 0, 0, 0, 0, 0, 1)), socket.Object, new());
        sessions.Replace(session);
        var handler = new WorldActionHandler(service, sessions, 0, -1);
        var token = CancellationToken.None;

        var other = new WorldManifest(options.WorldId, 2, 1, 42, 256, 1);
        Assert.Equal(ChunkStatus.Denied, (await handler.SyncBuildingsAsync(session,
            new(Guid.NewGuid(), service.World, 0, 0, null), token)).Status);
        Assert.Equal(ChunkStatus.Incompatible, (await handler.SyncBuildingsAsync(session,
            new(Guid.NewGuid(), other, 0, -1, null), token)).Status);
        Assert.Equal(ChunkStatus.Invalid, (await handler.SyncBuildingsAsync(session,
            new(Guid.NewGuid(), service.World, 0, -1, -1), token)).Status);

        store.Setup(s => s.GetChunkRevisionAsync(options.WorldId, 1, 0, -1, token)).ReturnsAsync(1L);
        store.Setup(s => s.ListChunkStructuresAsync(options.WorldId, 1, 0, -1, false, token))
            .ReturnsAsync(Array.Empty<PlacedStructure>());
        var incomplete = await handler.SyncBuildingsAsync(session,
            new(Guid.NewGuid(), service.World, 0, -1, 1), token);
        Assert.Equal(ChunkStatus.Conflict, incomplete.Status);
        Assert.Empty(incomplete.Objects);
    }

    [Theory]
    [InlineData(Events.ArchitectPreview)]
    [InlineData(Events.ArchitectApply)]
    [InlineData(Events.ArchitectRollback)]
    [InlineData(Events.TerrainApply)]
    [InlineData(Events.TerrainRollback)]
    [InlineData(Events.UseItem)]
    [InlineData(Events.CombatResult)]
    [InlineData("World.Other")]
    public void UnavailableActionsAreNeverDispatched(string type) =>
        Assert.False(WorldActionHandler.Handles(type));

    [Fact]
    public async Task DisabledSeedingNeverWritesStartingResourcesOrCharacters()
    {
        WorldActionsOptions options = new()
        {
            Enabled = true,
            PlayerCharacterIds = [Guid.NewGuid().ToString()],
            SeedDevelopmentContent = false
        };
        var service = new WorldActionService(options,
            new Mock<IBuildingStore>(MockBehavior.Strict).Object,
            new Mock<IGameplayStore>(MockBehavior.Strict).Object);
        await service.InitializeAsync(CancellationToken.None);
    }

    [Fact]
    public void RejectInvalidSeedDataBeforeOpeningTheWorld()
    {
        WorldActionsOptions options = new();
        options.StartingResources["wood.amount"] = 1;
        Assert.Throws<InvalidOperationException>(options.Validate);
        options.StartingResources.Clear();
        options.Creatures[0].RespawnSeconds = double.NaN;
        Assert.Throws<InvalidOperationException>(options.Validate);
        options.Creatures = [];
        options.Claims = [new()
        {
            ClaimId = "home", OwnerCharacterId = Guid.NewGuid().ToString(),
            MaxX = 10, MaxZ = 10, AllowedBuilders = ["invalid"]
        }];
        Assert.Throws<InvalidOperationException>(options.Validate);
    }
}
