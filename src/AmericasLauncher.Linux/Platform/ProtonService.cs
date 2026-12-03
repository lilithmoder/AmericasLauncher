// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;

namespace AmericasLauncher.Linux.Platform;

/// <summary>A Proton build on disk: a folder with the "proton" script and Wine under files/ (or dist/).</summary>
public sealed record ProtonBuild(string Name, string Dir, string? WineServer, string Source)
{
    public string Script => Path.Combine(Dir, "proton");

    public string? Wine => new[] { Path.Combine(Dir, "files", "bin", "wine"), Path.Combine(Dir, "dist", "bin", "wine") }
        .FirstOrDefault(File.Exists);

    public override string ToString() => $"{Name}  ({Dir})";
}

/// <summary>Everything needed to run one Windows exe through Proton.</summary>
public sealed record ProtonInvocation(
    ProtonBackend Backend,
    string ProtonSpec,
    ProtonBuild? Build,
    string PrefixDir,
    string GameId,
    string Exe,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string?> Env,
    string WorkingDirectory,
    IReadOnlyList<string> VisiblePaths,
    string Home,
    string? UmuRun = null,
    string? SteamClientDir = null);

/// <summary>A process to start: program, its arguments (one per entry, no shell quoting), environment changes.</summary>
public sealed record LaunchCommand(
    string FileName, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string?> Env, string WorkingDirectory);

