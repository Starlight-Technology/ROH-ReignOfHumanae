using System;
using System.IO;
using System.Security.Cryptography;

namespace ROH.StandardModels.World
{
    // Server-authoritative terrain grids for a single chunk. Resolutions are
    // configurable per world; the encoded state is an immutable versioned blob.
    public sealed class TerrainPatchSpec
    {
        public const int MaxResolution = 4097;
        public const int MaxLayers = 16;
        public const int MaxAreasPerPatch = 64;
        public const int MaxStateBytes = 12 * 1024 * 1024;
        public const int HeaderBytes = 32;

        public int HeightResolution { get; }
        public int PaintResolution { get; }
        public int PaintLayers { get; }
        public int HoleResolution { get; }
        public int DetailResolution { get; }
        public int DetailLayers { get; }

        public int HeightCount { get; }
        public int PaintCount { get; }
        public int HoleCount { get; }
        public int DetailCount { get; }
        public int EncodedSize { get; }
        public int MaxPatchCells { get; }

        public TerrainPatchSpec(int heightResolution, int paintResolution, int paintLayers,
            int holeResolution, int detailResolution, int detailLayers)
        {
            ValidateResolution(heightResolution, nameof(heightResolution));
            ValidateResolution(paintResolution, nameof(paintResolution));
            ValidateResolution(holeResolution, nameof(holeResolution));
            ValidateResolution(detailResolution, nameof(detailResolution));
            if (paintLayers < 1 || paintLayers > MaxLayers)
                throw new ArgumentOutOfRangeException(nameof(paintLayers));
            if (detailLayers < 0 || detailLayers > MaxLayers)
                throw new ArgumentOutOfRangeException(nameof(detailLayers));

            HeightResolution = heightResolution;
            PaintResolution = paintResolution;
            PaintLayers = paintLayers;
            HoleResolution = holeResolution;
            DetailResolution = detailResolution;
            DetailLayers = detailLayers;

            HeightCount = checked(heightResolution * heightResolution);
            PaintCount = checked(paintResolution * paintResolution * paintLayers);
            HoleCount = checked(holeResolution * holeResolution);
            DetailCount = checked(detailResolution * detailResolution * detailLayers);

            long bytes = HeaderBytes + (long)HeightCount * sizeof(float) + PaintCount + HoleCount + DetailCount;
            if (bytes > MaxStateBytes)
                throw new ArgumentOutOfRangeException(nameof(heightResolution), "Terrain state exceeds the blob limit.");
            EncodedSize = (int)bytes;

            long cells = (long)HeightCount + PaintCount + HoleCount + DetailCount;
            MaxPatchCells = cells > int.MaxValue ? int.MaxValue : (int)cells;
        }

        public bool IsCompatibleWith(TerrainPatchSpec? other) =>
            other != null && HeightResolution == other.HeightResolution &&
            PaintResolution == other.PaintResolution && PaintLayers == other.PaintLayers &&
            HoleResolution == other.HoleResolution && DetailResolution == other.DetailResolution &&
            DetailLayers == other.DetailLayers;

        private static void ValidateResolution(int value, string name)
        {
            if (value < 1 || value > MaxResolution)
                throw new ArgumentOutOfRangeException(name);
        }
    }

    public sealed class TerrainHeightArea
    {
        public int XOrigin { get; }
        public int ZOrigin { get; }
        public int Width { get; }
        public int Height { get; }
        public float[] Values { get; }

