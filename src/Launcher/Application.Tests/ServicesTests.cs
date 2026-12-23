using ROH.Launcher.Services;

using Xunit;

namespace ROH.Launcher.Application.Tests;

public sealed class ServicesTests
{
    [Fact]
    public async Task ConfirmServiceCompletesPendingRequest()
    {
        ConfirmService service = new();
        service.OnConfirmRequested += request => service.Complete(request, true);

        bool result = await service.RequestConfirm("Titulo", "Mensagem");

        Assert.True(result);
    }

    [Fact]
    public async Task SettingsServiceUsesInjectedFolderPicker()
    {
        string expectedPath = Path.Combine(Path.GetTempPath(), "roh-launcher-test");
        SettingsService service = new(new ConfirmService(), new FakeFolderPicker(expectedPath));

        string? selectedPath = await service.PickInstallDirectoryAsync();

        Assert.Equal(expectedPath, selectedPath);
        Assert.Equal(expectedPath, service.InstallDirectory);
    }

    private sealed class FakeFolderPicker(string path) : IFolderPicker
    {
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(path);
    }
}