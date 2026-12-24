using System.Globalization;
using System.Text;
using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

/// <summary>
/// Deterministic, dependency-free preview renderer that produces a compact SVG
/// wireframe card from generated mesh geometry or asset metadata. This lets the
/// admin panel and PreviewAsset tool show a preview even on a headless server
/// without GPU or additional imaging dependencies.
/// </summary>
public static class AssetPreviewRenderer
{
    private const int MaxTriangles = 1200;

    public static string RenderMeshSvg(
        ProceduralMeshData mesh,
        ProceduralMaterialData? material,
        string title,
        int width = 320,
        int height = 240)
    {
        if (mesh is null) throw new ArgumentNullException(nameof(mesh));
        string fill = material?.BaseColorHex ?? "#6C7A89";
        if (!IsHexColor(fill)) fill = "#6C7A89";
        string stroke = material?.BaseColorHex ?? "#D7C7A3";
        if (!IsHexColor(stroke)) stroke = "#D7C7A3";
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ")
          .Append(width).Append(' ').Append(height).Append("\" width=\"").Append(width)
          .Append("\" height=\"").Append(height).Append("\" role=\"img\" aria-label=\"")
          .Append(Escape(title)).Append("\">");
        sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"#12151f\"/>");
        if (mesh.Vertices.Count == 0 || mesh.Triangles.Count < 3)
        {
            sb.Append("<text x=\"12\" y=\"22\" fill=\"#e6d3a1\" font-family=\"sans-serif\" font-size=\"12\">")
              .Append(Escape(title)).Append(" (no geometry)</text></svg>");
            return sb.ToString();
        }

        // Isometric-like orthographic projection: x to right, y up, z diagonal.
        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        var projected = new (float X, float Y)[mesh.Vertices.Count];
        for (int i = 0; i < mesh.Vertices.Count; i++)
        {
            ProceduralVector3 v = mesh.Vertices[i];
            float px = v.X - v.Z * 0.45f;
            float py = v.Y + v.Z * 0.28f;
            projected[i] = (px, py);
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
        }
        const float pad = 18f;
        float spanX = Math.Max(1e-4f, maxX - minX);
        float spanY = Math.Max(1e-4f, maxY - minY);
        float scale = Math.Min((width - pad * 2f) / spanX, (height - pad * 2f - 22f) / spanY);
        float offsetX = (width - spanX * scale) * 0.5f;
        float offsetY = 22f + (height - 22f - spanY * scale) * 0.5f;

        sb.Append("<g fill=\"").Append(fill).Append("\" fill-opacity=\"0.78\" stroke=\"")
          .Append(stroke).Append("\" stroke-opacity=\"0.55\" stroke-width=\"0.6\">");
        int triCount = mesh.Triangles.Count / 3;
        int step = Math.Max(1, (triCount + MaxTriangles - 1) / MaxTriangles);
        for (int t = 0; t < triCount; t += step)
        {
            int ia = mesh.Triangles[t * 3];
            int ib = mesh.Triangles[t * 3 + 1];
            int ic = mesh.Triangles[t * 3 + 2];
            if (ia < 0 || ib < 0 || ic < 0 || ia >= projected.Length || ib >= projected.Length || ic >= projected.Length)
                continue;
            AppendPoint(sb, projected[ia], minX, maxY, scale, offsetX, offsetY);
            AppendPoint(sb, projected[ib], minX, maxY, scale, offsetX, offsetY);
            AppendPoint(sb, projected[ic], minX, maxY, scale, offsetX, offsetY);
            sb.Append('Z');
        }
        sb.Append("</g>");
        sb.Append("<text x=\"12\" y=\"16\" fill=\"#e6d3a1\" font-family=\"sans-serif\" font-size=\"11\">")
          .Append(Escape(title)).Append(" | ").Append(mesh.TriangleCount).Append(" tris</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    public static string RenderDescriptorSvg(AssetDescriptor asset, int width = 320, int height = 240)
    {
        if (asset is null) throw new ArgumentNullException(nameof(asset));
        string color = asset.Materials.FirstOrDefault()?.BaseColorHex ?? "#6C7A89";
        if (!IsHexColor(color)) color = "#6C7A89";
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ")
          .Append(width).Append(' ').Append(height).Append("\" width=\"").Append(width)
          .Append("\" height=\"").Append(height).Append("\" role=\"img\" aria-label=\"")
          .Append(Escape(asset.Name)).Append("\">");
        sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"#12151f\"/>");
        sb.Append("<polygon points=\"80,190 240,190 275,205 115,205\" fill=\"#1c2233\" stroke=\"")
          .Append(color).Append("\" stroke-opacity=\"0.6\"/>");
        sb.Append("<polygon points=\"115,80 205,72 240,155 80,170\" fill=\"").Append(color)
          .Append("\" fill-opacity=\"0.75\" stroke=\"#e6d3a1\" stroke-opacity=\"0.5\"/>");
        sb.Append("<text x=\"12\" y=\"18\" fill=\"#e6d3a1\" font-family=\"sans-serif\" font-size=\"11\">")
          .Append(Escape(asset.Name)).Append("</text>");
        sb.Append("<text x=\"12\" y=\"232\" fill=\"#9aa4b2\" font-family=\"sans-serif\" font-size=\"10\">")
          .Append(Escape(asset.Category)).Append('/').Append(Escape(asset.Subcategory))
          .Append(" | ").Append(asset.TriangleCount).Append(" tris | ")
          .Append(asset.Dimensions.Width.ToString("0.##", CultureInfo.InvariantCulture)).Append("x")
          .Append(asset.Dimensions.Height.ToString("0.##", CultureInfo.InvariantCulture)).Append("x")
          .Append(asset.Dimensions.Depth.ToString("0.##", CultureInfo.InvariantCulture)).Append(" m</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void AppendPoint(
        StringBuilder sb,
        (float X, float Y) point,
        float minX,
        float maxY,
        float scale,
        float offsetX,
        float offsetY)
    {
        float sx = offsetX + (point.X - minX) * scale;
        float sy = offsetY + (maxY - point.Y) * scale;
        sb.Append(sx.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
          .Append(sy.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');
    }

    private static string Escape(string? value) =>
        (value ?? string.Empty).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&apos;");

    private static bool IsHexColor(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.StartsWith('#') &&
        (value.Length == 7 || value.Length == 9) && value.Skip(1).All(Uri.IsHexDigit);
}
