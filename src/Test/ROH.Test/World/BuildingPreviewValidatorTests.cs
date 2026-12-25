using Assets.Scripts.World;
using Xunit;

namespace ROH.Test.World;

public sealed class BuildingPreviewValidatorTests
{
    private static Dictionary<string, LocalBuildFootprint> Catalog() => new(StringComparer.Ordinal)
    {
        ["house_basic"] = new("house_basic", 8, 8, 18f, 24f, new Dictionary<string, long> { ["wood"] = 20, ["stone"] = 10 }),
        ["wall_modular"] = new("wall_modular", 4, 1, 24f, 20f, new Dictionary<string, long> { ["wood"] = 4, ["stone"] = 6 })
    };

    [Fact]
    public void Evaluate_MatchesServerRulesForGhostPreviewIncludingNegativeChunks()
    {
        var catalog = Catalog();
        var balances = new Dictionary<string, long> { ["wood"] = 30, ["stone"] = 20 };
        var existing = new[] { new ChunkPiece(Guid.NewGuid(), "house_basic", 8, 0, 248) }; // world (8, 0, -8)

        // Wall next to house in negative chunk (0, -1) is valid.
        var ok = BuildingPreviewValidator.Evaluate(
            256, 0, -1, 14, 0, 248, 10, 0, -8, 5f, "wall_modular", catalog, existing, balances);
        Assert.True(ok.CanShowValidGhost);
        Assert.Equal(LocalBuildPreviewStatus.Ready, ok.Status);

        // Overlapping house rejected.
        var overlap = BuildingPreviewValidator.Evaluate(
            256, 0, -1, 10, 0, 248, 10, 0, -8, 5f, "house_basic", catalog, existing, balances);
        Assert.False(overlap.CanShowValidGhost);
        Assert.Equal(LocalBuildPreviewStatus.Occupied, overlap.Status);

        // Chunk boundary crossing rejected.
        var oob = BuildingPreviewValidator.Evaluate(
            256, 0, -1, 1, 0, 248, 1, 0, -8, 5f, "house_basic", catalog, existing, balances);
        Assert.Equal(LocalBuildPreviewStatus.OutOfBounds, oob.Status);

        // Too far away rejected.
        var far = BuildingPreviewValidator.Evaluate(
            256, 0, -1, 30, 0, 248, 200, 0, -8, 5f, "house_basic", catalog, existing, balances);
        Assert.Equal(LocalBuildPreviewStatus.OutOfRange, far.Status);

        // Steep slope rejected.
        var steep = BuildingPreviewValidator.Evaluate(
            256, 0, -1, 30, 0, 248, 30, 0, -8, 35f, "house_basic", catalog, existing, balances);
        Assert.Equal(LocalBuildPreviewStatus.SlopeTooSteep, steep.Status);

        // Insufficient resources rejected.
        var broke = BuildingPreviewValidator.Evaluate(
            256, 0, -1, 30, 0, 248, 30, 0, -8, 5f, "house_basic", catalog, existing,
            new Dictionary<string, long> { ["wood"] = 5, ["stone"] = 20 });
        Assert.Equal(LocalBuildPreviewStatus.InsufficientResources, broke.Status);

        // Invalid input rejected.
        var invalid = BuildingPreviewValidator.Evaluate(
            256, 0, -1, double.NaN, 0, 248, 10, 0, -8, 5f, "house_basic", catalog, existing, balances);
        Assert.Equal(LocalBuildPreviewStatus.Invalid, invalid.Status);
    }
}
