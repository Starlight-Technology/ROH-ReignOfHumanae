using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;

using ROH.Launcher.Services;

namespace ROH.Launcher.Avalonia.Services;

public sealed class ProtectedTokenStorage : ITokenStorage
{
    private const string SecretName = "ROH_LAUNCHER_TOKEN";

    public async Task<string?> GetAsync(CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsLinux())
            return await RunSecretToolAsync("lookup", cancellationToken).ConfigureAwait(false);

        if (!OperatingSystem.IsWindows())
            return null;

        string path = GetWindowsPath();
        if (!File.Exists(path))
            return null;

        byte[] protectedBytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser));
    }

    public async Task SetAsync(string token, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsLinux())
        {
            await RunSecretToolAsync("store", cancellationToken, token).ConfigureAwait(false);
            return;
        }

        if (!OperatingSystem.IsWindows())
            return;

        string path = GetWindowsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
        await File.WriteAllBytesAsync(path, protectedBytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> RunSecretToolAsync(string operation, CancellationToken cancellationToken, string? token = null)
    {
        ProcessStartInfo startInfo = new("secret-tool", operation)
        {
            RedirectStandardInput = token is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("service");
        startInfo.ArgumentList.Add("roh-launcher");
        startInfo.ArgumentList.Add("name");
        startInfo.ArgumentList.Add(SecretName);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Nao foi possivel iniciar o secret-tool.");
        if (token is not null)
            await process.StandardInput.WriteLineAsync(token).ConfigureAwait(false);

        string output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("O keyring do sistema nao esta disponivel.");

        return string.IsNullOrWhiteSpace(output) ? null : output.Trim();
    }

    private static string GetWindowsPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ROH",
        "launcher-token.dat");
}