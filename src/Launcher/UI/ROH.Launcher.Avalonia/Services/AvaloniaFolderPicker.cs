using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Avalonia.Controls;
using Avalonia.Platform.Storage;

using ROH.Launcher.Services;

namespace ROH.Launcher.Avalonia.Services;

public sealed class AvaloniaFolderPicker : IFolderPicker
{
    private readonly Func<Window?> _ownerProvider;

    public AvaloniaFolderPicker(Func<Window?> ownerProvider) => _ownerProvider = ownerProvider;

    public async Task<string?> PickFolderAsync()
    {
        Window? owner = _ownerProvider();
        if (owner is null)
            return null;

        IReadOnlyList<IStorageFolder> folders = await owner.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Selecionar pasta de instalacao",
            });

        return folders.FirstOrDefault()?.Path.LocalPath;
    }
}