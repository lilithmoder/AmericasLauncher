// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Controls;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Linux.Services;
using AmericasLauncher.Linux.ViewModels;
using AmericasLauncher.Linux.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(AmericasLauncher.Linux.Tests.TestAppBuilder))]

namespace AmericasLauncher.Linux.Tests;

public static class TestAppBuilder
{
    // Skia draws for real (as on the desktop), so the screenshot test below can capture pages.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Dialogs that answer "no" and pick nothing, and remember what they were asked.</summary>
internal sealed class NoDialogs : IDialogs
{
    public List<string> Asked { get; } = new();
    public Task Message(string title, string text) { Asked.Add(title); return Task.CompletedTask; }
    public Task<bool> Confirm(string title, string text, string ok = "OK", string cancel = "Cancel") { Asked.Add(title); return Task.FromResult(false); }
    public Task<string?> Prompt(string title, string label, string initial = "") => Task.FromResult<string?>(null);
    public Task<int> Choose(string title, string text, IReadOnlyList<string> items) => Task.FromResult(-1);
    public Task<string?> PickFolder(string title, string? start) => Task.FromResult<string?>(null);
    public Task<string?> PickFile(string title, string? start, string? filterName = null, string[]? patterns = null) => Task.FromResult<string?>(null);
    public Task Show(string title, Control content, double width = 640, double height = 520) => Task.CompletedTask;
    public Task CopyText(string text) => Task.CompletedTask;
}

[Collection("RunnersRoot")]
public class UiTests
{
    private static (MainViewModel Vm, MainWindow Window, NoDialogs Dialogs) Open(TempDir home)
    {
        // Each test starts from the defaults (the data folder is shared by the test run).
        foreach (var f in new[] { "config.json", "linux.json", "launch-options.json" })
        {
            var path = Path.Combine(AmericasLauncher.Services.Paths.Root, f);
            if (File.Exists(path)) File.Delete(path);
        }
        var dialogs = new NoDialogs();
        var vm = new MainViewModel(new AppServices(new LauncherCore(home.Path), dialogs));
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (vm, window, dialogs);
    }

    [AvaloniaFact]
    public void EveryPageOpens()
    {
        using var home = new TempDir();
        var (vm, window, _) = Open(home);
        var expected = new Dictionary<Type, Type>
        {
            [typeof(HomeViewModel)] = typeof(HomeView),
            [typeof(LaunchViewModel)] = typeof(LaunchView),
            [typeof(DarnerViewModel)] = typeof(DarnerView),
            [typeof(FoxHoundViewModel)] = typeof(FoxHoundView),
            [typeof(GameDataViewModel)] = typeof(GameDataView),
            [typeof(PortStatusViewModel)] = typeof(PortStatusView),
            [typeof(SettingsViewModel)] = typeof(SettingsView),
        };
        Assert.Equal(expected.Count, vm.Pages.Count);
        foreach (var page in vm.Pages)
        {
            vm.SelectedPage = page;
            Dispatcher.UIThread.RunJobs();
            var view = window.GetVisualDescendants().FirstOrDefault(v => v.GetType() == expected[page.GetType()]);
            Assert.True(view != null, $"{page.Title}: {expected[page.GetType()].Name} was not shown");
        }

        // Every Settings tab builds its content.
        vm.SelectedPage = vm.Settings;
        Dispatcher.UIThread.RunJobs();
        var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
        for (var i = 0; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
        }
        window.Close();
    }

