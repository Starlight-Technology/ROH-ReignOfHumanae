using MongoDB.Driver;

using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

internal static class TerrainFixtures
{
    public const string WorldId = "sandbox";
    public static readonly Guid OwnerId = new("03d1fa39-5778-4f54-84ee-3ea0d0955c2e");
    public static readonly Guid OtherId = new("8e398e16-5c0a-46b8-a578-3ef8d7d874d5");
    public static readonly Guid Mutation1 = new("f9c6b9bf-b92d-4a22-950b-9b28e79ed9f0");
    public static readonly Guid Mutation2 = new("4b1c7aee-a1f0-456c-9010-234b297e87ad");
    public static readonly Guid Mutation3 = new("8e8d9c05-2a67-48d6-b56e-c8a7a57e6207");
    public static readonly Guid Rollback1 = new("b7d6e1d2-a010-4b04-990e-6c0f1c72e3ee");
    public static readonly WorldManifest World = new(WorldId, 1, 1, 42, 256, 1);
    private static readonly PrefabCatalog Catalog = new(1, [new("piece", 2, 3, 4)]);

    public static TerrainPatchSpec Spec => new(4, 2, 2, 3, 2, 1);

    public static TerrainTileState BaseState()
    {
        float[] heights = new float[16];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = i / 16f;
        byte[] paint = new byte[8];
        for (int i = 0; i < paint.Length; i++)
            paint[i] = (byte)i;
        return new TerrainTileState(Spec, heights, paint, new byte[9], new byte[4]);
    }

    public static TerrainPatchCommand Patch1(Guid? mutation = null, long expected = 0) =>
        new(mutation ?? Mutation1, expected,
            [
                new TerrainHeightArea(1, 1, 2, 2, [0.1f, 0.2f, 0.3f, 0.4f])
            ],
            [
                new TerrainPaintArea(0, 0, 1, 2, 1, [9, 10]),
                new TerrainPaintArea(1, 1, 0, 1, 2, [7, 8])
            ],
            [new TerrainHoleArea(1, 1, 1, 1, [1])],
            [new TerrainDetailArea(0, 1, 1, 1, 1, [5])]);

    public static TerrainPatchCommand Patch2(Guid? mutation = null, long expected = 1) =>
        new(mutation ?? Mutation2, expected,
            [new TerrainHeightArea(0, 3, 3, 1, [0.11f, 0.22f, 0.33f])],
            [new TerrainPaintArea(0, 1, 0, 1, 1, [42])],
            [new TerrainHoleArea(0, 0, 1, 1, [1])],
            []);

    public static TerrainPatchCommand Patch3(Guid? mutation = null, long expected = 2) =>
        new(mutation ?? Mutation3, expected,
            [new TerrainHeightArea(3, 0, 1, 2, [0.9f, 0.8f])],
            [new TerrainPaintArea(1, 0, 0, 2, 2, [1, 2, 3, 4])],
            [new TerrainHoleArea(1, 1, 1, 1, [0])],
            [new TerrainDetailArea(0, 0, 0, 2, 2, [7, 8, 9, 10])]);

    public static TerrainTileState Apply(TerrainTileState state, TerrainPatchCommand command)
    {
        if (!TerrainPatchEngine.TryApply(state, command, out TerrainTileState? next))
            throw new InvalidOperationException("Fixture command is invalid.");
        return next!;
    }

    public static TerrainRepository Repository(IMongoDatabase database) =>
        new(database, World);

    public static ChunkRepository ChunkRepository(IMongoDatabase database) =>
        new(database, World, Catalog);
}
