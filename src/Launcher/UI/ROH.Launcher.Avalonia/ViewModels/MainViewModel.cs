using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Avalonia.Threading;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using ROH.Launcher.Services;
using ROH.StandardModels.Account;
using ROH.StandardModels.File;
using ROH.StandardModels.Version;

namespace ROH.Launcher.Avalonia.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly AlertService _alert;
    private readonly ConfirmService _confirm;
    private readonly LauncherState _launcherState;
    private readonly SettingsService _settings;
    private readonly UpdaterService _updater;

    public MainViewModel(
        LauncherState launcherState,
        SettingsService settings,
        UpdaterService updater,
        AlertService alert,
        ConfirmService confirm)
    {
        _launcherState = launcherState;
        _settings = settings;
        _updater = updater;
        _alert = alert;
        _confirm = confirm;
        _launcherState.OnChange += StateChanged;
        _alert.OnAlert += AlertRaised;
        _confirm.OnConfirmRequested += ConfirmRequested;
        _ = InitializeAsync();
    }

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = "Inicializando launcher";

    [ObservableProperty]
    public partial string InstallDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GameExecutableName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double UpdateProgress { get; private set; }

    [ObservableProperty]
    public partial string CurrentFileName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial int CompletedFiles { get; private set; }

    [ObservableProperty]
    public partial int TotalFiles { get; private set; }

    [ObservableProperty]
    public partial string InstalledVersion { get; private set; } = "Nao instalado";

    [ObservableProperty]
    public partial string LatestVersion { get; private set; } = "Nao verificada";

    [ObservableProperty]
    public partial string Username { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Login { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AlertTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string AlertMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsAlertVisible { get; private set; }

    [ObservableProperty]
    public partial string ConfirmTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsConfirmVisible { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial ConfirmRequest? PendingConfirmation { get; private set; }

    public bool IsLoggedIn => _launcherState.IsLoggedIn;

    public bool IsInstalled => _launcherState.IsInstalled;

    public bool IsReadyToPlay => _launcherState.IsReadyToPlay;

    public bool IsUpdating => _launcherState.IsUpdating;

    public string AccountStatus => IsLoggedIn ? $"Conectado: {Username}" : "Nao conectado";

    public string InstallStatus => _launcherState.InstallDirectoryExists ? "Pasta OK" : "Pasta ausente";

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (string.IsNullOrWhiteSpace(Login) || string.IsNullOrWhiteSpace(Password))
        {
            await _alert.ShowError("Login", "Informe usuario e senha.");
            return;
        }

        IsBusy = true;
        try
        {
            bool success = await _launcherState.LoginAsync(new LoginModel
            {
                Login = Login.Trim(),
                Password = Password,
            });
            if (success)
                Password = string.Empty;
        }
        finally
        {
            IsBusy = false;
            StateChanged();
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await _launcherState.Logout();
        StateChanged();
    }

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        string? picked = await _settings.PickInstallDirectoryAsync();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            InstallDirectory = picked;
            _launcherState.RefreshInstallState();
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        _settings.InstallDirectory = InstallDirectory.Trim();
        _settings.GameExecutableName = string.IsNullOrWhiteSpace(GameExecutableName)
            ? "ReignOfHumanae.exe"
            : GameExecutableName.Trim();
        bool saved = await _settings.SaveAsync();
        _launcherState.RefreshInstallState();
        if (saved)
            await _alert.ShowSuccess("Configuracoes", "Configuracoes salvas com sucesso.");
        else
            await _alert.ShowError("Configuracoes", "Nao foi possivel validar a pasta de instalacao.");
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (!IsLoggedIn)
        {
            await _alert.ShowError("Atualizacao", "Faca login para acessar atualizacoes.");
            return;
        }

        IsBusy = true;
        try
        {
            (GameVersionModel version, List<GameVersionFileModel> files) = await LoadLatestReleaseAsync(CancellationToken.None);
            _launcherState.SetLatestVersion(FormatVersion(version), files.Count);
        }
        catch (Exception exception)
        {
            await _alert.ShowError("Verificar versao", exception.Message);
        }
        finally
        {
            IsBusy = false;
            StateChanged();
        }
    }

    [RelayCommand]
    private async Task StartUpdateAsync() => await UpdateAsync(false);

    [RelayCommand]
    private async Task RepairAsync() => await UpdateAsync(true);

    [RelayCommand]
    private void StopUpdate() => _launcherState.RequestStopUpdate();

    [RelayCommand]
    private async Task LaunchGameAsync() => await _launcherState.LaunchGameAsync();

    [RelayCommand]
    private async Task OpenFolderAsync() => await _launcherState.OpenInstallDirectoryAsync();

    [RelayCommand]
    private void DismissAlert() => IsAlertVisible = false;

    [RelayCommand]
    private void Confirm()
    {
        if (PendingConfirmation is not null)
            _confirm.Complete(PendingConfirmation, true);
        PendingConfirmation = null;
        IsConfirmVisible = false;
    }

    [RelayCommand]
    private void Reject()
    {
        if (PendingConfirmation is not null)
            _confirm.Complete(PendingConfirmation, false);
        PendingConfirmation = null;
        IsConfirmVisible = false;
    }

    private async Task InitializeAsync()
    {
        await _launcherState.EnsureLoadedAsync();
        InstallDirectory = _settings.InstallDirectory;
        GameExecutableName = _settings.GameExecutableName;
        StateChanged();
    }

    private async Task UpdateAsync(bool repair)
    {
        if (!IsLoggedIn)
        {
            await _alert.ShowError("Atualizacao", "Faca login para acessar atualizacoes.");
            return;
        }

        if (!await EnsureInstallFolderAsync())
            return;

        if (!_launcherState.BeginUpdate(repair ? "Reparando instalacao" : "Preparando atualizacao"))
            return;

        try
        {
            CancellationToken cancellationToken = _launcherState.UpdateCancellationToken;
            (GameVersionModel version, List<GameVersionFileModel> files) = await LoadLatestReleaseAsync(cancellationToken);
            string versionLabel = FormatVersion(version);
            _launcherState.SetLatestVersion(versionLabel, files.Count);
            if (files.Count == 0)
                throw new InvalidOperationException("A versao atual nao possui arquivos publicados.");

            await _updater.DownloadFilesAsync(
                files,
                _settings.InstallDirectory,
                new Progress<UpdateProgressInfo>(_launcherState.ReportUpdate),
                cancellationToken,
                _launcherState.Token);
            await _launcherState.CompleteUpdateAsync(versionLabel);
        }
        catch (OperationCanceledException)
        {
            await _launcherState.CancelUpdateAsync();
        }
        catch (Exception exception)
        {
            await _launcherState.FailUpdateAsync(exception.Message);
        }
    }

    private async Task<bool> EnsureInstallFolderAsync()
    {
        await _launcherState.EnsureLoadedAsync();
        if (_launcherState.InstallDirectoryExists)
            return true;

        bool saved = await _settings.SaveAsync();
        _launcherState.RefreshInstallState();
        return saved;
    }

    private async Task<(GameVersionModel Version, List<GameVersionFileModel> Files)> LoadLatestReleaseAsync(CancellationToken cancellationToken)
    {
        GameVersionModel? version = await _updater.GetCurrentVersionAsync(cancellationToken, _launcherState.Token);
        if (version is null)
            throw new InvalidOperationException("Nenhuma versao liberada foi encontrada.");

        List<GameVersionFileModel>? files = await _updater.GetFilesForVersionAsync(version.Guid, cancellationToken, _launcherState.Token);
        if (files is null)
            throw new InvalidOperationException("Nao foi possivel listar os arquivos da versao atual.");

        return (version, files);
    }

    private static string FormatVersion(GameVersionModel version) => $"{version.Version}.{version.Release}.{version.Review}";

    private void StateChanged() => Dispatcher.UIThread.Post(UpdateFromState);

    private void UpdateFromState()
    {
        StatusMessage = _launcherState.StatusMessage;
        InstallDirectory = _settings.InstallDirectory;
        UpdateProgress = _launcherState.UpdateProgress;
        CurrentFileName = _launcherState.CurrentFileName;
        CompletedFiles = _launcherState.CompletedFiles;
        TotalFiles = _launcherState.TotalFiles;
        InstalledVersion = _launcherState.InstalledVersionLabel;
        LatestVersion = _launcherState.LatestVersionLabel;
        Username = _launcherState.Username ?? string.Empty;
        OnPropertyChanged(nameof(IsLoggedIn));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsReadyToPlay));
        OnPropertyChanged(nameof(IsUpdating));
        OnPropertyChanged(nameof(AccountStatus));
        OnPropertyChanged(nameof(InstallStatus));
    }

    private void AlertRaised(LauncherAlert alert)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AlertTitle = alert.Title;
            AlertMessage = alert.Message;
            IsAlertVisible = true;
        });
    }

    private void ConfirmRequested(ConfirmRequest request)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PendingConfirmation = request;
            ConfirmTitle = request.Title;
            ConfirmMessage = request.Message;
            IsConfirmVisible = true;
        });
    }
}
