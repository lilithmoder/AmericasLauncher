// SPDX-License-Identifier: GPL-3.0-only
namespace AmericasLauncher.Linux.Platform;

/// <summary>
/// A Proton Wine prefix and the Windows folders inside it. The prefix folder itself is the Wine prefix (drive_c is
/// directly inside), the way umu-run lays it out; a "pfx" link to "." lets Proton's own script, which wants
/// $STEAM_COMPAT_DATA_PATH/pfx, use the same prefix.
/// </summary>
public sealed class PrefixLayout
{
    /// <summary>Proton's Windows user name.</summary>
    public const string WindowsUser = "steamuser";

    public PrefixLayout(string dir)
    {
        var full = Path.GetFullPath(dir);
        Dir = full.Length > 1 ? full.TrimEnd('/') : full;
    }

    public string Dir { get; }

    public string DriveC => Path.Combine(Dir, "drive_c");

    public string UserProfile => Path.Combine(DriveC, "users", WindowsUser);

    /// <summary>%LOCALAPPDATA% of the Windows programs in this prefix.</summary>
    public string LocalAppData => Path.Combine(UserProfile, "AppData", "Local");

    /// <summary>%LOCALAPPDATA%\victory: the VIctory forks' data, mods and pipeline cache.</summary>
    public string VictoryHome => Path.Combine(LocalAppData, "victory");

    /// <summary>%LOCALAPPDATA%\darner: Darner's settings, bindings, data and cache.</summary>
    public string DarnerHome => Path.Combine(LocalAppData, "darner");

    public string XclHome => Path.Combine(LocalAppData, "xcl");

    public string FoxHoundHome => Path.Combine(LocalAppData, "foxhound");

    public string DarnerSettingsFile => Path.Combine(DarnerHome, "darner-settings.txt");

    public string FoxHoundIni => Path.Combine(FoxHoundHome, "launcher.ini");

    public bool IsInitialised => Directory.Exists(Path.Combine(DriveC, "windows"));

    /// <summary>Creates the folder and the pfx link. Wine itself fills it on the first start (wineboot).</summary>
    public void EnsureLayout()
    {
        Directory.CreateDirectory(Dir);
        var pfx = Path.Combine(Dir, "pfx");
        if (!File.Exists(pfx) && !Directory.Exists(pfx))
        {
            try { File.CreateSymbolicLink(pfx, "."); } catch { /* the script backend then makes its own pfx folder */ }
        }
    }

    /// <summary>"/x/prefix", "/x/prefix/", "/x/prefix/pfx/" all name the same prefix (Proton sets the last one).</summary>
    public static string Normalise(string path)
    {
        var p = path.TrimEnd('/');
        if (p.EndsWith("/pfx", StringComparison.Ordinal)) p = p[..^4];
        return p.TrimEnd('/');
    }

    public bool Matches(string? wineprefix) =>
        !string.IsNullOrEmpty(wineprefix) && string.Equals(Normalise(wineprefix), Normalise(Dir), StringComparison.Ordinal);
}
