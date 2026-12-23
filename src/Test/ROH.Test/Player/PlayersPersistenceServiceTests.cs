using ROH.Contracts.GRPC.Player.PlayerPosition;
using ROH.Contracts.GRPC.Player.NearbyPlayer;
using ROH.Service.Player.Grpc.Persistence;

namespace ROH.Test.Player;

public class PlayersPersistenceServiceTests
{
    [Fact]
    public async Task GetNearbyPlayerAsync_ReturnsNearestPlayersFirst_AndExcludesMainPlayer()
    {
        PlayersPersistenceService service = new();
        await SavePlayerAsync(service, "main", 0);
        await SavePlayerAsync(service, "far", 8);
        await SavePlayerAsync(service, "near", 2);
        await SavePlayerAsync(service, "middle", 5);

        ICollection<PlayerInfo> result = await service.GetNearbyPlayerAsync(
            "main",
            radius: 10,
            maxPlayers: 2,
            CancellationToken.None);

        Assert.Equal(new[] { "near", "middle" }, result.Select(player => player.PlayerId));
    }

    [Fact]
    public async Task GetNearbyPlayerAsync_ExcludesPlayersOutsideRadius()
    {
        PlayersPersistenceService service = new();
        await SavePlayerAsync(service, "main", 0);
        await SavePlayerAsync(service, "inside", 4);
        await SavePlayerAsync(service, "outside", 6);

        ICollection<PlayerInfo> result = await service.GetNearbyPlayerAsync(
            "main",
            radius: 5,
            maxPlayers: 32,
            CancellationToken.None);

        Assert.Equal(new[] { "inside" }, result.Select(player => player.PlayerId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public async Task GetNearbyPlayerAsync_ReturnsEmptyForInvalidRadius(float radius)
    {
        PlayersPersistenceService service = new();
        await SavePlayerAsync(service, "main", 0);
        await SavePlayerAsync(service, "other", 1);

        ICollection<PlayerInfo> result = await service.GetNearbyPlayerAsync(
            "main",
            radius,
            maxPlayers: 32,
            CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetNearbyPlayerAsync_ThrowsWhenCancellationWasRequested()
    {
        PlayersPersistenceService service = new();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetNearbyPlayerAsync(
            "main",
            radius: 10,
            maxPlayers: 32,
            cancellation.Token));
    }

    [Fact]
    public async Task NearbyPlayersExcludeOtherWorldsBeforeApplyingLimit()
    {
        PlayersPersistenceService service = new();
        await SavePlayerAsync(service, "main", 0, "world");
        await SavePlayerAsync(service, "other", 0, "elsewhere");
        await SavePlayerAsync(service, "local", 2, "world");

        var nearby = await service.GetNearbyPlayerAsync("main", 10, 1, CancellationToken.None);
        Assert.Equal("local", Assert.Single(nearby).PlayerId);
    }

    private static Task SavePlayerAsync(PlayersPersistenceService service, string playerId, float x, string world = "") =>
        service.SavePlayerPosition(
            new PlayerRequest
            {
                PlayerId = playerId,
                WorldId = world,
                Position = new Position { X = x },
                Rotation = new Rotation { W = 1 }
            },
            CancellationToken.None);
}