/// <summary>Finds Proton builds and turns a <see cref="ProtonInvocation"/> into the command that runs it.</summary>
public static class ProtonService
{
    /// <summary>Folders that hold Proton builds, in the order they are searched.</summary>
    public static IEnumerable<(string Dir, string Source)> SearchRoots(string home)
    {
        yield return (Path.Combine(home, ".steam", "root", "compatibilitytools.d"), "Steam (custom)");
        yield return (Path.Combine(home, ".steam", "steam", "compatibilitytools.d"), "Steam (custom)");
        yield return (Path.Combine(home, ".local", "share", "Steam", "compatibilitytools.d"), "Steam (custom)");
        yield return ("/usr/share/steam/compatibilitytools.d", "system package");
        yield return (Path.Combine(home, ".local", "share", "Steam", "steamapps", "common"), "Steam");
        yield return (Path.Combine(home, ".steam", "steam", "steamapps", "common"), "Steam");
        yield return (Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", "data", "Steam", "compatibilitytools.d"), "Flatpak Steam (custom)");
        yield return (Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", "data", "Steam", "steamapps", "common"), "Flatpak Steam");
        yield return (Path.Combine(home, ".local", "share", "umu", "compatibilitytools"), "umu");
    }

    /// <summary>A Proton build in <paramref name="dir"/>, or null when it is not one.</summary>
    public static ProtonBuild? FromDir(string dir, string source = "manual")
    {
        try
        {
            if (!File.Exists(Path.Combine(dir, "proton"))) return null;
            var server = new[] { Path.Combine(dir, "files", "bin", "wineserver"), Path.Combine(dir, "dist", "bin", "wineserver") }
                .FirstOrDefault(File.Exists);
            var hasWine = File.Exists(Path.Combine(dir, "files", "bin", "wine")) || File.Exists(Path.Combine(dir, "dist", "bin", "wine"));
            // Steam's own Proton ships files/ only after its first run; the proton script alone is still usable.
            if (!hasWine && !File.Exists(Path.Combine(dir, "files.tar.xz")) && !Directory.Exists(Path.Combine(dir, "files")))
                return null;
            return new ProtonBuild(Path.GetFileName(dir.TrimEnd('/')), Path.GetFullPath(dir), server, source);
        }
        catch
        {
            return null;
        }
    }

    public static List<ProtonBuild> Discover(string? home = null, IEnumerable<(string Dir, string Source)>? roots = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = new List<ProtonBuild>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (root, source) in roots ?? SearchRoots(home))
        {
            IEnumerable<string> dirs;
            try
            {
                if (!Directory.Exists(root)) continue;
                dirs = Directory.EnumerateDirectories(root).ToList();
            }
            catch { continue; }
            foreach (var dir in dirs.OrderBy(d => d, NaturalComparer.Instance))
            {
                var real = RealPath(dir);
                if (!seen.Add(real)) continue;
                if (FromDir(dir, source) is { } build) found.Add(build);
            }
        }
        return found;
    }

    private static string RealPath(string dir)
    {
        try { return new DirectoryInfo(dir).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(dir); }
        catch { return Path.GetFullPath(dir); }
    }

    /// <summary>
    /// The build a setting names: a folder path, or a name ("GE-Proton9-20", "proton-cachyos"); a bare family name such
    /// as "GE-Proton" picks the newest installed build of it. Null when nothing installed matches (umu can still
    /// download a name like "GE-Proton" itself).
    /// </summary>
    public static ProtonBuild? Resolve(string spec, IReadOnlyList<ProtonBuild> found)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        if (spec.Contains('/')) return FromDir(spec);
        var exact = found.FirstOrDefault(b => string.Equals(b.Name, spec, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        return found.Where(b => b.Name.StartsWith(spec, StringComparison.OrdinalIgnoreCase))
            .OrderBy(b => b.Name, NaturalComparer.Instance)
            .LastOrDefault();
    }

    /// <summary>The command for <paramref name="inv"/>: umu-run, or Proton's script with STEAM_COMPAT_* set.</summary>
    public static LaunchCommand BuildCommand(ProtonInvocation inv)
    {
        var env = new Dictionary<string, string?>(inv.Env, StringComparer.Ordinal);
        var visible = VisibleOutsideHome(inv.VisiblePaths, inv.Home);

        if (inv.Backend == ProtonBackend.Umu)
        {
            env["WINEPREFIX"] = inv.PrefixDir;
            env["GAMEID"] = string.IsNullOrWhiteSpace(inv.GameId) ? "umu-default" : inv.GameId;
            env["STORE"] = "none";
            env["PROTONPATH"] = inv.Build?.Dir ?? inv.ProtonSpec;
            if (visible.Count > 0)
            {
                // Paths outside $HOME are not inside the runtime container unless they are listed here.
                var existing = env.TryGetValue("PRESSURE_VESSEL_FILESYSTEMS_RW", out var e) && !string.IsNullOrEmpty(e)
                    ? e.Split(':', StringSplitOptions.RemoveEmptyEntries)
                    : Array.Empty<string>();
                env["PRESSURE_VESSEL_FILESYSTEMS_RW"] = string.Join(':', existing.Concat(visible).Distinct(StringComparer.Ordinal));
            }
            var args = new List<string> { inv.Exe };
            args.AddRange(inv.Args);
            return new LaunchCommand(inv.UmuRun ?? "umu-run", args, env, inv.WorkingDirectory);
        }

        if (inv.Build == null)
            throw new InvalidOperationException(
                $"Proton \"{inv.ProtonSpec}\" is not installed. Pick an installed Proton in Settings > Proton, or use the umu backend.");
        env["STEAM_COMPAT_DATA_PATH"] = inv.PrefixDir;
        env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = inv.SteamClientDir ?? SteamClientDir(inv.Home);
        env["WINEPREFIX"] = null;   // Proton sets it to $STEAM_COMPAT_DATA_PATH/pfx itself
        var scriptArgs = new List<string> { "waitforexitandrun", inv.Exe };
        scriptArgs.AddRange(inv.Args);
        return new LaunchCommand(inv.Build.Script, scriptArgs, env, inv.WorkingDirectory);
    }

    /// <summary>Steam's folder (Proton's script reads a few files from it), or a stand-in folder when Steam is not installed.</summary>
    public static string SteamClientDir(string home)
    {
        foreach (var dir in new[]
                 {
                     Path.Combine(home, ".steam", "steam"),
                     Path.Combine(home, ".local", "share", "Steam"),
                     Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", "data", "Steam")
                 })
        {
            if (Directory.Exists(dir)) return dir;
        }
        var stub = Path.Combine(AmericasLauncher.Services.Paths.Root, "steam-stub");
        Directory.CreateDirectory(stub);
        return stub;
    }

    /// <summary>The existing folders among <paramref name="paths"/> that are not under <paramref name="home"/>.</summary>
    public static List<string> VisibleOutsideHome(IEnumerable<string> paths, string home)
    {
        var h = home.TrimEnd('/') + "/";
        return paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.GetFullPath(p).TrimEnd('/'))
            .Where(p => p.Length > 0 && !(p + "/").StartsWith(h, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>Orders "GE-Proton9-9" before "GE-Proton9-20" (numbers compared as numbers).</summary>
public sealed partial class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [GeneratedRegex(@"\d+|\D+")]
    private static partial Regex Parts();

    public int Compare(string? x, string? y)
    {
        var a = Parts().Matches(x ?? "");
        var b = Parts().Matches(y ?? "");
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var pa = a[i].Value;
            var pb = b[i].Value;
            int c;
            if (char.IsAsciiDigit(pa[0]) && char.IsAsciiDigit(pb[0]) && pa.Length < 19 && pb.Length < 19)
                c = long.Parse(pa).CompareTo(long.Parse(pb));
            else
                c = string.Compare(pa, pb, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        return a.Count.CompareTo(b.Count);
    }
}
