#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using ROH.WorldBuilder;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public sealed class TerrainPatchPlayModeTests
{
    private static byte[] EncodeServerBlob(
        int heightRes, int paintRes, int paintLayers, int holeRes, int detailRes, int detailLayers,
        float[] heights, byte[] paint, byte[] holes, byte[] details)
    {
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0x54484F52); // Magic from ROH.StandardModels.World.TerrainStateCodec
            writer.Write(1);          // Version
            writer.Write(heightRes);
            writer.Write(paintRes);
            writer.Write(paintLayers);
            writer.Write(holeRes);
            writer.Write(detailRes);
            writer.Write(detailLayers);
            for (int i = 0; i < heights.Length; i++) writer.Write(heights[i]);
            writer.Write(paint);
            writer.Write(holes);
            writer.Write(details);
            return stream.ToArray();
        }
    }

    [UnityTest]
    public IEnumerator AppliesVerifiedPatchToUnityTerrainAndRestoresBaseline()
    {
        Assert.IsTrue(Application.isPlaying);
        const int heightRes = 33;
        const int paintRes = 16;
        const int paintLayers = 2;
        const int holeRes = 32; // Unity holesResolution == heightmapResolution - 1
        const int detailRes = 16;
        const int detailLayers = 1;

        var data = new TerrainData
        {
            heightmapResolution = heightRes,
            alphamapResolution = paintRes,
            size = new Vector3(64f, 40f, 64f)
        };
        data.SetDetailResolution(detailRes, 8);
        data.terrainLayers = new[]
        {
            new TerrainLayer { name = "Layer0" },
            new TerrainLayer { name = "Layer1" }
        };
        data.detailPrototypes = new[]
        {
            new DetailPrototype { usePrototypeMesh = false, renderMode = DetailRenderMode.Grass }
        };

        var go = Terrain.CreateTerrainGameObject(data);
        var terrain = go.GetComponent<Terrain>();
        try
        {
            TerrainBaselineSnapshot baseline = UnityTerrainPatchApplier.CaptureBaseline(data);
            Assert.AreEqual(0f, terrain.SampleHeight(new Vector3(32f, 0f, 32f)), 0.01f);

            var heights = new float[heightRes * heightRes];
            heights[16 * heightRes + 16] = 0.5f; // Center raised to 20m

            var paint = new byte[paintRes * paintRes * paintLayers];
            paint[1 * paintRes * paintRes + 8 * paintRes + 8] = 255; // Layer 1 full weight at (8,8)

            var holes = new byte[holeRes * holeRes];
            holes[4 * holeRes + 5] = 1; // Server 1 => Unity hole (false)

            var details = new byte[detailRes * detailRes * detailLayers];
            details[3 * detailRes + 2] = 7;

            byte[] blob = EncodeServerBlob(heightRes, paintRes, paintLayers, holeRes, detailRes, detailLayers,
                heights, paint, holes, details);
            string sha = TerrainStateBlob.ComputeSha256(blob);

            Assert.IsTrue(UnityTerrainPatchApplier.TryApplyBlob(data, blob, sha, out string error), error);
            yield return null;

            Assert.AreEqual(20f, data.GetHeight(16, 16), 0.1f);
            Assert.AreEqual(20f, terrain.SampleHeight(new Vector3(32f, 0f, 32f)), 0.1f);
            float[,,] alphas = data.GetAlphamaps(8, 8, 1, 1);
            Assert.AreEqual(1f, alphas[0, 0, 1], 0.001f);
            Assert.IsFalse(data.GetHoles(5, 4, 1, 1)[0, 0], "Expected hole cutout at (5,4)");
            Assert.IsTrue(data.GetHoles(0, 0, 1, 1)[0, 0], "Expected solid terrain at (0,0)");
            Assert.AreEqual(7, data.GetDetailLayer(2, 3, 1, 1, 0)[0, 0]);

            // Rollback restores baseline exactly.
            UnityTerrainPatchApplier.RestoreBaseline(data, baseline);
            yield return null;
            Assert.AreEqual(0f, data.GetHeight(16, 16), 0.001f);
            Assert.IsTrue(data.GetHoles(5, 4, 1, 1)[0, 0]);
            Assert.AreEqual(0, data.GetDetailLayer(2, 3, 1, 1, 0)[0, 0]);
        }
        finally
        {
            Object.Destroy(go);
            Object.Destroy(data);
        }
    }

    [Test]
    public void RejectsTamperedCorruptedAndMismatchedBlobsWithoutMutatingTerrain()
    {
        var data = new TerrainData
        {
            heightmapResolution = 33,
            alphamapResolution = 16,
            size = new Vector3(64f, 40f, 64f)
        };
        data.SetDetailResolution(16, 8);
        data.terrainLayers = new[] { new TerrainLayer { name = "Layer0" } };

        try
        {
            var heights = new float[33 * 33];
            heights[0] = 0.75f;
            var paint = new byte[16 * 16];
            var holes = new byte[32 * 32];
            byte[] blob = EncodeServerBlob(33, 16, 1, 32, 16, 0, heights, paint, holes, Array.Empty<byte>());
            string sha = TerrainStateBlob.ComputeSha256(blob);

            // Tampered hash rejected.
            Assert.IsFalse(UnityTerrainPatchApplier.TryApplyBlob(data, blob, new string('0', 64), out _));
            Assert.AreEqual(0f, data.GetHeight(0, 0), 0.0001f);

            // Bad magic rejected.
            byte[] badMagic = (byte[])blob.Clone();
            badMagic[0] ^= 0xFF;
            Assert.IsFalse(UnityTerrainPatchApplier.TryApplyBlob(data, badMagic, null, out _));

            // Trailing byte rejected.
            byte[] trailing = new byte[blob.Length + 1];
            Array.Copy(blob, trailing, blob.Length);
            Assert.IsFalse(UnityTerrainPatchApplier.TryApplyBlob(data, trailing, null, out _));

            // Non-binary hole rejected.
            byte[] badHole = (byte[])blob.Clone();
            badHole[32 + 33 * 33 * 4 + 16 * 16] = 2;
            Assert.IsFalse(UnityTerrainPatchApplier.TryApplyBlob(data, badHole, null, out _));

            // Resolution mismatch rejected without mutating terrain.
            byte[] mismatch = EncodeServerBlob(65, 16, 1, 64, 16, 0, new float[65 * 65], new byte[16 * 16], new byte[64 * 64], Array.Empty<byte>());
            Assert.IsFalse(UnityTerrainPatchApplier.TryApplyBlob(data, mismatch, null, out _));
            Assert.AreEqual(0f, data.GetHeight(0, 0), 0.0001f);

            // Valid blob succeeds afterward.
            Assert.IsTrue(UnityTerrainPatchApplier.TryApplyBlob(data, blob, sha, out string error), error);
            Assert.AreEqual(30f, data.GetHeight(0, 0), 0.1f);
        }
        finally
        {
            Object.Destroy(data);
        }
    }
}
#endif