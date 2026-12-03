// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using Avalonia;

namespace AmericasLauncher.Linux;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Inside the AppImage, these point at the AppImage's own files; git, cargo, umu and Proton must not see them.
        ToolchainService.CleanEnvironment();
        ToolchainService.PreparePath();

        if (args.Length > 0 && args[0] == "--cli")
            return Cli.RunAsync(args[1..]).GetAwaiter().GetResult();

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Used by the Avalonia previewer and the headless tests too.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
