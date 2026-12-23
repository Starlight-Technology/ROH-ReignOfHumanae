using System.Diagnostics;
using ROH.Launcher.Services;

namespace ROH.Launcher;

public sealed class MauiDesktopLauncher : IDesktopLauncher
{
    public string? FindGameExecutable(string installDirectory, string configuredExecutableName)
    {
        if (!Directory.Exists(installDirectory))
            return null;

        string[] names =
        [
            configuredExecutableName,
            "ReignOfHumanae.exe",
            "Reign Of Humanae.exe",
            "ROH.exe",
        ];

        foreach (string name in names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(installDirectory, name);
            if (File.Exists(path))
                return path;
        }

        return Directory.EnumerateFiles(installDirectory, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }

    public Task<bool> LaunchGameAsync(string executablePath, string workingDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if WINDOWS
        return Task.FromResult(Process.Start(new ProcessStartInfo(executablePath)
        {
            UseShellExecute = true,
            WorkingDirectory = workingDirectory,
        }) is not null);
#else
        return Task.FromResult(false);
#endif
    }

    public Task<bool> OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if WINDOWS
        return Task.FromResult(Process.Start(new ProcessStartInfo("explorer.exe", directoryPath)
        {
            UseShellExecute = true,
        }) is not null);
#else
        return Task.FromResult(false);
#endif
    }
}