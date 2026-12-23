//-----------------------------------------------------------------------
// <copyright file="PlayersPersistenceService.cs" company="Starlight-Technology">
//     Author:  
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using ROH.Contracts.GRPC.Player.NearbyPlayer;
using ROH.Contracts.GRPC.Player.PlayerPosition;
using ROH.StandardModels.Character.Position;

using System.Collections.Concurrent;

namespace ROH.Service.Player.Grpc.Persistence;

public class PlayersPersistenceService : IPlayersPersistenceService
{
    private readonly ConcurrentDictionary<string, PlayerState> players = new();

    private static PlayerState CreateState(PlayerRequest player) => new()
    {
        PlayerId = player.PlayerId,
        WorldId = player.WorldId,

        PositionX = player.Position.X,
        PositionY = player.Position.Y,
        PositionZ = player.Position.Z,

        RotationX = player.Rotation.X,
        RotationY = player.Rotation.Y,
        RotationZ = player.Rotation.Z,
        RotationW = player.Rotation.W,

        AnimationState = (int)player.AnimationSate,
        Timestamp = DateTime.UtcNow
    };

    public Task<ICollection<PlayerInfo>> GetNearbyPlayerAsync(
        string playerId,
        float radius,
        int maxPlayers,
        CancellationToken cancellationToken)
    {
        if (maxPlayers <= 0 || !float.IsFinite(radius) || radius <= 0)
            return Task.FromResult<ICollection<PlayerInfo>>(Array.Empty<PlayerInfo>());

        cancellationToken.ThrowIfCancellationRequested();
        List<(float DistanceSquared, PlayerInfo Player)> nearby = new();
        DateTime staleCutoff = DateTime.UtcNow.AddSeconds(-60);
        if (!players.TryGetValue(playerId, out PlayerState? mainPlayer))
            return Task.FromResult<ICollection<PlayerInfo>>(Array.Empty<PlayerInfo>());

        float radiusSquared = radius * radius;
        foreach (KeyValuePair<string, PlayerState> kv in players)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (kv.Value.Timestamp < staleCutoff)
            {
                players.TryRemove(kv);
                continue;
            }

            PlayerState p = kv.Value;
            if (p.PlayerId == playerId || p.WorldId != mainPlayer.WorldId)
                continue;

            float dx = p.PositionX - mainPlayer.PositionX;
            float dy = p.PositionY - mainPlayer.PositionY;
            float dz = p.PositionZ - mainPlayer.PositionZ;
            float distanceSquared = (dx * dx) + (dy * dy) + (dz * dz);
            if (distanceSquared > radiusSquared)
                continue;

            nearby.Add((distanceSquared, new PlayerInfo
            {
                PlayerId = p.PlayerId,
                X = p.PositionX,
                Y = p.PositionY,
                Z = p.PositionZ,
                RotX = p.RotationX,
                RotY = p.RotationY,
                RotZ = p.RotationZ,
                RotW = p.RotationW,
                AnimationState = (uint)p.AnimationState,
            }));
        }

        ICollection<PlayerInfo> result = nearby
            .OrderBy(entry => entry.DistanceSquared)
            .Take(maxPlayers)
            .Select(entry => entry.Player)
            .ToArray();
        return Task.FromResult(result);
    }

    public async Task<PlayerState?> GetPlayerState(string guid)
    {
        if (players.TryGetValue(guid, out PlayerState? player))
        {
            return player;
        }
        await Task.CompletedTask;
        return null;
    }

    public Task RemovePlayer(string guid)
    {
        players.TryRemove(guid, out _);
        return Task.CompletedTask;
    }

    public Task SavePlayerPosition(PlayerRequest player, CancellationToken token)
    {
        players.AddOrUpdate(player.PlayerId, _ => CreateState(player), (_, __) => CreateState(player));

        return Task.CompletedTask;
    }
}