        public TerrainHeightArea(int xOrigin, int zOrigin, int width, int height, float[] values)
        {
            if (width <= 0)
                throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0)
                throw new ArgumentOutOfRangeException(nameof(height));
            if (values == null || values.Length != checked(width * height))
                throw new ArgumentException("Height area values do not match its dimensions.", nameof(values));
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = (float[])values.Clone();
        }
    }

    public sealed class TerrainPaintArea
    {
        public int Layer { get; }
        public int XOrigin { get; }
        public int ZOrigin { get; }
        public int Width { get; }
        public int Height { get; }
        public byte[] Values { get; }

        public TerrainPaintArea(int layer, int xOrigin, int zOrigin, int width, int height, byte[] values)
        {
            if (width <= 0)
                throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0)
                throw new ArgumentOutOfRangeException(nameof(height));
            if (values == null || values.Length != checked(width * height))
                throw new ArgumentException("Paint area values do not match its dimensions.", nameof(values));
            Layer = layer;
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = (byte[])values.Clone();
        }
    }

    public sealed class TerrainHoleArea
    {
        public int XOrigin { get; }
        public int ZOrigin { get; }
        public int Width { get; }
        public int Height { get; }
        public byte[] Values { get; }

        public TerrainHoleArea(int xOrigin, int zOrigin, int width, int height, byte[] values)
        {
            if (width <= 0)
                throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0)
                throw new ArgumentOutOfRangeException(nameof(height));
            if (values == null || values.Length != checked(width * height))
                throw new ArgumentException("Hole area values do not match its dimensions.", nameof(values));
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = (byte[])values.Clone();
        }
    }

    public sealed class TerrainDetailArea
    {
        public int Layer { get; }
        public int XOrigin { get; }
        public int ZOrigin { get; }
        public int Width { get; }
        public int Height { get; }
        public byte[] Values { get; }

        public TerrainDetailArea(int layer, int xOrigin, int zOrigin, int width, int height, byte[] values)
        {
            if (width <= 0)
                throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0)
                throw new ArgumentOutOfRangeException(nameof(height));
            if (values == null || values.Length != checked(width * height))
                throw new ArgumentException("Detail area values do not match its dimensions.", nameof(values));
            Layer = layer;
            XOrigin = xOrigin;
            ZOrigin = zOrigin;
            Width = width;
            Height = height;
            Values = (byte[])values.Clone();
        }
    }

    public sealed class TerrainPatchCommand
    {
        public Guid MutationId { get; }
        public long ExpectedRevision { get; }
        public TerrainHeightArea[] Heights { get; }
        public TerrainPaintArea[] Paint { get; }
        public TerrainHoleArea[] Holes { get; }
        public TerrainDetailArea[] Details { get; }

        public TerrainPatchCommand(Guid mutationId, long expectedRevision, TerrainHeightArea[] heights,
            TerrainPaintArea[] paint, TerrainHoleArea[] holes, TerrainDetailArea[] details)
        {
            MutationId = mutationId;
            ExpectedRevision = expectedRevision;
            Heights = Copy(heights, nameof(heights));
            Paint = Copy(paint, nameof(paint));
            Holes = Copy(holes, nameof(holes));
            Details = Copy(details, nameof(details));
        }

        private static T[] Copy<T>(T[]? values, string name) where T : class
        {
            if (values == null || Array.IndexOf(values, null) >= 0)
                throw new ArgumentException("Terrain edits are required.", name);
            return (T[])values.Clone();
        }
    }

    public sealed class TerrainRollbackCommand
    {
        public Guid MutationId { get; }
        public long ExpectedRevision { get; }
        public long TargetRevision { get; }

        public TerrainRollbackCommand(Guid mutationId, long expectedRevision, long targetRevision)
        {
            MutationId = mutationId;
            ExpectedRevision = expectedRevision;
            TargetRevision = targetRevision;
        }
    }

    public enum TerrainPatchStatus
    {
        Denied, Invalid, Throttled, Incompatible, Conflict, MutationIdReused, TargetNotFound, Replayed, Applied,
        PreviewApproved
    }

    public sealed class TerrainPatchReceipt
    {
        public Guid MutationId { get; }
        public TerrainPatchStatus Status { get; }
        public long Revision { get; }

        public TerrainPatchReceipt(Guid mutationId, TerrainPatchStatus status, long revision)
        {
            MutationId = mutationId;
            Status = status;
            Revision = revision;
        }
    }

    public sealed class TerrainTileState
    {
        public TerrainPatchSpec Spec { get; }
        public float[] Heights { get; }
        public byte[] Paint { get; }
        public byte[] Holes { get; }
        public byte[] Details { get; }

        public TerrainTileState(TerrainPatchSpec spec, float[] heights, byte[] paint, byte[] holes, byte[] details)
        {
            Spec = spec ?? throw new ArgumentNullException(nameof(spec));
            Heights = Copy(heights, spec.HeightCount, nameof(heights));
            Paint = Copy(paint, spec.PaintCount, nameof(paint));
            Holes = Copy(holes, spec.HoleCount, nameof(holes));
            Details = Copy(details, spec.DetailCount, nameof(details));
            foreach (float value in Heights)
                if (!(value >= 0 && value <= 1))
                    throw new ArgumentOutOfRangeException(nameof(heights));
            foreach (byte value in Holes)
                if (value > 1)
                    throw new ArgumentOutOfRangeException(nameof(holes));
        }

        public TerrainTileState Clone() => new TerrainTileState(Spec, Heights, Paint, Holes, Details);

        private static float[] Copy(float[]? source, int expected, string name)
        {
            if (source == null || source.Length != expected)
                throw new ArgumentException("Terrain array does not match the spec.", name);
            return (float[])source.Clone();
        }

        private static byte[] Copy(byte[]? source, int expected, string name)
        {
            if (source == null || source.Length != expected)
                throw new ArgumentException("Terrain array does not match the spec.", name);
            return (byte[])source.Clone();
        }
    }

    public static class TerrainStateCodec
    {
        private const int Magic = 0x54484F52;
        private const int Version = 1;

        // Deterministic little-endian blob for durable storage and hashes.
        public static byte[] Encode(TerrainTileState state)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            byte[] data = new byte[state.Spec.EncodedSize];
            using (var stream = new MemoryStream(data, writable: true))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic);
                writer.Write(Version);
                WriteSpec(writer, state.Spec);
                foreach (float value in state.Heights)
                    writer.Write(value);
                writer.Write(state.Paint);
                writer.Write(state.Holes);
                writer.Write(state.Details);
            }
            return data;
        }

        public static TerrainTileState Decode(byte[] data)
        {
            if (data == null || data.Length < TerrainPatchSpec.HeaderBytes ||
                data.Length > TerrainPatchSpec.MaxStateBytes)
                throw new InvalidDataException("Invalid terrain state payload.");

            try
            {
                using var stream = new MemoryStream(data, writable: false);
                using var reader = new BinaryReader(stream);
                if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version)
                    throw new InvalidDataException("Unsupported terrain state header.");
                TerrainPatchSpec spec = new TerrainPatchSpec(reader.ReadInt32(), reader.ReadInt32(),
                    reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                if (spec.EncodedSize != data.Length)
                    throw new InvalidDataException("Terrain state length does not match its spec.");

                var heights = new float[spec.HeightCount];
                for (int i = 0; i < heights.Length; i++)
                    heights[i] = reader.ReadSingle();
                byte[] paint = ReadBytes(reader, spec.PaintCount);
                byte[] holes = ReadBytes(reader, spec.HoleCount);
                byte[] details = ReadBytes(reader, spec.DetailCount);
                if (stream.Position != data.Length)
                    throw new InvalidDataException("Terrain state has trailing bytes.");
                return new TerrainTileState(spec, heights, paint, holes, details);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is EndOfStreamException)
            {
                throw new InvalidDataException("Invalid terrain state payload.", ex);
            }
        }

        public static string Hash(byte[] payload)
        {
            if (payload == null)
                throw new ArgumentNullException(nameof(payload));
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(payload)).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static void WriteSpec(BinaryWriter writer, TerrainPatchSpec spec)
        {
            writer.Write(spec.HeightResolution);
            writer.Write(spec.PaintResolution);
            writer.Write(spec.PaintLayers);
            writer.Write(spec.HoleResolution);
            writer.Write(spec.DetailResolution);
            writer.Write(spec.DetailLayers);
        }

        private static byte[] ReadBytes(BinaryReader reader, int count)
        {
            byte[] bytes = reader.ReadBytes(count);
            if (bytes.Length != count)
                throw new EndOfStreamException();
            return bytes;
        }
    }
}