    [AvaloniaFact]
    public void LaunchPageShowsTheRunnersWithoutDarner()
    {
        using var home = new TempDir();
        var (vm, window, _) = Open(home);
        var ids = vm.Launch.Cards.Select(c => c.Id).ToList();
        Assert.Contains("cgbj", ids);
        Assert.Contains("xcl-linux", ids);
        Assert.Contains("leila", ids);
        Assert.DoesNotContain(RunnerCatalog.DarnerId, ids);

        vm.SelectedPage = vm.Launch;
        vm.Launch.Selected = vm.Launch.Cards.First(c => c.Id == "xcl-linux");
        Assert.Equal("GPU: N/A", vm.Launch.GpuText);           // XCL-style: no AMD / Nvidia presets
        Assert.True(vm.Launch.CanConsole);                     // the fork still picks Series S / X
        vm.Launch.CycleConsoleCommand.Execute(null);
        Assert.Equal("Xbox Series X", vm.Launch.ConsoleText);

        vm.Launch.Selected = vm.Launch.Cards.First(c => c.Id == "revictory");
        Assert.Equal("GPU: Off", vm.Launch.GpuText);
        vm.Launch.CycleGpuCommand.Execute(null);
        vm.Launch.CycleGpuCommand.Execute(null);
        Assert.Equal("GPU: Nvidia", vm.Launch.GpuText);
        Assert.Contains("VICTORY_", vm.Launch.RecommendedText);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LaunchWithoutABuildOrGameExplainsWhatIsMissing()
    {
        using var home = new TempDir();
        var (vm, window, dialogs) = Open(home);
        Assert.True(vm.ShowBanner);
        vm.Launch.Selected = vm.Launch.Cards.First(c => c.Id == "cgbj");
        await vm.Launch.LaunchOrStopCommand.ExecuteAsync(null);
        vm.Launch.Log.Flush();
        Assert.Contains(vm.Launch.Log.Lines, l => l.Plain.Contains("Update Source"));
        Assert.False(vm.App.Game.Busy);
        Assert.Empty(dialogs.Asked);
        window.Close();
    }

    [AvaloniaFact]
    public void LogKeepsColoursAndTrims()
    {
        var log = new LogViewModel(showInput: true);
        log.Write("\x1b[1;31mred\x1b[0m plain");
        log.Write("a\r\nb");
        log.Flush();
        Assert.Equal(["red plain", "a", "b"], log.Lines.Select(l => l.Plain));

        var block = new LogLineBlock { Line = log.Lines[0] };
        Assert.Equal(2, block.Inlines!.Count);
        Assert.Equal("plain", new LogLineBlock { Line = new LogLine("plain") }.Text);

        for (var i = 0; i < LogViewModel.MaxLines + 500; i++) log.Write($"line {i}");
        for (var i = 0; i < 20; i++) log.Flush();
        Assert.InRange(log.Lines.Count, LogViewModel.MaxLines, LogViewModel.MaxLines + 200);
        Assert.Equal($"line {LogViewModel.MaxLines + 499}", log.Lines[^1].Plain);

        string? sent = null;
        log.Sender = s => sent = s;
        log.Input = "status";
        log.SendCommand.Execute(null);
        Assert.Equal("status", sent);
        Assert.Equal("", log.Input);
    }

    [AvaloniaFact]
    public void DarnerSettingsLoadAndSaveInThePrefix()
    {
        using var home = new TempDir();
        var (vm, window, _) = Open(home);
        vm.SelectedPage = vm.Darner;
        Dispatcher.UIThread.RunJobs();
        var row = vm.Darner.Groups.SelectMany(g => g.Rows).First(r => r.Key == "DARNER_MENU_CONSOLE");
        row.Selected = row.Choices.First(c => c.Value == "series-s");
        vm.Darner.SaveSettingsCommand.Execute(null);
        var file = vm.App.Core.PrefixFor(RunnerCatalog.DarnerId).DarnerSettingsFile;
        Assert.True(File.Exists(file), vm.Darner.SettingsNote);
        Assert.Equal("series-s", DarnerSettingsFile.Read(file)["DARNER_MENU_CONSOLE"]);
        window.Close();
    }

    /// <summary>
    /// Saves a PNG of every page (and every Settings tab) to $AL_SCREENSHOTS, for looking at the layout without a
    /// desktop. Does nothing when the variable is not set.
    /// </summary>
    [AvaloniaFact]
    public void Screenshots()
    {
        var dir = Environment.GetEnvironmentVariable("AL_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        using var home = new TempDir();
        var (vm, window, _) = Open(home);
        window.Width = 1280;
        window.Height = 820;
        vm.Launch.Log.Write("\x1b[1;32m   Compiling\x1b[0m victory v0.4.0 (/home/me/src/cgbj)");
        vm.Launch.Log.Write("\x1b[33mwarning\x1b[0m: unused variable `x`");
        vm.Launch.Log.Write("[ok] CGBJ is ready (a1b2c3d)");
        vm.Launch.Log.Flush();

        void Shot(string name)
        {
            for (var i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
        }

        var n = 0;
        foreach (var page in vm.Pages)
        {
            vm.SelectedPage = page;
            if (page == vm.Launch) vm.Launch.Selected = vm.Launch.Cards.First(c => c.Id == "revictory");
            Shot($"{++n:00}-{page.Title.Replace(' ', '-')}");
        }
        vm.SelectedPage = vm.Settings;
        var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
        for (var i = 1; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Shot($"{++n:00}-Settings-{i}");
        }
        window.Close();
    }
}
