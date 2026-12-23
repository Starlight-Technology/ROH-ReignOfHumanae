using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ROH.Launcher.Services;

namespace ROH.Launcher.Avalonia.Services;

public sealed class DesktopLauncher : IDesktopLauncher
{
    public string? FindGameExecutable(string installDirectory, string configuredExecutableName)
    {
        if (!Directory.Exists(installDirectory))
            return null;

        string[] preferredNames = OperatingSystem.IsWindows()
            ? [configuredExecutableName, "ReignOfHumanae.exe", "Reign Of Humanae.exe", "ROH.exe"]
            : [configuredExecutableName, "ReignOfHumanae.x86_64", "ReignOfHumanae", "ROH.x86_64", "ROH"];

        foreach (string preferredName in preferredNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(installDirectory, preferredName);
            if (File.Exists(path))
                return path;
        }

        string pattern = OperatingSystem.IsWindows() ? "*.exe" : "*";
        return Directory.EnumerateFiles(installDirectory, pattern, SearchOption.TopDirectoryOnly)
            .FirstOrDefault(path => OperatingSystem.IsWindows() || new FileInfo(path).Length > 0);
    }

    public Task<bool> LaunchGameAsync(string executablePath, string workingDirectory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Process? process = Process.Start(new ProcessStartInfo(executablePath)
        {
            UseShellExecute = true,
            WorkingDirectory = workingDirectory,
        });
        return Task.FromResult(process is not null);
    }

    public Task<bool> OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProcessStartInfo startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("explorer.exe", directoryPath)
            : new ProcessStartInfo("xdg-open", directoryPath);
        startInfo.UseShellExecute = true;
        Process? process = Process.Start(startInfo);
        return Task.FromResult(process is not null);
    }
}