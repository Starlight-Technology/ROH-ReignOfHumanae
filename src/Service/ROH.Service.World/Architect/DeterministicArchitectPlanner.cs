using System.Security.Cryptography;
using System.Text;
using ROH.StandardModels.World;

namespace ROH.Service.World.Architect;

/// <summary>
/// Pure deterministic settlement planner shared by all cultural profiles.
/// Requires no LLM or network access and produces stable MutationIds derived
/// from (planId, seed, stepIndex) so plan replay after restart is idempotent.
/// </summary>
public sealed class DeterministicArchitectPlanner : IArchitectPlanner
{
    private readonly TimeProvider _clock;

    public string ProviderName => "deterministic-v1";

    public DeterministicArchitectPlanner(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public Task<ArchitectPlan> PlanAsync(Guid architectId, ArchitectProfile profile, ArchitectObjective objective, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (architectId == Guid.Empty) throw new ArgumentException("Architect ID is required.", nameof(architectId));
        if (string.IsNullOrWhiteSpace(objective.PlanId)) throw new ArgumentException("Plan ID is required.", nameof(objective.PlanId));

        int buildingCount = Math.Clamp(objective.TargetBuildingCount, 0, Math.Max(0, profile.MaxOperationsPerPlan));
        var steps = new List<ArchitectPlanStep>();
        int idx = 0;
        double ringRadius = Math.Max(12.0, profile.SpacingMeters);

        void AddTerrain(ArchitectTerrainEditKind kind, double x, double z, double sx, double sz,
            float height, int layer, byte value, string rationale)
        {
            if (steps.Count >= profile.MaxOperationsPerPlan) return;
            var edit = new ArchitectTerrainEdit(kind, x, z, sx, sz, height, layer, value);
            steps.Add(new ArchitectPlanStep(
                idx, DeterministicId(objective.PlanId, objective.Seed, idx),
                BuildingCommandType.Place, $"terrain_{kind.ToString().ToLowerInvariant()}",
                objective.ChunkX, objective.ChunkZ,
                x, 0, z, 0f,
                $"{profile.Culture} {rationale}.") { Terrain = edit });
            idx++;
        }

        if (objective.IncludeTerrainWorks)
        {
            AddTerrain(ArchitectTerrainEditKind.GradePad,
                objective.CenterLocalX, objective.CenterLocalZ,
                ringRadius * 2.0 + 8.0, ringRadius * 2.0 + 8.0,
                0.25f, 0, 0, "settlement pad graded for construction");
            AddTerrain(ArchitectTerrainEditKind.PaintSurface,
                objective.CenterLocalX, objective.CenterLocalZ,
                ringRadius * 2.0, ringRadius * 2.0,
                0f, 0, CultureSurfaceValue(profile.Culture), "settlement surface accent applied");
            if (profile.Culture is ArchitectCulture.Demon or ArchitectCulture.Dwarven)
            {
                double angle = Hash01(objective.Seed, 97) * Math.PI * 2.0;
                double radius = ringRadius + 12.0;
                AddTerrain(ArchitectTerrainEditKind.CarveOpening,
                    Math.Round(objective.CenterLocalX + Math.Cos(angle) * radius, 2),
                    Math.Round(objective.CenterLocalZ + Math.Sin(angle) * radius, 2),
                    6.0, 6.0, 0f, 0, 1, "subterranean opening carved");
            }
            if (profile.Culture == ArchitectCulture.Human)
            {
                double roadLength = ringRadius * 2.0;
                AddTerrain(ArchitectTerrainEditKind.Road,
                    Math.Round(objective.CenterLocalX + roadLength / 4.0, 2),
                    objective.CenterLocalZ,
                    roadLength / 2.0, 6.0, 0.25f, 0, CultureSurfaceValue(profile.Culture),
                    "settlement road graded and surfaced");
            }
        }

        if (objective.IncludeLandmark && steps.Count < profile.MaxOperationsPerPlan)
        {
            steps.Add(new ArchitectPlanStep(
                idx, DeterministicId(objective.PlanId, objective.Seed, idx),
                BuildingCommandType.Place, profile.LandmarkPrefabId,
                objective.ChunkX, objective.ChunkZ,
                objective.CenterLocalX, 0, objective.CenterLocalZ, 0f,
                $"{profile.Culture} cultural landmark anchor."));
            idx++;
        }

        for (int b = 0; b < buildingCount && steps.Count < profile.MaxOperationsPerPlan; b++)
        {
            double phase = (Hash01(objective.Seed, b) - 0.5) * 0.15;
            double angle = (Math.PI * 2.0 * b / Math.Max(1, buildingCount)) + phase;
            double lx = Math.Round(objective.CenterLocalX + Math.Cos(angle) * ringRadius, 2);
            double lz = Math.Round(objective.CenterLocalZ + Math.Sin(angle) * ringRadius, 2);
            float yaw = (float)((angle * 180.0 / Math.PI) + 90.0);

            steps.Add(new ArchitectPlanStep(
                idx, DeterministicId(objective.PlanId, objective.Seed, idx),
                BuildingCommandType.Place, profile.PrimaryBuildingPrefabId,
                objective.ChunkX, objective.ChunkZ,
                lx, 0, lz, yaw,
                $"{profile.Culture} settlement structure #{b + 1}."));
            idx++;
        }

        if (objective.IncludePerimeterWalls && steps.Count < profile.MaxOperationsPerPlan)
        {
            double wallRadius = ringRadius + 10.0;
            int wallSlots = Math.Min(4, profile.MaxOperationsPerPlan - steps.Count);
            for (int w = 0; w < wallSlots; w++)
            {
                double angle = Math.PI * 2.0 * w / Math.Max(1, wallSlots);
                double lx = Math.Round(objective.CenterLocalX + Math.Cos(angle) * wallRadius, 2);
                double lz = Math.Round(objective.CenterLocalZ + Math.Sin(angle) * wallRadius, 2);
                float yaw = (float)(angle * 180.0 / Math.PI);

                steps.Add(new ArchitectPlanStep(
                    idx, DeterministicId(objective.PlanId, objective.Seed, idx),
                    BuildingCommandType.Place, profile.WallPrefabId,
                    objective.ChunkX, objective.ChunkZ,
                    lx, 0, lz, yaw,
                    $"{profile.Culture} perimeter defense segment #{w + 1}."));
                idx++;
            }
        }

        return Task.FromResult(new ArchitectPlan(
            objective.PlanId, architectId, profile.Culture, objective.Seed,
            ProviderName, steps, _clock.GetUtcNow().UtcDateTime));
    }

    public static Guid DeterministicId(string planId, int seed, int stepIndex)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"roh-arch:{planId}:{seed}:{stepIndex}"));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        return new Guid(guidBytes);
    }

    private static byte CultureSurfaceValue(ArchitectCulture culture) => culture switch
    {
        ArchitectCulture.Elven => 1,
        ArchitectCulture.Human => 2,
        ArchitectCulture.Dwarven => 3,
        ArchitectCulture.Demon => 4,
        _ => 1
    };

    private static double Hash01(int seed, int index)
    {
        unchecked
        {
            uint h = (uint)seed * 2654435761u ^ (uint)(index * 2246822519u);
            h ^= h >> 15;
            h *= 2246822519u;
            h ^= h >> 13;
            return (h & 0xFFFF) / 65535.0;
        }
    }
}
