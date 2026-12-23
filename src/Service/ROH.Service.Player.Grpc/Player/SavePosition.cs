//-----------------------------------------------------------------------
// <copyright file="SavePosition.cs" company="Starlight-Technology">
//     Author:  
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using Grpc.Core;

using MongoDB.Bson;

using ROH.Context.Player.Mongo.Interface;
using ROH.Contracts.GRPC.Player.PlayerPosition;
using ROH.Service.Exception.Interface;
using ROH.Service.Player.Grpc.Interface;
using ROH.Service.Player.Grpc.Persistence;
using ROH.StandardModels.Character.Position;

using System.Numerics;

namespace ROH.Service.Player.Grpc.Player;

public class SavePosition(
    IPositionRepository repository,
    IPlayersPersistenceService playersPersistenceService,
    IExceptionHandler handler,
    IPlayerValidPositionService positionService) : PlayerService.PlayerServiceBase, ISavePosition
{
    private async Task SavePositionPersistence(PlayerRequest request, ServerCallContext context)
    {
        Context.Player.Mongo.Entities.PlayerPosition position = new()
        {
            AccountId = request.AccountId,
            CharacterId = request.PlayerId,
            Id = ObjectId.GenerateNewId(),
            PlayerId = request.PlayerId,
            PositionX = request.Position.X,
            PositionY = request.Position.Y,
            PositionZ = request.Position.Z,
            RotationX = request.Rotation.X,
            RotationY = request.Rotation.Y,
            RotationZ = request.Rotation.Z,
            RotationW = request.Rotation.W,
            Timestamp = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
            WorldId = request.WorldId
        };

        await repository.SavePlayerPositionAsync(position, context.CancellationToken).ConfigureAwait(true);
    }

    public override async Task<SaveResponse> RemovePlayerData(RemovePlayerRequest request, ServerCallContext context)
    {
        await playersPersistenceService.RemovePlayer(request.PlayerId).ConfigureAwait(false);
        return new SaveResponse { Success = true };
    }

    public override async Task<SaveResponse> SavePlayerData(PlayerRequest request, ServerCallContext context)
    {
        try
        {
            PlayerState? lastPlayerPosition = await playersPersistenceService.GetPlayerState(request.PlayerId);
            // A service restart or eviction must not turn the next packet into a free teleport.
            var saved = lastPlayerPosition is null
                ? await repository.GetPlayerPositionAsync(request.PlayerId, context.CancellationToken).ConfigureAwait(false)
                : null;
            string? knownWorld = lastPlayerPosition?.WorldId ?? saved?.WorldId;
            if (!string.IsNullOrWhiteSpace(knownWorld) && knownWorld != request.WorldId)
                return new SaveResponse { Success = false };

            DateTime nowUtc = DateTime.UtcNow;
            Vector3 currentPositionVector = new(request.Position.X, request.Position.Y, request.Position.Z);
            Vector3 lastPositionVector = lastPlayerPosition is not null
                ? new(lastPlayerPosition.PositionX, lastPlayerPosition.PositionY, lastPlayerPosition.PositionZ)
                : saved is not null
                    ? new(saved.PositionX, saved.PositionY, saved.PositionZ)
                    : currentPositionVector; // First spawn is checked against the session by the gateway.

            // After a pause grant at most one validation window, never the full idle time.
            DateTime earliest = nowUtc.AddSeconds(-MovementLimits.MaxSampleSeconds);
            DateTime previous = lastPlayerPosition?.Timestamp ?? saved?.UpdatedAtUtc ?? earliest;

            PlayerPositionInput playerPositionInput = new(
                new Guid(request.PlayerId),
                lastPositionVector,
                currentPositionVector,
                new Vector4(request.Rotation.X, request.Rotation.Y, request.Rotation.Z, request.Rotation.W),
                previous < earliest ? earliest : previous,
                nowUtc);

            PlayerPositionValidationResult isPositionValid = positionService.Validate(playerPositionInput);

            if (isPositionValid != PlayerPositionValidationResult.Valid)
                return new SaveResponse { PositionValid = (uint)isPositionValid, Success = false };

            await playersPersistenceService.SavePlayerPosition(request, context.CancellationToken).ConfigureAwait(true);

            if (request.PersistPosition)
                await SavePositionPersistence(request, context).ConfigureAwait(true);

            return new SaveResponse { PositionValid = (uint)PlayerPositionValidationResult.Valid, Success = true };
        }
        catch (System.Exception ex)
        {
            handler.HandleException(ex);
            return new SaveResponse { Success = false };
        }
    }
}
