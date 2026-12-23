//-----------------------------------------------------------------------
// <copyright file="NearbyPlayers.cs" company="Starlight-Technology">
//     Author:  
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using Grpc.Core;

using ROH.Contracts.GRPC.Player.NearbyPlayer;
using ROH.Service.Exception.Interface;
using ROH.Service.Player.Grpc.Interface;
using ROH.Service.Player.Grpc.Persistence;

namespace ROH.Service.Player.Grpc.Player;

public class NearbyPlayers(IPlayersPersistenceService playersPersistenceService, IExceptionHandler exceptionHandler) : NearbyPlayerService.NearbyPlayerServiceBase, INearbyPlayers
{
    public override async Task<NearbyPlayersResponse> GetNearbyPlayers(
        NearbyPlayersRequest request,
        ServerCallContext context)
    {
        try
        {
            const int maxPlayers = 32;

            // A client may request a smaller area, but cannot turn this query into
            // an unbounded scan across the world.
            float radius = float.IsFinite(request.Radius)
                ? Math.Clamp(request.Radius, 1f, 500f)
                : 100f;

            ICollection<PlayerInfo> result = await playersPersistenceService.GetNearbyPlayerAsync(
                request.PlayerId,
                radius,
                maxPlayers,
                context.CancellationToken)
                .ConfigureAwait(true);

            return new NearbyPlayersResponse { Players = { result }, MainPlayer = request.PlayerId, };
        }
        catch (System.Exception ex)
        {
            exceptionHandler.HandleException(ex);
            return new NearbyPlayersResponse { Players = { } };
        }
    }
}
