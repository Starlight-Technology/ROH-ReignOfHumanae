using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using ROH.WorldBuilder.Core;

namespace ROH.Service.World.AssetArchitect;

public interface IBlenderProcessRunner
{
    Task<BlenderProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken token);
}

public sealed record BlenderProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut);

public sealed class SystemBlenderProcessRunner : IBlenderProcessRunner
{
    public async Task<BlenderProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken token)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (string arg in arguments) process.StartInfo.ArgumentList.Add(arg);
        if (!process.Start())
            return new BlenderProcessResult(-1, string.Empty, "Failed to start process.", false);

        Task<string> stdout = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(token);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(timeout);
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !token.IsCancellationRequested;
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Process may already have exited between checks.
            }
            if (token.IsCancellationRequested) throw;
        }
        string outText = await WaitSafe(stdout).ConfigureAwait(false);
        string errText = await WaitSafe(stderr).ConfigureAwait(false);
        return new BlenderProcessResult(timedOut ? -1 : process.ExitCode, outText, errText, timedOut);
    }

    private static async Task<string> WaitSafe(Task<string> task)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Optional headless Blender provider. Auto-detects Blender and stays inert
/// when unavailable. Only allow-listed Python scripts and safe parameters are
/// executed in an isolated temporary directory with timeout/cancellation.
/// </summary>
public sealed class BlenderCliAssetProvider : IBlenderAssetProvider
{
    public const string AllowedScriptName = "roh_generate_model.py";
    private readonly IBlenderProcessRunner _runner;
    private readonly TimeProvider _clock;
    private readonly string? _configuredExecutable;
    private readonly string? _scriptDirectory;
    private readonly TimeSpan _timeout;

