using CommunityToolkit.Mvvm.ComponentModel;
using ROH.Launcher.Services;

namespace ROH.Launcher.Avalonia.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly LauncherState _launcherState;

    public MainViewModel(LauncherState launcherState)
    {
        _launcherState = launcherState;
        _launcherState.OnChange += StateChanged;
        StateChanged();
    }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string InstallDirectory { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double UpdateProgress { get; private set; }

    private void StateChanged()
    {
        StatusMessage = _launcherState.StatusMessage;
        InstallDirectory = _launcherState.InstallDirectory;
        UpdateProgress = _launcherState.UpdateProgress;
    }
}
