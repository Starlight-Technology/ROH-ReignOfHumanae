#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace ROH.WorldBuilder
{
    /// <summary>
    /// Decoded terrain state matching ROH.StandardModels.World.TerrainStateCodec
    /// (little-endian magic 0x54484F52, version 1, 32-byte header, max 12 MiB).
    /// </summary>
    public sealed class TerrainStateBlob
    {
        public const int Magic = 0x54484F52;
        public const int Version = 1;
        public const int HeaderBytes = 32;
        public const int MaxResolution = 4097;
        public const int MaxLayers = 16;
        public const int MaxStateBytes = 12 * 1024 * 1024;

        public int HeightResolution { get; }
        public int PaintResolution { get; }
        public int PaintLayers { get; }
        public int HoleResolution { get; }
        public int DetailResolution { get; }
        public int DetailLayers { get; }
        public float[] Heights { get; }
        public byte[] Paint { get; }
        public byte[] Holes { get; }
        public byte[] Details { get; }
        public string Sha256 { get; }

        private TerrainStateBlob(
            int heightResolution, int paintResolution, int paintLayers,
            int holeResolution, int detailResolution, int detailLayers,
            float[] heights, byte[] paint, byte[] holes, byte[] details, string sha256)
        {
            HeightResolution = heightResolution;
            PaintResolution = paintResolution;
            PaintLayers = paintLayers;
            HoleResolution = holeResolution;
            DetailResolution = detailResolution;
            DetailLayers = detailLayers;
            Heights = heights;
            Paint = paint;
            Holes = holes;
            Details = details;
            Sha256 = sha256;
        }

        public static string ComputeSha256(byte[] payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(payload);
                var sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static bool TryDecode(byte[]? payload, string? expectedSha256, out TerrainStateBlob? blob, out string error)
        {
            blob = null;
            if (payload == null || payload.Length < HeaderBytes || payload.Length > MaxStateBytes)
            {
                error = "Invalid terrain state payload size.";
                return false;
            }

            string actualHash = ComputeSha256(payload);
            if (!string.IsNullOrEmpty(expectedSha256))
            {
                string expected = expectedSha256!.Trim().ToLowerInvariant();
                if (expected.Length != 64 || !string.Equals(actualHash, expected, StringComparison.Ordinal))
                {
                    error = "Terrain state SHA-256 hash mismatch.";
                    return false;
                }
            }

            try
            {
                using (var stream = new MemoryStream(payload, writable: false))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version)
                    {
                        error = "Unsupported terrain state header.";
                        return false;
                    }

                    int heightRes = reader.ReadInt32();
                    int paintRes = reader.ReadInt32();
                    int paintLayers = reader.ReadInt32();
                    int holeRes = reader.ReadInt32();
                    int detailRes = reader.ReadInt32();
                    int detailLayers = reader.ReadInt32();

                    if (!IsValidResolution(heightRes) || !IsValidResolution(paintRes) ||
                        !IsValidResolution(holeRes) || !IsValidResolution(detailRes) ||
                        paintLayers < 1 || paintLayers > MaxLayers ||
                        detailLayers < 0 || detailLayers > MaxLayers)
                    {
                        error = "Terrain state dimensions are out of bounds.";
                        return false;
                    }

                    long heightCount = (long)heightRes * heightRes;
                    long paintCount = (long)paintRes * paintRes * paintLayers;
                    long holeCount = (long)holeRes * holeRes;
                    long detailCount = (long)detailRes * detailRes * detailLayers;
                    long expectedSize = HeaderBytes + heightCount * sizeof(float) + paintCount + holeCount + detailCount;
                    if (expectedSize != payload.Length)
                    {
                        error = "Terrain state length does not match header specification.";
                        return false;
                    }

                    var heights = new float[heightCount];
                    for (int i = 0; i < heights.Length; i++)
                    {
                        float h = reader.ReadSingle();
                        if (!(h >= 0f && h <= 1f))
                        {
                            error = "Terrain height sample out of [0, 1] range.";
                            return false;
                        }
                        heights[i] = h;
                    }

                    byte[] paint = reader.ReadBytes((int)paintCount);
                    byte[] holes = reader.ReadBytes((int)holeCount);
                    byte[] details = reader.ReadBytes((int)detailCount);

                    if (paint.Length != paintCount || holes.Length != holeCount || details.Length != detailCount ||
                        stream.Position != payload.Length)
                    {
                        error = "Terrain state payload is truncated or has trailing bytes.";
                        return false;
                    }

                    for (int i = 0; i < holes.Length; i++)
                    {
                        if (holes[i] > 1)
                        {
                            error = "Terrain hole value must be binary (0 or 1).";
                            return false;
                        }
                    }

                    blob = new TerrainStateBlob(
                        heightRes, paintRes, paintLayers, holeRes, detailRes, detailLayers,
                        heights, paint, holes, details, actualHash);
                    error = string.Empty;
                    return true;
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException || ex is IOException || ex is OverflowException)
            {
                error = "Failed to decode terrain state payload: " + ex.Message;
                return false;
            }
        }

        private static bool IsValidResolution(int value) => value >= 1 && value <= MaxResolution;
    }

    public sealed class TerrainBaselineSnapshot
    {
        public float[,] Heights { get; }
        public float[,,] Alphamaps { get; }
        public bool[,] Holes { get; }
        public int[][,] DetailLayers { get; }

        internal TerrainBaselineSnapshot(float[,] heights, float[,,] alphamaps, bool[,] holes, int[][,] detailLayers)
        {
            Heights = heights;
            Alphamaps = alphamaps;
            Holes = holes;
            DetailLayers = detailLayers;
        }
    }

    /// <summary>
    /// Applies verified server terrain blobs onto a Unity TerrainData instance and
    /// supports exact baseline capture/rollback. Validates the entire payload and
    /// target dimensions before mutating TerrainData.
    /// </summary>
    public static class UnityTerrainPatchApplier
    {
        public static TerrainBaselineSnapshot CaptureBaseline(TerrainData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            float[,] heights = data.GetHeights(0, 0, data.heightmapResolution, data.heightmapResolution);
            float[,,] alphamaps = data.GetAlphamaps(0, 0, data.alphamapWidth, data.alphamapHeight);
            bool[,] holes = data.GetHoles(0, 0, data.holesResolution, data.holesResolution);
            int detailCount = data.detailPrototypes != null ? data.detailPrototypes.Length : 0;
            var details = new int[detailCount][,];
            for (int layer = 0; layer < detailCount; layer++)
                details[layer] = data.GetDetailLayer(0, 0, data.detailWidth, data.detailHeight, layer);

            return new TerrainBaselineSnapshot(heights, alphamaps, holes, details);
        }

        public static void RestoreBaseline(TerrainData data, TerrainBaselineSnapshot snapshot)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            data.SetHeights(0, 0, snapshot.Heights);
            data.SetAlphamaps(0, 0, snapshot.Alphamaps);
            data.SetHoles(0, 0, snapshot.Holes);
            for (int layer = 0; layer < snapshot.DetailLayers.Length; layer++)
                data.SetDetailLayer(0, 0, layer, snapshot.DetailLayers[layer]);
            data.SyncHeightmap();
        }

        public static bool TryApplyBlob(TerrainData data, byte[]? payload, string? expectedSha256, out string error)
        {
            if (data == null)
            {
                error = "TerrainData is required.";
                return false;
            }

            if (!TerrainStateBlob.TryDecode(payload, expectedSha256, out TerrainStateBlob? blob, out error) || blob == null)
                return false;

            return TryApply(data, blob, out error);
        }

        public static bool TryApply(TerrainData data, TerrainStateBlob blob, out string error)
        {
            if (data == null)
            {
                error = "TerrainData is required.";
                return false;
            }
            if (blob == null)
            {
                error = "TerrainStateBlob is required.";
                return false;
            }

            if (data.heightmapResolution != blob.HeightResolution)
            {
                error = $"Heightmap resolution mismatch: terrain={data.heightmapResolution}, patch={blob.HeightResolution}.";
                return false;
            }
            if (data.alphamapWidth != blob.PaintResolution || data.alphamapHeight != blob.PaintResolution)
            {
                error = $"Alphamap resolution mismatch: terrain={data.alphamapWidth}x{data.alphamapHeight}, patch={blob.PaintResolution}.";
                return false;
            }
            if (data.alphamapLayers < blob.PaintLayers)
            {
                error = $"Terrain has {data.alphamapLayers} layer(s), patch requires {blob.PaintLayers}.";
                return false;
            }
            if (data.holesResolution != blob.HoleResolution)
            {
                error = $"Holes resolution mismatch: terrain={data.holesResolution}, patch={blob.HoleResolution}.";
                return false;
            }
            if (blob.DetailLayers > 0)
            {
                if (data.detailWidth != blob.DetailResolution || data.detailHeight != blob.DetailResolution)
                {
                    error = $"Detail resolution mismatch: terrain={data.detailWidth}x{data.detailHeight}, patch={blob.DetailResolution}.";
                    return false;
                }
                int protoCount = data.detailPrototypes != null ? data.detailPrototypes.Length : 0;
                if (protoCount < blob.DetailLayers)
                {
                    error = $"Terrain has {protoCount} detail prototype(s), patch requires {blob.DetailLayers}.";
                    return false;
                }
            }

            // Convert all layers before mutating TerrainData so failure leaves the terrain intact.
            int hRes = blob.HeightResolution;
            var heights = new float[hRes, hRes];
            for (int z = 0; z < hRes; z++)
            for (int x = 0; x < hRes; x++)
                heights[z, x] = blob.Heights[z * hRes + x];

            int pRes = blob.PaintResolution;
            int totalLayers = data.alphamapLayers;
            var alphamaps = new float[pRes, pRes, totalLayers];
            int planeSize = pRes * pRes;
            for (int z = 0; z < pRes; z++)
            for (int x = 0; x < pRes; x++)
            {
                float sum = 0f;
                int pixel = z * pRes + x;
                for (int layer = 0; layer < blob.PaintLayers; layer++)
                {
                    float v = blob.Paint[layer * planeSize + pixel] / 255f;
                    alphamaps[z, x, layer] = v;
                    sum += v;
                }
                if (sum <= 0.0001f)
                    alphamaps[z, x, 0] = 1f;
                else
                    for (int layer = 0; layer < blob.PaintLayers; layer++)
                        alphamaps[z, x, layer] /= sum;
            }

            // Server state: 1 = hole (cutout), 0 = solid. Unity SetHoles: false = hole, true = solid.
            int holeRes = blob.HoleResolution;
            var holes = new bool[holeRes, holeRes];
            for (int z = 0; z < holeRes; z++)
            for (int x = 0; x < holeRes; x++)
                holes[z, x] = blob.Holes[z * holeRes + x] == 0;

            data.SetHeights(0, 0, heights);
            data.SetAlphamaps(0, 0, alphamaps);
            data.SetHoles(0, 0, holes);

            if (blob.DetailLayers > 0)
            {
                int dRes = blob.DetailResolution;
                int detailPlane = dRes * dRes;
                for (int layer = 0; layer < blob.DetailLayers; layer++)
                {
                    var grid = new int[dRes, dRes];
                    int offset = layer * detailPlane;
                    for (int z = 0; z < dRes; z++)
                    for (int x = 0; x < dRes; x++)
                        grid[z, x] = blob.Details[offset + z * dRes + x];
                    data.SetDetailLayer(0, 0, layer, grid);
                }
            }

            data.SyncHeightmap();
            error = string.Empty;
            return true;
        }
    }
}