    public BlenderCliAssetProvider(
        IBlenderProcessRunner? runner = null,
        string? configuredExecutable = null,
        string? scriptDirectory = null,
        TimeSpan? timeout = null,
        TimeProvider? clock = null)
    {
        _runner = runner ?? new SystemBlenderProcessRunner();
        _configuredExecutable = configuredExecutable;
        _scriptDirectory = scriptDirectory;
        _timeout = timeout ?? TimeSpan.FromMinutes(3);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<BlenderAvailability> DetectAsync(CancellationToken token)
    {
        string? executable = ResolveExecutable();
        if (string.IsNullOrWhiteSpace(executable))
            return new BlenderAvailability(false, null, null, "Blender executable not found (configure ROH_BLENDER_PATH or install 'blender' on PATH).");
        try
        {
            BlenderProcessResult result = await _runner.RunAsync(executable, ["--version"], TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            if (result.ExitCode != 0 || result.TimedOut)
                return new BlenderAvailability(false, executable, null, "Blender version probe failed: " + Truncate(result.StandardError, 160));
            string version = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "unknown";
            return new BlenderAvailability(true, executable, version, "Blender detected.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new BlenderAvailability(false, executable, null, "Blender probe error: " + ex.Message);
        }
    }

    public async Task<ExternalGenerationResult> GenerateAsync(AssetGenerationPlan plan, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        if (plan.Strategy != AssetResolutionStrategy.BlenderGeneration)
            return Fail("Blender provider only accepts BlenderGeneration plans.");
        string? scriptPath = ResolveScriptPath();
        if (scriptPath is null)
            return Fail("Allow-listed Blender script roh_generate_model.py was not found.");
        BlenderAvailability availability = await DetectAsync(token).ConfigureAwait(false);
        if (!availability.Available || string.IsNullOrWhiteSpace(availability.ExecutablePath))
            return Fail(availability.Reason);

        string kindToken = plan.ProceduralKind.HasValue
            ? ProceduralAssetFactory.KindToken(plan.ProceduralKind.Value)
            : AssetSemanticNormalizer.Token(plan.Subcategory, "rock");
        if (kindToken.Length > 32 || !kindToken.All(c => char.IsLetterOrDigit(c) || c == '-'))
            return Fail("Invalid generator kind for Blender.");
        if (!float.IsFinite(plan.Width) || !float.IsFinite(plan.Height) || !float.IsFinite(plan.Depth) ||
            plan.Width <= 0 || plan.Height <= 0 || plan.Depth <= 0 ||
            plan.Width > 100 || plan.Height > 100 || plan.Depth > 100)
            return Fail("Blender parameters are out of bounds.");

        string tempRoot = Path.Combine(Path.GetTempPath(), "roh-asset-blender-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string outputDir = Path.Combine(tempRoot, "output");
        Directory.CreateDirectory(outputDir);
        try
        {
            string[] args =
            [
                "--background", "--factory-startup", "--python", scriptPath, "--",
                "--output-dir", outputDir,
                "--kind", kindToken,
                "--seed", plan.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--width", plan.Width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                "--height", plan.Height.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                "--depth", plan.Depth.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                "--complexity", plan.Complexity.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
            ];
            BlenderProcessResult run = await _runner.RunAsync(availability.ExecutablePath, args, _timeout, token).ConfigureAwait(false);
            if (run.TimedOut) return Fail("Blender execution timed out.");
            if (run.ExitCode != 0) return Fail("Blender exited with code " + run.ExitCode + ": " + Truncate(run.StandardError, 200));

            string modelPath = Path.Combine(outputDir, "model.glb");
            string manifestPath = Path.Combine(outputDir, "manifest.json");
            if (!File.Exists(modelPath) || !File.Exists(manifestPath))
                return Fail("Blender did not produce verified model.glb and manifest.json outputs.");
            if (!IsInside(outputDir, modelPath) || !IsInside(outputDir, manifestPath))
                return Fail("Blender output path escaped its isolated directory.");

            string manifestJson = await File.ReadAllTextAsync(manifestPath, token).ConfigureAwait(false);
            BlenderManifest? manifest = JsonSerializer.Deserialize<BlenderManifest>(manifestJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest is null || manifest.SchemaVersion != 1)
                return Fail("Invalid Blender manifest schema.");
            if (manifest.Width <= 0 || manifest.Height <= 0 || manifest.Depth <= 0 || manifest.Triangles <= 0 ||
                !float.IsFinite(manifest.Width) || !float.IsFinite(manifest.Height) || !float.IsFinite(manifest.Depth))
                return Fail("Blender manifest contains invalid dimensions/triangles.");
            if (!string.Equals(manifest.LicenseId, "ROH-Original", StringComparison.Ordinal) &&
                !string.Equals(manifest.LicenseId, "ROH-Approved", StringComparison.Ordinal))
                return Fail("Blender output license must be ROH-Original or ROH-Approved.");

            string actualHash;
            long size;
            await using (FileStream fs = File.OpenRead(modelPath))
            {
                actualHash = Convert.ToHexString(await SHA256.HashDataAsync(fs, token).ConfigureAwait(false)).ToLowerInvariant();
                size = fs.Length;
            }
            if (!string.Equals(actualHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                return Fail("Blender output hash does not match manifest.");

            string assetId = "roh-blender-" + AssetSemanticNormalizer.Token(plan.Subcategory, kindToken) + "-" +
                             plan.Seed + "-" + actualHash.Substring(0, 8);
            if (assetId.Length > 96) assetId = assetId.Substring(0, 96);
            DateTime now = _clock.GetUtcNow().UtcDateTime;
            var materials = (manifest.Materials ?? new List<BlenderManifestMaterial>())
                .Select(m => new AssetMaterialRef(m.Name, m.Shader, m.BaseColorHex, m.Metallic, m.Smoothness,
                    m.EmissionColorHex, m.EmissionIntensity, m.DoubleSided))
                .ToList();
            if (materials.Count == 0)
                return Fail("Blender manifest must include at least one material.");
            var descriptor = new AssetDescriptor(
                assetId,
                string.IsNullOrWhiteSpace(manifest.Name) ? "Blender " + kindToken : manifest.Name,
                "Generated by optional headless Blender provider (" + (availability.Version ?? "unknown") + ").",
                plan.Category,
                plan.Subcategory,
                (manifest.Tags ?? new List<string>()).Select(t => AssetSemanticNormalizer.Token(t)).Where(t => t.Length > 0).Distinct().ToArray(),
                [AssetSemanticNormalizer.Token(plan.Biome)],
                [AssetSemanticNormalizer.Token(plan.Race)],
                [AssetSemanticNormalizer.Token(plan.Style)],
                new AssetDimension(manifest.Width, manifest.Height, manifest.Depth),
                manifest.Triangles,
                materials,
                (manifest.Textures ?? new List<BlenderManifestTexture>())
                    .Select(t => new AssetTextureRef(t.Name, t.Width, t.Height, t.Format, t.Compression, t.Hash))
                    .ToList(),
                (manifest.Lods is { Count: > 0 }
                    ? manifest.Lods.Select((tri, i) => new AssetLodRef(i, $"blender://{assetId}/lod{i}", tri, i == 0 ? "Convex" : string.Empty)).ToList()
                    : new List<AssetLodRef> { new(0, $"blender://{assetId}/lod0", manifest.Triangles, "Convex") }),
                HasColliders: manifest.HasColliders,
                Dependencies: Array.Empty<string>(),
                new AssetLicense("Blender.Headless", manifest.LicenseId ?? "ROH-Original",
                    manifest.Attribution ?? "Generated by ROH Blender pipeline", true),
                "1.0.0",
                new AssetIntegrity("SHA-256", actualHash, size),
                AssetValidationStatus.Unvalidated,
                AssetPublicationStatus.Draft,
                $"assets/blender/{assetId}",
                null,
                AssetSourceKind.Blender,
                HasValidNormals: manifest.HasValidNormals,
                HasValidUvs: manifest.HasValidUvs,
                ContentFiles: ["model.glb"],
                HasEmbeddedScripts: false,
                CreatedUtc: now,
                UpdatedUtc: now);
            return new ExternalGenerationResult(true, descriptor, null, null,
                "Blender generated verified model.glb (" + size + " bytes).", outputDir);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail("Blender generation failed: " + ex.Message);
        }
    }

    private string? ResolveExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_configuredExecutable))
            return File.Exists(_configuredExecutable) ? _configuredExecutable : null;
        string? env = Environment.GetEnvironmentVariable("ROH_BLENDER_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir, "blender");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private string? ResolveScriptPath()
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(_scriptDirectory)) roots.Add(_scriptDirectory);
        string? env = Environment.GetEnvironmentVariable("ROH_BLENDER_SCRIPT_DIR");
        if (!string.IsNullOrWhiteSpace(env)) roots.Add(env);
        string current = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrWhiteSpace(current); i++)
        {
            roots.Add(Path.Combine(current, "scripts", "blender"));
            current = Directory.GetParent(current)?.FullName ?? string.Empty;
        }
        roots.Add(Path.Combine(Directory.GetCurrentDirectory(), "scripts", "blender"));
        foreach (string root in roots.Distinct(StringComparer.Ordinal))
        {
            string path = Path.Combine(root, AllowedScriptName);
            if (File.Exists(path)) return Path.GetFullPath(path);
        }
        return null;
    }

    private static bool IsInside(string root, string path)
    {
        string fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(fullRoot, StringComparison.Ordinal);
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : (text.Length <= max ? text : text[..max]);

    private static ExternalGenerationResult Fail(string message) =>
        new(false, null, null, null, message);

    private sealed record BlenderManifest(
        int SchemaVersion,
        string? Name,
        string? Attribution,
        string? LicenseId,
        string Sha256,
        float Width,
        float Height,
        float Depth,
        int Triangles,
        IReadOnlyList<string>? Tags,
        IReadOnlyList<BlenderManifestMaterial>? Materials,
        IReadOnlyList<BlenderManifestTexture>? Textures,
        IReadOnlyList<int>? Lods,
        bool HasColliders,
        bool HasValidNormals,
        bool HasValidUvs);

    private sealed record BlenderManifestMaterial(
        string Name,
        string Shader,
        string BaseColorHex,
        float Metallic,
        float Smoothness,
        string EmissionColorHex,
        float EmissionIntensity,
        bool DoubleSided);

    private sealed record BlenderManifestTexture(
        string Name,
        int Width,
        int Height,
        string Format,
        string Compression,
        string Hash);
}

public sealed class DisabledLicensedExternalSearch : ILicensedExternalSearch
{
    public bool IsEnabled => false;

    public Task<IReadOnlyList<AssetDescriptor>> SearchAsync(AssetRequirement requirement, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<AssetDescriptor>>(Array.Empty<AssetDescriptor>());
}

public sealed class ExternalProviderRegistry
{
    private readonly List<IExternalAssetProvider> _providers = new();

    public IReadOnlyList<IExternalAssetProvider> Providers => _providers;

    public void Register(IExternalAssetProvider provider)
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        if (string.IsNullOrWhiteSpace(provider.ProviderId))
            throw new ArgumentException("Provider id is required.", nameof(provider));
        _providers.Add(provider);
    }

    public IExternalAssetProvider? FindAuthorized(string capability, bool allowPaidServices)
    {
        foreach (IExternalAssetProvider provider in _providers)
        {
            if (!provider.IsAuthorized) continue;
            if (provider.RequiresPaidService && !allowPaidServices) continue;
            if (!provider.Capabilities.Contains(capability, StringComparer.OrdinalIgnoreCase) &&
                !provider.Capabilities.Contains("all", StringComparer.OrdinalIgnoreCase))
                continue;
            return provider;
        }
        return null;
    }
}
