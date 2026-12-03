// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Linux.Services;
using AmericasLauncher.Linux.ViewModels;
using AmericasLauncher.Linux.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AmericasLauncher.Linux;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new AppServices(new LauncherCore(), new WindowDialogs());
            desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(services) };
            desktop.MainWindow.Opened += (_, _) => Console.WriteLine($"Americas Launcher {AppInfo.Version}: window ready.");
        }
        base.OnFrameworkInitializationCompleted();
    }
}
