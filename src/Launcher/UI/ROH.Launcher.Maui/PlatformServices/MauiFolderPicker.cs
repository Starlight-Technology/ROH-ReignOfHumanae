using ROH.Launcher.Services;

namespace ROH.Launcher;

public sealed class MauiFolderPicker : IFolderPicker
{
    public async Task<string?> PickFolderAsync()
    {
        try
        {
            var result = await Microsoft.Maui.Storage.FilePicker.Default.PickAsync().ConfigureAwait(true);
            return string.IsNullOrWhiteSpace(result?.FullPath)
                ? null
                : Path.GetDirectoryName(result.FullPath);
        }
        catch
        {
            return null;
        }
    }
}