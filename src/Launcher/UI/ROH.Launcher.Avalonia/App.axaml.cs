using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

using System;

using Microsoft.Extensions.DependencyInjection;

using ROH.Launcher.Avalonia.Services;
using ROH.Launcher.Services;
using ROH.Launcher.Avalonia.ViewModels;
using ROH.Launcher.Avalonia.Views;

namespace ROH.Launcher.Avalonia;

public partial class App : Application
{
    private readonly IServiceProvider _services;
    private Window? _mainWindow;

    public App()
    {
        ServiceCollection services = new();
        services.AddHttpClient("GatewayClient");
        services.AddSingleton<AlertService>();
        services.AddSingleton<ConfirmService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ITokenStorage, ProtectedTokenStorage>();
        services.AddSingleton<IDesktopLauncher, DesktopLauncher>();
        services.AddSingleton<IFolderPicker>(_ => new AvaloniaFolderPicker(() => _mainWindow));
        services.AddSingleton<ApiHelper>();
        services.AddSingleton<UpdaterService>();
        services.AddSingleton<LauncherState>();
        services.AddSingleton<MainViewModel>();
        _services = services.BuildServiceProvider();
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _mainWindow = new MainWindow
            {
                DataContext = _services.GetRequiredService<MainViewModel>(),
            };
            desktop.MainWindow = _mainWindow;
        }

        base.OnFrameworkInitializationCompleted();
    }
}