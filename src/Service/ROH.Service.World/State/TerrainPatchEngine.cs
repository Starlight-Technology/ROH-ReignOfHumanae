using ROH.StandardModels.World;

namespace ROH.Service.World.State;

// Validates the complete command before touching a copy of the current terrain.
public static class TerrainPatchEngine
{
    public static bool TryApply(TerrainTileState current, TerrainPatchCommand command,
        out TerrainTileState? next)
    {
        if (current == null)
            throw new ArgumentNullException(nameof(current));
        if (command == null)
            throw new ArgumentNullException(nameof(command));

        next = null;
        TerrainPatchSpec spec = current.Spec;
        if (!Validate(spec, command))
            return false;

        float[] heights = (float[])current.Heights.Clone();
        byte[] paint = (byte[])current.Paint.Clone();
        byte[] holes = (byte[])current.Holes.Clone();
        byte[] details = (byte[])current.Details.Clone();

        foreach (var area in command.Heights)
            Write(heights, spec.HeightResolution, area.XOrigin, area.ZOrigin, area.Width, area.Height,
                area.Values);
        foreach (var area in command.Paint)
            WritePlane(paint, spec.PaintResolution, area.Layer, area.XOrigin, area.ZOrigin,
                area.Width, area.Height, area.Values);
        foreach (var area in command.Holes)
            Write(holes, spec.HoleResolution, area.XOrigin, area.ZOrigin, area.Width, area.Height,
                area.Values);
        foreach (var area in command.Details)
            WritePlane(details, spec.DetailResolution, area.Layer, area.XOrigin, area.ZOrigin,
                area.Width, area.Height, area.Values);

        next = new TerrainTileState(spec, heights, paint, holes, details);
        return true;
    }

    public static string HashCommand(TerrainPatchCommand command)
    {
        if (command == null)
            throw new ArgumentNullException(nameof(command));

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(command.MutationId.ToByteArray());
            writer.Write(command.ExpectedRevision);
            WriteAreas(writer, command.Heights, area =>
            {
                writer.Write(area.XOrigin);
                writer.Write(area.ZOrigin);
                writer.Write(area.Width);
                writer.Write(area.Height);
                foreach (float value in area.Values)
                    writer.Write(value);
            });
            WriteAreas(writer, command.Paint, area =>
            {
                writer.Write(area.Layer);
                writer.Write(area.XOrigin);
                writer.Write(area.ZOrigin);
                writer.Write(area.Width);
                writer.Write(area.Height);
                writer.Write(area.Values);
            });
            WriteAreas(writer, command.Holes, area =>
            {
                writer.Write(area.XOrigin);
                writer.Write(area.ZOrigin);
                writer.Write(area.Width);
                writer.Write(area.Height);
                writer.Write(area.Values);
            });
            WriteAreas(writer, command.Details, area =>
            {
                writer.Write(area.Layer);
                writer.Write(area.XOrigin);
                writer.Write(area.ZOrigin);
                writer.Write(area.Width);
                writer.Write(area.Height);
                writer.Write(area.Values);
            });
        }
        return TerrainStateCodec.Hash(stream.ToArray());
    }

    private static void WriteAreas<T>(BinaryWriter writer, T[] areas, Action<T> write)
    {
        writer.Write(areas.Length);
        foreach (var area in areas)
            write(area);
    }

    public static bool Validate(TerrainPatchSpec spec, TerrainPatchCommand command)
    {
        if (spec == null)
            throw new ArgumentNullException(nameof(spec));
        if (command == null)
            throw new ArgumentNullException(nameof(command));
        if (command.MutationId == Guid.Empty || command.ExpectedRevision < 0 ||
            command.ExpectedRevision == long.MaxValue)
            return false;
        if (command.Heights.Length + command.Paint.Length + command.Holes.Length +
            command.Details.Length == 0)
            return false;
        if (command.Heights.Length > TerrainPatchSpec.MaxAreasPerPatch ||
            command.Paint.Length > TerrainPatchSpec.MaxAreasPerPatch ||
            command.Holes.Length > TerrainPatchSpec.MaxAreasPerPatch ||
            command.Details.Length > TerrainPatchSpec.MaxAreasPerPatch)
            return false;

        long cells = 0;
        foreach (var area in command.Heights)
        {
            if (!Fits(area.XOrigin, area.ZOrigin, area.Width, area.Height, spec.HeightResolution))
                return false;
            foreach (float value in area.Values)
                if (!(value >= 0 && value <= 1))
                    return false;
            if (!AddCells(ref cells, area.Width, area.Height, spec.MaxPatchCells))
                return false;
        }
        foreach (var area in command.Paint)
        {
            if (area.Layer < 0 || area.Layer >= spec.PaintLayers ||
                !Fits(area.XOrigin, area.ZOrigin, area.Width, area.Height, spec.PaintResolution))
                return false;
            if (!AddCells(ref cells, area.Width, area.Height, spec.MaxPatchCells))
                return false;
        }
        foreach (var area in command.Holes)
        {
            if (!Fits(area.XOrigin, area.ZOrigin, area.Width, area.Height, spec.HoleResolution))
                return false;
            foreach (byte value in area.Values)
                if (value > 1)
                    return false;
            if (!AddCells(ref cells, area.Width, area.Height, spec.MaxPatchCells))
                return false;
        }
        foreach (var area in command.Details)
        {
            if (area.Layer < 0 || area.Layer >= spec.DetailLayers ||
                !Fits(area.XOrigin, area.ZOrigin, area.Width, area.Height, spec.DetailResolution))
                return false;
            if (!AddCells(ref cells, area.Width, area.Height, spec.MaxPatchCells))
                return false;
        }
        return true;
    }

    private static bool AddCells(ref long total, int width, int height, int limit)
    {
        total += (long)width * height;
        return total <= limit;
    }

    private static bool Fits(int x, int z, int width, int height, int resolution) =>
        x >= 0 && z >= 0 && width > 0 && height > 0 &&
        x <= resolution - width && z <= resolution - height;

    private static void Write(float[] target, int resolution, int x, int z,
        int width, int height, float[] values)
    {
        for (int row = 0; row < height; row++)
            Array.Copy(values, row * width, target, (z + row) * resolution + x, width);
    }

    private static void Write(byte[] target, int resolution, int x, int z,
        int width, int height, byte[] values)
    {
        for (int row = 0; row < height; row++)
            Array.Copy(values, row * width, target, (z + row) * resolution + x, width);
    }

    private static void WritePlane(byte[] target, int resolution, int layer, int x, int z,
        int width, int height, byte[] values)
    {
        int offset = checked(layer * resolution * resolution);
        for (int row = 0; row < height; row++)
            Array.Copy(values, row * width, target, offset + (z + row) * resolution + x, width);
    }
}
