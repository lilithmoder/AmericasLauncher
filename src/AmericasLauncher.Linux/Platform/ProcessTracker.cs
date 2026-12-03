// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

/// <summary>A Linux process as /proc shows it: its short name and the Wine prefix in its environment.</summary>
public sealed record ProcInfo(int Pid, string Comm, string? WinePrefix);

/// <summary>
/// Finds and stops the Windows processes of a prefix. Under Wine, Process.GetProcessesByName("victory") finds
/// nothing useful (the binary is Wine's preloader), but Wine names each process after its exe in /proc/&lt;pid&gt;/comm
/// ("victory.exe", cut to 15 characters), and every one of them has WINEPREFIX in its environment.
/// </summary>
public static partial class ProcessTracker
{
    public const int SigTerm = 15;
    public const int SigKill = 9;

    /// <summary>The kernel keeps at most 15 characters of a process name.</summary>
    public const int CommLength = 15;

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SysKill(int pid, int sig);

    public static bool Signal(int pid, int sig)
    {
        try { return SysKill(pid, sig) == 0; }
        catch { return false; }
    }

    /// <summary>True while any process of the process group is alive.</summary>
    public static bool GroupAlive(int pgid) => pgid > 0 && Signal(-pgid, 0);

    /// <summary>Reads one /proc/&lt;pid&gt; folder; null when it vanished or cannot be read.</summary>
    public static ProcInfo? Read(string pidDir)
    {
        try
        {
            if (!int.TryParse(Path.GetFileName(pidDir), out var pid)) return null;
            var comm = File.ReadAllText(Path.Combine(pidDir, "comm")).TrimEnd('\n');
            string? prefix = null;
            try
            {
                var env = File.ReadAllBytes(Path.Combine(pidDir, "environ"));
                foreach (var entry in Encoding.UTF8.GetString(env).Split('\0'))
                {
                    if (entry.StartsWith("WINEPREFIX=", StringComparison.Ordinal))
                    {
                        prefix = entry["WINEPREFIX=".Length..];
                        break;
                    }
                }
            }
            catch { /* another user's process, or it exited */ }
            return new ProcInfo(pid, comm, prefix);
        }
        catch
        {
            return null;
        }
    }

    public static IEnumerable<ProcInfo> Scan(string procRoot = "/proc")
    {
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(procRoot).ToList(); }
        catch { yield break; }
        foreach (var dir in dirs)
        {
            if (!char.IsAsciiDigit(Path.GetFileName(dir).FirstOrDefault())) continue;
            if (Read(dir) is { } info) yield return info;
        }
    }

    /// <summary>The comm of a process started from <paramref name="exeName"/>.</summary>
    public static string CommFor(string exeName) => exeName.Length > CommLength ? exeName[..CommLength] : exeName;

    /// <summary>
    /// Every process that runs with <paramref name="prefix"/> as its WINEPREFIX: the Windows programs, the wineserver,
    /// and Proton's and umu's helpers. Truncated names (game_scarlett_m) are why the prefix, not the name, decides.
    /// </summary>
    public static List<ProcInfo> PrefixProcesses(PrefixLayout prefix, string procRoot = "/proc") =>
        Scan(procRoot).Where(p => p.Pid != Environment.ProcessId && prefix.Matches(p.WinePrefix)).ToList();

    /// <summary>Processes of <paramref name="exeName"/> (e.g. victory.exe) in <paramref name="prefix"/>.</summary>
    public static List<ProcInfo> ExeProcesses(PrefixLayout prefix, string exeName, string procRoot = "/proc")
    {
        var comm = CommFor(exeName);
        return Scan(procRoot)
            .Where(p => prefix.Matches(p.WinePrefix) && string.Equals(p.Comm, comm, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Total CPU time of the running processes of <paramref name="exeName"/>, and how many there are.</summary>
    public static (TimeSpan Cpu, int Count) CpuTime(PrefixLayout prefix, string exeName)
    {
        var total = TimeSpan.Zero;
        var count = 0;
        foreach (var p in ExeProcesses(prefix, exeName))
        {
            try
            {
                using var proc = Process.GetProcessById(p.Pid);
                total += proc.TotalProcessorTime;
                count++;
            }
            catch { /* exited while being read */ }
        }
        return (total, count);
    }

    /// <summary>
    /// Stops a launch: SIGTERM to its process group, SIGKILL after <paramref name="grace"/>, then "wineserver -k" for
    /// the prefix (with the same Proton's wineserver), then SIGKILL for any Windows process of the prefix that is
    /// still there. Note: this ends every Windows program in that prefix. Returns how many leftovers had to be killed.
    /// </summary>
    public static async Task<int> StopAsync(
        int pgid, Process? root, string? wineServer, PrefixLayout prefix, Action<string> log, TimeSpan grace)
    {
        if (pgid > 0)
        {
            Signal(-pgid, SigTerm);
            var until = DateTime.UtcNow + grace;
            while (GroupAlive(pgid) && DateTime.UtcNow < until) await Task.Delay(200);
            if (GroupAlive(pgid)) Signal(-pgid, SigKill);
        }
        try { if (root is { HasExited: false }) root.Kill(entireProcessTree: true); } catch { /* already gone */ }

        if (!string.IsNullOrEmpty(wineServer) && File.Exists(wineServer))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await ProcessRunner.RunAsync(wineServer, "-k", null, _ => { }, cts.Token,
                    new Dictionary<string, string?> { ["WINEPREFIX"] = prefix.Dir });
            }
            catch (Exception ex) { log($"[!!] wineserver -k: {ex.Message}"); }
        }

        await Task.Delay(500);
        var left = PrefixProcesses(prefix);
        foreach (var p in left) Signal(p.Pid, SigKill);
        if (left.Count > 0)
            log($"Stopped {left.Count} leftover Windows process(es): {string.Join(", ", left.Select(p => p.Comm))}");
        return left.Count;
    }
}
