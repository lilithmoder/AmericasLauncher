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
            var vm = new MainViewModel(services);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.MainWindow.Opened += async (_, _) =>
            {
                Console.WriteLine($"Americas Launcher {AppInfo.Version}: window ready.");
                if (Environment.GetEnvironmentVariable("AL_SMOKE_TEST") == "1") await SmokeTestAsync(desktop, vm);
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// AL_SMOKE_TEST=1 (packaging/appimage/smoke-test.sh): show every page once, then quit with exit code 0. Checks
    /// that the packaged build loads its views, fonts and native libraries on a real display.
    /// </summary>
    private static async Task SmokeTestAsync(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel vm)
    {
        foreach (var page in vm.Pages)
        {
            vm.SelectedPage = page;
            await Task.Delay(300);
        }
        Console.WriteLine($"smoke test: {vm.Pages.Count} pages shown.");
        desktop.Shutdown(0);
    }
}
