namespace ROH.Launcher.Services;

public interface IDesktopLauncher
{
    string? FindGameExecutable(string installDirectory, string configuredExecutableName);

    Task<bool> LaunchGameAsync(string executablePath, string workingDirectory, CancellationToken cancellationToken = default);

    Task<bool> OpenDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
}