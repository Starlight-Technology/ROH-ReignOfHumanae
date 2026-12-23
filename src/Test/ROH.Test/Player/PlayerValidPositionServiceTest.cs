//-----------------------------------------------------------------------
// <copyright file="PlayerValidPositionServiceTest.cs" company="Starlight-Technology">
//     Author:  
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using ROH.Service.Player.Grpc.Player;
using ROH.StandardModels.Character.Position;

using System.Numerics;

namespace ROH.Test.Player;

public class PlayerValidPositionServiceTest
{
    private readonly Guid _playerId = Guid.NewGuid();
    private readonly PlayerValidPositionService _service;

    public PlayerValidPositionServiceTest() => _service = new PlayerValidPositionService();

    [Fact]
    public void Validate_ShouldReturnInvalidSpeed_WhenSpeedIsTooHigh()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        DateTime serverTime = lastServerTime.AddSeconds(0.1);

        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(10, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            serverTime);

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidSpeed, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidTeleport_WhenDistanceIsTooLarge()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        DateTime serverTime = lastServerTime.AddSeconds(0.3);

        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(50, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            serverTime);

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidTeleport, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidTimestamp_WhenClientTimeIsAhead()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        DateTime serverTime = lastServerTime.AddSeconds(-0.5);

        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(1, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            serverTime);

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidTimestamp, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidTimestamp_WhenDeltaTimeIsTooLarge()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        DateTime serverTime = lastServerTime.AddSeconds(10);

        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(1, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            serverTime);

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidTimestamp, result);
    }

    [Fact]
    public void Validate_ShouldReturnValid_WhenMovementIsWithinLimits()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        DateTime serverTime = lastServerTime.AddSeconds(0.2);

        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(1, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            serverTime);

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.Valid, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidCoordinates_WhenPositionContainsNaN()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(float.NaN, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            lastServerTime.AddSeconds(0.1));

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidCoordinates, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidCoordinates_WhenRotationContainsInfinity()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            Vector3.Zero,
            new Vector4(0, float.PositiveInfinity, 0, 1),
            lastServerTime,
            lastServerTime.AddSeconds(0.1));

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidCoordinates, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidCoordinates_WhenPositionIsOutsideWorldBounds()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(1_000_001, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            lastServerTime.AddSeconds(0.1));

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidCoordinates, result);
    }

    [Fact]
    public void Validate_ShouldReturnValid_WhenRunSpeedIsWithinLimit()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            new Vector3(2.2f, 0, 0),
            QuaternionIdentity,
            lastServerTime,
            lastServerTime.AddSeconds(0.2));

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.Valid, result);
    }

    [Fact]
    public void Validate_ShouldReturnInvalidCoordinates_WhenRotationIsNotNormalizedEnough()
    {
        DateTime lastServerTime = DateTime.UtcNow;
        PlayerPositionInput input = new(
            _playerId,
            Vector3.Zero,
            Vector3.Zero,
            Vector4.Zero,
            lastServerTime,
            lastServerTime.AddSeconds(0.1));

        PlayerPositionValidationResult result = _service.Validate(input);

        Assert.Equal(PlayerPositionValidationResult.InvalidCoordinates, result);
    }

    private static readonly Vector4 QuaternionIdentity = new(0, 0, 0, 1);
}
