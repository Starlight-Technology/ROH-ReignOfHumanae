using System.Buffers.Binary;

using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Test.World;

public class TerrainPatchEngineTests
{
    [Fact]
    public void SpecAndCodecRoundTripDeterministicallyAndRejectCorruption()
    {
        TerrainPatchSpec spec = TerrainFixtures.Spec;
        Assert.Equal(4, spec.HeightResolution);
        Assert.Equal(16, spec.HeightCount);
        Assert.Equal(8, spec.PaintCount);
        Assert.Equal(9, spec.HoleCount);
        Assert.Equal(4, spec.DetailCount);
        Assert.Equal(32 + 16 * 4 + 8 + 9 + 4, spec.EncodedSize);
        Assert.True(spec.IsCompatibleWith(TerrainFixtures.Spec));
        Assert.False(spec.IsCompatibleWith(new TerrainPatchSpec(4, 2, 2, 3, 2, 0)));
        Assert.False(spec.IsCompatibleWith(null));

        TerrainTileState state = TerrainFixtures.BaseState();
        byte[] encoded = TerrainStateCodec.Encode(state);
        Assert.Equal(spec.EncodedSize, encoded.Length);
        Assert.Equal(encoded, TerrainStateCodec.Encode(state));
        Assert.Equal(TerrainStateCodec.Hash(encoded), TerrainStateCodec.Hash(TerrainStateCodec.Encode(state)));
        Assert.Equal(64, TerrainStateCodec.Hash(encoded).Length);

        TerrainTileState decoded = TerrainStateCodec.Decode(encoded);
        Assert.Equal(state.Heights, decoded.Heights);
        Assert.Equal(state.Paint, decoded.Paint);
        Assert.Equal(state.Holes, decoded.Holes);
        Assert.Equal(state.Details, decoded.Details);
        Assert.True(state.Spec.IsCompatibleWith(decoded.Spec));

        byte[] trailing = [.. encoded, 0];
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(trailing));
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(encoded[..^1]));
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode([]));
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(null!));

        byte[] badMagic = (byte[])encoded.Clone();
        badMagic[0] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(badMagic));

        byte[] nanHeight = (byte[])encoded.Clone();
        BinaryPrimitives.WriteSingleLittleEndian(nanHeight.AsSpan(32, 4), float.NaN);
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(nanHeight));

        byte[] highHeight = (byte[])encoded.Clone();
        BinaryPrimitives.WriteSingleLittleEndian(highHeight.AsSpan(32, 4), 1.01f);
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(highHeight));

        byte[] badHole = (byte[])encoded.Clone();
        badHole[32 + 16 * 4 + 8] = 2;
        Assert.Throws<InvalidDataException>(() => TerrainStateCodec.Decode(badHole));
    }

    [Fact]
    public void SpecAndAreaConstructorsEnforceBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TerrainPatchSpec(0, 2, 1, 2, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TerrainPatchSpec(TerrainPatchSpec.MaxResolution + 1, 2, 1, 2, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TerrainPatchSpec(2, 2, 0, 2, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TerrainPatchSpec(2, 2, TerrainPatchSpec.MaxLayers + 1, 2, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TerrainPatchSpec(2, 2, 1, 2, 2, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TerrainPatchSpec(2, 2, 1, 2, 2, TerrainPatchSpec.MaxLayers + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TerrainPatchSpec(4097, 4097, 16, 4097, 4097, 16));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TerrainHeightArea(0, 0, 0, 1, []));
        Assert.Throws<ArgumentException>(() => new TerrainHeightArea(0, 0, 2, 2, [0.1f]));
        Assert.Throws<ArgumentException>(() => new TerrainPaintArea(0, 0, 0, 2, 2, [1]));
        Assert.Throws<ArgumentException>(() => new TerrainHoleArea(0, 0, 2, 2, [0]));
        Assert.Throws<ArgumentException>(() => new TerrainDetailArea(0, 0, 0, 2, 2, [1]));
        Assert.Throws<ArgumentException>(() =>
            new TerrainPatchCommand(Guid.NewGuid(), 0, null!, [], [], []));
        Assert.Throws<ArgumentException>(() =>
            new TerrainPatchCommand(Guid.NewGuid(), 0, [null!], [], [], []));

        float[] source = [0.25f];
        TerrainHeightArea area = new(0, 0, 1, 1, source);
        source[0] = 0.9f;
        Assert.Equal(0.25f, Assert.Single(area.Values));
    }

    [Fact]
    public void EngineAppliesAllTerrainLayersWithoutMutatingTheBaseTile()
    {
        TerrainTileState baseState = TerrainFixtures.BaseState();
        float[] baseHeights = (float[])baseState.Heights.Clone();
        byte[] basePaint = (byte[])baseState.Paint.Clone();
        byte[] baseHoles = (byte[])baseState.Holes.Clone();
        byte[] baseDetails = (byte[])baseState.Details.Clone();

        TerrainPatchCommand command = TerrainFixtures.Patch1();
        Assert.True(TerrainPatchEngine.Validate(baseState.Spec, command));
        Assert.True(TerrainPatchEngine.TryApply(baseState, command, out TerrainTileState? next));
        Assert.NotNull(next);

        Assert.Equal(0.1f, next!.Heights[1 * 4 + 1]);
        Assert.Equal(0.2f, next.Heights[1 * 4 + 2]);
        Assert.Equal(0.3f, next.Heights[2 * 4 + 1]);
        Assert.Equal(0.4f, next.Heights[2 * 4 + 2]);
        Assert.Equal(baseHeights[0], next.Heights[0]);
        Assert.Equal(baseHeights[15], next.Heights[15]);
        Assert.Equal((byte)9, next.Paint[0 * 4 + 1 * 2 + 0]);
        Assert.Equal((byte)10, next.Paint[0 * 4 + 1 * 2 + 1]);
        Assert.Equal((byte)7, next.Paint[1 * 4 + 0 * 2 + 1]);
        Assert.Equal((byte)8, next.Paint[1 * 4 + 1 * 2 + 1]);
        Assert.Equal((byte)1, next.Holes[1 * 3 + 1]);
        Assert.Equal((byte)5, next.Details[1 * 2 + 1]);

        Assert.Equal(baseHeights, baseState.Heights);
        Assert.Equal(basePaint, baseState.Paint);
        Assert.Equal(baseHoles, baseState.Holes);
        Assert.Equal(baseDetails, baseState.Details);

        TerrainTileState second = TerrainFixtures.Apply(next, TerrainFixtures.Patch2());
        Assert.Equal((byte)1, second.Holes[0]);
        Assert.Equal((byte)42, second.Paint[1]);
        Assert.Equal(baseHeights[1], next.Heights[1]);
        TerrainTileState third = TerrainFixtures.Apply(second, TerrainFixtures.Patch3());
        Assert.Equal((byte)0, third.Holes[4]);

        string hash = TerrainPatchEngine.HashCommand(command);
        Assert.Equal(hash, TerrainPatchEngine.HashCommand(TerrainFixtures.Patch1()));
        Assert.Equal(64, hash.Length);
        Assert.NotEqual(hash, TerrainPatchEngine.HashCommand(TerrainFixtures.Patch1(Guid.NewGuid())));
        Assert.NotEqual(hash, TerrainPatchEngine.HashCommand(TerrainFixtures.Patch1(expected: 1)));
        Assert.NotEqual(hash, TerrainPatchEngine.HashCommand(TerrainFixtures.Patch2()));
    }

    [Fact]
    public void EngineRejectsInvalidCommandsAtomically()
    {
        TerrainTileState baseState = TerrainFixtures.BaseState();
        static TerrainPatchCommand Build(TerrainHeightArea[]? heights = null,
            TerrainPaintArea[]? paint = null, TerrainHoleArea[]? holes = null,
            TerrainDetailArea[]? details = null, Guid? mutation = null, long expected = 0) =>
            new(mutation ?? Guid.NewGuid(), expected, heights ?? [], paint ?? [], holes ?? [], details ?? []);

        TerrainHeightArea[] many = Enumerable.Range(0, TerrainPatchSpec.MaxAreasPerPatch + 1)
            .Select(_ => new TerrainHeightArea(0, 0, 1, 1, [0.5f])).ToArray();
        TerrainPatchCommand[] invalid =
        [
            Build([new TerrainHeightArea(0, 0, 1, 1, [0.5f])], mutation: Guid.Empty),
            Build([new TerrainHeightArea(0, 0, 1, 1, [0.5f])], expected: -1),
            Build([new TerrainHeightArea(0, 0, 1, 1, [0.5f])], expected: long.MaxValue),
            Build(),
            Build([new TerrainHeightArea(-1, 0, 1, 1, [0.5f])]),
            Build([new TerrainHeightArea(0, -1, 1, 1, [0.5f])]),
            Build([new TerrainHeightArea(4, 0, 1, 1, [0.5f])]),
            Build([new TerrainHeightArea(3, 0, 2, 1, [0.5f, 0.5f])]),
            Build([new TerrainHeightArea(0, 0, 1, 1, [-0.01f])]),
            Build([new TerrainHeightArea(0, 0, 1, 1, [1.01f])]),
            Build([new TerrainHeightArea(0, 0, 1, 1, [float.NaN])]),
            Build(paint: [new TerrainPaintArea(-1, 0, 0, 1, 1, [1])]),
            Build(paint: [new TerrainPaintArea(2, 0, 0, 1, 1, [1])]),
            Build(paint: [new TerrainPaintArea(0, 1, 0, 2, 1, [1, 2])]),
            Build(holes: [new TerrainHoleArea(2, 0, 2, 1, [0, 1])]),
            Build(holes: [new TerrainHoleArea(0, 0, 1, 1, [2])]),
            Build(details: [new TerrainDetailArea(-1, 0, 0, 1, 1, [1])]),
            Build(details: [new TerrainDetailArea(1, 0, 0, 1, 1, [1])]),
            Build(details: [new TerrainDetailArea(0, 2, 0, 1, 1, [1])]),
            Build(heights: many)
        ];

        foreach (TerrainPatchCommand command in invalid)
        {
            Assert.False(TerrainPatchEngine.Validate(baseState.Spec, command));
            Assert.False(TerrainPatchEngine.TryApply(baseState, command, out TerrainTileState? next));
            Assert.Null(next);
        }

        TerrainTileState untouched = TerrainFixtures.BaseState();
        Assert.Equal(TerrainStateCodec.Encode(untouched), TerrainStateCodec.Encode(baseState));

        TerrainPatchCommand edge = Build([new TerrainHeightArea(3, 3, 1, 1, [1f])]);
        Assert.True(TerrainPatchEngine.Validate(baseState.Spec, edge));
        Assert.True(TerrainPatchEngine.TryApply(baseState, edge, out _));
    }
}
