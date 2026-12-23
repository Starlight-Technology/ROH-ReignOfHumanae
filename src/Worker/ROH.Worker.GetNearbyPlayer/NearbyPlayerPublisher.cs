using ROH.Contracts.GRPC.Player.NearbyPlayer;
using ROH.Contracts.GRPC.Worker.PlayerSocket;

namespace ROH.Worker.GetNearbyPlayer;

public sealed class NearbyPlayerPublisher(
    PlayerConnectedService.PlayerConnectedServiceClient gateway,
    NearbyPlayerService.NearbyPlayerServiceClient state)
{
    private const int DefaultNearbyRange = 100;

    public async Task PublishAsync(CancellationToken token)
    {
        var connected = await gateway.GetConnectedPlayersAsync(new Default(), cancellationToken: token);
        await Task.WhenAll(connected.PlayersId.Select(async player =>
        {
            var response = await state.GetNearbyPlayersAsync(new NearbyPlayersRequest
            {
                PlayerId = player.Id,
                Radius = Math.Max(player.NearbyRadius, DefaultNearbyRange)
            }, cancellationToken: token);

            await gateway.SendNearbyPlayersAsync(response, cancellationToken: token);
        }));
    }
}
