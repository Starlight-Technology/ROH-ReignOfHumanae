using ROH.Service.World.State;
using ROH.StandardModels.World;

namespace ROH.Service.World.Architect;

/// <summary>
/// Maps a semantic architect terrain edit in local chunk meters onto the
/// configured tile grid. All bounds and values are validated before creating
/// the immutable terrain patch command.
/// </summary>
internal static class ArchitectTerrainPatchBuilder
{
    public static bool TryBuild(TerrainPatchSpec spec, int chunkSizeMeters, ArchitectTerrainEdit edit,
        Guid mutationId, long expectedRevision, out TerrainPatchCommand? command, out string reason)
    {
        command = null;
        reason = string.Empty;
        if (spec is null)
        {
            reason = "Terrain spec is required.";
            return false;
        }
        if (chunkSizeMeters <= 0)
        {
            reason = "Chunk size is invalid.";
            return false;
        }
        if (mutationId == Guid.Empty || expectedRevision < 0 || expectedRevision == long.MaxValue)
        {
            reason = "Invalid terrain mutation or revision.";
            return false;
        }
        if (edit is null)
        {
            reason = "Terrain edit is required.";
            return false;
        }
        if (!double.IsFinite(edit.LocalX) || !double.IsFinite(edit.LocalZ) ||
            !double.IsFinite(edit.SizeX) || !double.IsFinite(edit.SizeZ) ||
            edit.SizeX <= 0 || edit.SizeZ <= 0)
        {
            reason = "Terrain edit bounds are invalid.";
            return false;
        }

        double minX = edit.LocalX - edit.SizeX / 2.0;
        double maxX = edit.LocalX + edit.SizeX / 2.0;
        double minZ = edit.LocalZ - edit.SizeZ / 2.0;
        double maxZ = edit.LocalZ + edit.SizeZ / 2.0;
        if (minX < 0 || minZ < 0 || maxX > chunkSizeMeters || maxZ > chunkSizeMeters)
        {
            reason = "Terrain edit is outside the chunk bounds.";
            return false;
        }

        var heights = new List<TerrainHeightArea>();
        var paint = new List<TerrainPaintArea>();
        var holes = new List<TerrainHoleArea>();
        switch (edit.Kind)
        {
            case ArchitectTerrainEditKind.GradePad:
                if (!TryHeight(spec, chunkSizeMeters, edit, heights, out reason)) return false;
                break;
            case ArchitectTerrainEditKind.PaintSurface:
                if (!TryPaint(spec, chunkSizeMeters, edit, paint, out reason)) return false;
                break;
            case ArchitectTerrainEditKind.CarveOpening:
                if (!TryHoles(spec, chunkSizeMeters, edit, holes, out reason)) return false;
                break;
            case ArchitectTerrainEditKind.Road:
                if (!TryHeight(spec, chunkSizeMeters, edit, heights, out reason)) return false;
                if (!TryPaint(spec, chunkSizeMeters, edit, paint, out reason)) return false;
                break;
            default:
                reason = "Unknown terrain edit kind.";
                return false;
        }

        command = new TerrainPatchCommand(mutationId, expectedRevision,
            heights.ToArray(), paint.ToArray(), holes.ToArray(), []);
        if (!TerrainPatchEngine.Validate(spec, command))
        {
            command = null;
            reason = "Terrain patch is invalid.";
            return false;
        }
        return true;
    }

    private static bool TryHeight(TerrainPatchSpec spec, int chunkSizeMeters, ArchitectTerrainEdit edit,
        List<TerrainHeightArea> target, out string reason)
    {
        reason = string.Empty;
        if (!float.IsFinite(edit.Height) || edit.Height < 0 || edit.Height > 1)
        {
            reason = "Terrain height is out of range.";
            return false;
        }
        if (!TryMap(edit.LocalX - edit.SizeX / 2.0, edit.LocalX + edit.SizeX / 2.0,
                edit.LocalZ - edit.SizeZ / 2.0, edit.LocalZ + edit.SizeZ / 2.0,
                chunkSizeMeters, spec.HeightResolution, out int x, out int z, out int width, out int height))
        {
            reason = "Terrain height area is empty.";
            return false;
        }
        float[] values = new float[checked(width * height)];
        Array.Fill(values, edit.Height);
        target.Add(new TerrainHeightArea(x, z, width, height, values));
        return true;
    }

    private static bool TryPaint(TerrainPatchSpec spec, int chunkSizeMeters, ArchitectTerrainEdit edit,
        List<TerrainPaintArea> target, out string reason)
    {
        reason = string.Empty;
        if (edit.Layer < 0 || edit.Layer >= spec.PaintLayers)
        {
            reason = "Terrain paint layer is out of range.";
            return false;
        }
        if (!TryMap(edit.LocalX - edit.SizeX / 2.0, edit.LocalX + edit.SizeX / 2.0,
                edit.LocalZ - edit.SizeZ / 2.0, edit.LocalZ + edit.SizeZ / 2.0,
                chunkSizeMeters, spec.PaintResolution, out int x, out int z, out int width, out int height))
        {
            reason = "Terrain paint area is empty.";
            return false;
        }
        byte[] values = new byte[checked(width * height)];
        Array.Fill(values, edit.Value);
        target.Add(new TerrainPaintArea(edit.Layer, x, z, width, height, values));
        return true;
    }

    private static bool TryHoles(TerrainPatchSpec spec, int chunkSizeMeters, ArchitectTerrainEdit edit,
        List<TerrainHoleArea> target, out string reason)
    {
        reason = string.Empty;
        if (!TryMap(edit.LocalX - edit.SizeX / 2.0, edit.LocalX + edit.SizeX / 2.0,
                edit.LocalZ - edit.SizeZ / 2.0, edit.LocalZ + edit.SizeZ / 2.0,
                chunkSizeMeters, spec.HoleResolution, out int x, out int z, out int width, out int height))
        {
            reason = "Terrain opening area is empty.";
            return false;
        }
        byte[] values = new byte[checked(width * height)];
        Array.Fill(values, (byte)1);
        target.Add(new TerrainHoleArea(x, z, width, height, values));
        return true;
    }

    private static bool TryMap(double minX, double maxX, double minZ, double maxZ,
        int chunkSizeMeters, int resolution, out int originX, out int originZ,
        out int width, out int height)
    {
        originX = (int)Math.Floor(minX / chunkSizeMeters * resolution);
        int lastX = (int)Math.Ceiling(maxX / chunkSizeMeters * resolution) - 1;
        originZ = (int)Math.Floor(minZ / chunkSizeMeters * resolution);
        int lastZ = (int)Math.Ceiling(maxZ / chunkSizeMeters * resolution) - 1;
        originX = Math.Clamp(originX, 0, resolution - 1);
        originZ = Math.Clamp(originZ, 0, resolution - 1);
        lastX = Math.Clamp(lastX, 0, resolution - 1);
        lastZ = Math.Clamp(lastZ, 0, resolution - 1);
        width = lastX - originX + 1;
        height = lastZ - originZ + 1;
        return width > 0 && height > 0;
    }

}
