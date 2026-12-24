using System;
using System.IO;
using ROH.WorldBuilder.Core;
using UnityEditor;
using UnityEngine;

namespace ROH.WorldBuilder.Editor
{
    /// <summary>
    /// Typed Unity Editor CLI bridge for deterministic, auditable batchmode
    /// operations. Accepts only allow-listed actions and Assets/-relative paths;
    /// never executes arbitrary shell commands or dynamic C# scripts.
    /// </summary>
    public static class WorldBuilderEditorBridge
    {
        public static void ExecuteFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            string action = GetArg(args, "-rohAction") ?? "region.preview";
            string regionAssetPath = GetArg(args, "-rohRegion") ?? string.Empty;
            string reportPath = GetArg(args, "-rohReport") ?? string.Empty;
            bool dryRun = string.Equals(GetArg(args, "-rohDryRun"), "true", StringComparison.OrdinalIgnoreCase);

            if (!IsSafeAssetPath(regionAssetPath))
                throw new ArgumentException("'-rohRegion' must be a valid asset path under 'Assets/' without '..'.");

            WorldRegion region = AssetDatabase.LoadAssetAtPath<WorldRegion>(regionAssetPath);
            if (region == null)
                throw new FileNotFoundException($"WorldRegion asset not found at '{regionAssetPath}'.");

            string summary;
            switch (action)
            {
                case "region.preview":
                    RegionPreviewSummary preview = WorldBuilderGenerator.PreviewRegion(region);
                    summary = $"{{\"action\":\"{action}\",\"dryRun\":true,\"chunks\":{preview.TotalChunks}," +
                              $"\"minElevation\":{preview.MinElevation:0.##},\"maxElevation\":{preview.MaxElevation:0.##}," +
                              $"\"roads\":{preview.TotalRoads},\"unwalkableRoads\":{preview.UnwalkableRoadCount}," +
                              $"\"validPads\":{preview.ValidPadCount},\"rejectedPads\":{preview.RejectedPadCount}}}";
                    break;

                case "region.generate":
                    if (dryRun)
                    {
                        RegionPreviewSummary dryPreview = WorldBuilderGenerator.PreviewRegion(region);
                        summary = $"{{\"action\":\"{action}\",\"dryRun\":true,\"chunks\":{dryPreview.TotalChunks}}}";
                    }
                    else
                    {
                        IncrementalGenerationSession session = WorldBuilderGenerator.StartIncremental(region, Math.Max(1, region.chunksPerBatch));
                        int batches = 0;
                        while (!session.IsComplete)
                        {
                            session.GenerateNextBatch();
                            batches++;
                        }
                        GameObject root = session.FinalizeGeneration();
                        summary = $"{{\"action\":\"{action}\",\"dryRun\":false,\"batches\":{batches},\"root\":\"{EscapeJson(root.name)}\"}}";
                    }
                    break;

                default:
                    throw new ArgumentException($"Unsupported bridge action '{action}'. Allowed: region.preview, region.generate.");
            }

            Debug.Log("[ROH EditorBridge] " + summary);
            if (!string.IsNullOrEmpty(reportPath))
            {
                string full = Path.GetFullPath(reportPath);
                string tempRoot = Path.GetFullPath(Path.GetTempPath());
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                if (!full.StartsWith(tempRoot, StringComparison.Ordinal) && !full.StartsWith(projectRoot, StringComparison.Ordinal))
                    throw new ArgumentException("'-rohReport' must point inside the project directory or system temp directory.");
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, summary);
            }
        }

        private static bool IsSafeAssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string normalized = path.Replace('\\', '/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal)) return false;
            if (normalized.Contains("..")) return false;
            if (!normalized.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static string GetArg(string[] args, string flag)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], flag, StringComparison.Ordinal))
                    return args[i + 1];
            return null;
        }

        private static string EscapeJson(string value)
        {
            return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
