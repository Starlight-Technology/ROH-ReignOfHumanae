using ROH.Launcher.Services;

namespace ROH.Launcher;

public sealed class MauiTokenStorage : ITokenStorage
{
    private const string TokenKey = "ROH_LAUNCHER_TOKEN";

    public Task<string?> GetAsync(CancellationToken cancellationToken = default) =>
        Microsoft.Maui.Storage.SecureStorage.Default.GetAsync(TokenKey);

    public Task SetAsync(string token, CancellationToken cancellationToken = default) =>
        Microsoft.Maui.Storage.SecureStorage.Default.SetAsync(TokenKey, token);
}