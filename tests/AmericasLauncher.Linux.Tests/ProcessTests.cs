// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using Xunit;

namespace AmericasLauncher.Linux.Tests;

public class ProcFixtureTests
{
    private static void FakeProc(TempDir t, int pid, string comm, params string[] env)
    {
        t.File($"proc/{pid}/comm", comm + "\n");
        File.WriteAllBytes(t.Sub("proc", pid.ToString(), "environ"),
            System.Text.Encoding.UTF8.GetBytes(string.Join('\0', env) + "\0"));
    }

    [Fact]
    public void ReadsCommAndWinePrefix()
    {
        using var t = new TempDir();
        FakeProc(t, 4242, "victory.exe", "HOME=/home/me", "WINEPREFIX=/data/prefixes/default/pfx", "X=1");
        var info = ProcessTracker.Read(t.Sub("proc", "4242"));
        Assert.Equal(new ProcInfo(4242, "victory.exe", "/data/prefixes/default/pfx"), info);
    }

    [Fact]
    public void ScanMatchesByPrefixAndTruncatedName()
    {
        using var t = new TempDir();
        FakeProc(t, 100, "victory.exe", "WINEPREFIX=/data/prefixes/default/pfx");
        FakeProc(t, 101, "game_scarlett_m", "WINEPREFIX=/data/prefixes/default");      // game_scarlett_main.exe
        FakeProc(t, 102, "wineserver", "WINEPREFIX=/data/prefixes/default/");
        FakeProc(t, 103, "victory.exe", "WINEPREFIX=/other/prefix");
        FakeProc(t, 104, "bash", "HOME=/home/me");
        t.File("proc/self/comm", "x\n");
        t.File("proc/notapid", "");
        Directory.CreateDirectory(t.Sub("proc", "105"));                                // vanished: no comm

        var prefix = new PrefixLayout("/data/prefixes/default");
        var root = t.Sub("proc");
        Assert.Equal([100, 101, 102], ProcessTracker.PrefixProcesses(prefix, root).Select(p => p.Pid).Order());
        Assert.Equal([100], ProcessTracker.ExeProcesses(prefix, "victory.exe", root).Select(p => p.Pid));
        Assert.Equal([101], ProcessTracker.ExeProcesses(prefix, "game_scarlett_main.exe", root).Select(p => p.Pid));
        Assert.Equal("game_scarlett_m", ProcessTracker.CommFor("game_scarlett_main.exe"));
    }

    [Fact]
    public void MissingProcRootIsEmpty() => Assert.Empty(ProcessTracker.Scan("/nonexistent-proc-root"));
}

/// <summary>
/// A real start and stop, with a stand-in umu-run (a shell script) on PATH: the log file is followed, a line typed
/// into the input reaches the program, and Stop also ends a child that left the process group (as wine's do).
/// </summary>
[Collection("RunnersRoot")]
public class LaunchAndStopTests
{
    [Fact]
    public async Task StartTailInputAndStop()
    {
        if (ToolchainService.Which("setsid") == null) return;   // util-linux is on every desktop; skip in odd containers

        using var t = new TempDir();
        var bin = t.Sub("bin");
        Directory.CreateDirectory(bin);
        var umu = t.File("bin/umu-run", """
            #!/bin/sh
            echo "exe=$1 arg=$2 prefix=$WINEPREFIX nvapi=$PROTON_ENABLE_NVAPI"
            read line
            echo "got:$line"
            setsid sleep 61 &
            exec sleep 60
            """);
        File.SetUnixFileMode(umu, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var oldPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", bin + ":" + oldPath);
        try
        {
            var prefix = new PrefixLayout(t.Sub("prefix"));
            var plan = new LaunchPlan
            {
                Exe = t.Sub("victory.exe"),
                Args = ["run"],
                Env = new Dictionary<string, string?> { ["PROTON_ENABLE_NVAPI"] = "1" },
                WorkingDirectory = t.Path,
                LogFile = t.Sub("logs", "game.log"),
            };
            var ctx = new ProtonContext(ProtonBackend.Umu, "GE-Proton", null, prefix, "umu-default", t.Path);
            var lines = new List<string>();
            var exited = new TaskCompletionSource();
            void Log(string s) { lock (lines) lines.Add(s); }

            var game = new ProtonLaunchService().Start(plan, ctx, Log, () => exited.TrySetResult());
            Assert.True(game.Pgid > 0);

            await WaitFor(() => Has(lines, "exe="));
            Assert.False(game.HasExited);   // setsid did not fork: the process held is the group leader
            Assert.True(ProcessTracker.GroupAlive(game.Pgid));
            Assert.True(Has(lines, $"exe={plan.Exe} arg=run prefix={prefix.Dir} nvapi=1"), string.Join("\n", lines));

            game.SendInput("hello");
            await WaitFor(() => Has(lines, "got:hello"));

            // The escaped child has the prefix in its environment and its own process group.
            await WaitFor(() => ProcessTracker.PrefixProcesses(prefix).Count >= 2);

            var leftovers = await game.StopAsync(Log);
            Assert.True(leftovers >= 1, string.Join("\n", lines));
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await WaitFor(() => ProcessTracker.PrefixProcesses(prefix).Count == 0);
            Assert.True(game.HasExited);
            Assert.Contains(lines, l => l.StartsWith("Process exited", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            foreach (var p in ProcessTracker.PrefixProcesses(new PrefixLayout(t.Sub("prefix"))))
                ProcessTracker.Signal(p.Pid, ProcessTracker.SigKill);
        }
    }

    [Fact]
    public void WithoutUmuRunTheStartExplainsWhatToInstall()
    {
        using var t = new TempDir();
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", t.Path);
        try
        {
            var plan = new LaunchPlan
            {
                Exe = t.Sub("v.exe"), Args = [], Env = new Dictionary<string, string?>(), WorkingDirectory = t.Path,
                LogFile = t.Sub("game.log"),
            };
            var ctx = new ProtonContext(ProtonBackend.Umu, "GE-Proton", null, new PrefixLayout(t.Sub("prefix")), "umu-default", t.Path);
            var ex = Assert.Throws<InvalidOperationException>(() => new ProtonLaunchService().Start(plan, ctx, _ => { }));
            Assert.Contains("umu-run is not installed", ex.Message);
            Assert.False(Directory.Exists(t.Sub("prefix")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
        }
    }

    private static bool Has(List<string> lines, string text)
    {
        lock (lines) return lines.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    private static async Task WaitFor(Func<bool> condition, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("condition not met in time");
            await Task.Delay(100);
        }
    }
}
