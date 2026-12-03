// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using AmericasLauncher.Models;

namespace AmericasLauncher.Linux.Platform;

/// <summary>
/// Darner's darner-settings.txt (the file its F1 menu saves to, in %LOCALAPPDATA%\darner of the prefix). The rules
/// are the Windows launcher's: only DARNER_* lines are read; saving changes only the keys it shows, and a key that is
/// missing stays missing when its value is the game's own default. CRLF, UTF-8 without BOM.
/// </summary>
public static class DarnerSettingsFile
{
    /// <summary>The Series S scene sizes and the DLSS mode each one is.</summary>
    public static readonly (string Size, string Mode)[] SeriesSModes =
        [("1080", "dlaa"), ("720", "quality"), ("626", "balanced"), ("540", "performance"), ("360", "ultraperformance")];

    public static string SizeForMode(string mode) => SeriesSModes.FirstOrDefault(m => m.Mode == mode).Size ?? "720";

    public static string? ModeForSize(string size) => SeriesSModes.FirstOrDefault(m => m.Size == size).Mode;

    private static readonly (string Value, string Label)[] OffOn = [("", "Off"), ("1", "On")];

    /// <summary>
    /// The settings of the page's top section (the Windows launcher's combo boxes and switches), in the same record
    /// type as <see cref="NvOtherSettings"/>: the first value is the game's default.
    /// </summary>
    public static readonly NvOtherSetting[] Main =
    [
        new("Main", "DARNER_MENU_DLSS", "DLSS", "", [("quality", "Quality"), ("balanced", "Balanced"), ("performance", "Performance"), ("ultraperformance", "Ultra Performance"), ("dlaa", "DLAA (native)"), ("off", "Off")]),
        new("Main", "DARNER_MENU_FRAMEGEN", "Frame generation", "", [("0", "Off"), ("2", "2x"), ("3", "3x"), ("4", "4x"), ("5", "5x"), ("6", "6x (most)")]),
        new("Main", "DARNER_MENU_FG_TYPE", "Frame gen type", "", [("auto", "Auto"), ("dlss", "DLSS"), ("fsr", "FSR 3 (older cards)"), ("fsr4", "FSR 4 (experimental)")]),
        new("Main", "DARNER_MENU_FPS", "Frame rate cap", "", [("1000", "None"), ("120", "120"), ("60", "60"), ("30", "30 (the game)")]),
        new("Main", "DARNER_MENU_CONSOLE", "Console", "", [("series-x", "Series X"), ("series-s", "Series S (faster)")]),
        new("Main", "DARNER_MENU_RES", "Series X picture", "", [("1440", "2560x1440"), ("1080to1440", "1080p to 1440p"), ("4k", "3840x2160")]),
        new("Main", "DARNER_MENU_S_RES", "Series S picture (sets the DLSS mode)", "", [("720", "1280x720 (Quality)"), ("1080", "1920x1080 (DLAA)"), ("626", "1113x626 (Balanced)"), ("540", "960x540 (Performance)"), ("360", "640x360 (Ultra Performance, fastest)")]),
        new("Main", "DARNER_DLSS_PRESET", "DLSS model", "", [("", "Default"), ("auto", "Auto (by mode)"), ("k", "K"), ("j", "J"), ("m", "M"), ("l", "L")]),
        new("Main", "DARNER_TEXTURE_QUALITY", "Texture quality (lower uses less video memory)", "", [("full", "Full (default)"), ("high", "High"), ("medium", "Medium"), ("half", "Half"), ("low", "Low")]),
        new("Main", "DARNER_MFG_UNLOCKER", "MFG Unlocker (mod, RTX 20/30)", "A mod, not from this project: DLSS frame generation on RTX 20 and 30 cards.", OffOn),
        new("Main", "DARNER_FPS_LINE", "FPS at the top", "Shows the frame rate at the top of the picture.", [("1", "On"), ("0", "Off")]),
        new("Main", "DARNER_PANEL", "Stats panel (F3)", "The stats panel in the game.", [("0", "Off"), ("1", "On")]),
        new("Main", "DARNER_FULLSCREEN", "Fullscreen (no border)", "", OffOn),
        new("Main", "DARNER_MOUSE_CAPTURE", "Mouse capture", "", OffOn),
        new("Main", "DARNER_MNK", "Mouse and keyboard", "Plays with mouse and keyboard (F1 > KEY BINDINGS in the game changes the keys).", OffOn),
    ];

    public static IEnumerable<NvOtherSetting> All => Main.Concat(NvOtherSettings.All);

    /// <summary>KEY=value lines of the file (the last one of a key wins); a missing file is empty.</summary>
    public static Dictionary<string, string> Read(string path)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return d;
            foreach (var line in File.ReadAllLines(path))
            {
                var i = line.IndexOf('=');
                if (i <= 0) continue;
                var key = line[..i].Trim();
                if (key.StartsWith("DARNER_", StringComparison.Ordinal)) d[key] = line[(i + 1)..].Trim();
            }
        }
        catch { /* unreadable: defaults are shown */ }
        return d;
    }

    /// <summary>
    /// The value each setting shows: the file's, else the game's default, with the Windows launcher's special cases
    /// (an old "1" frame-gen value is 2x; the Series S size follows the DLSS mode; water light is on unless "0";
    /// an empty shadow lift is 0).
    /// </summary>
    public static Dictionary<string, string> Values(IReadOnlyDictionary<string, string> file)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var def in All)
            values[def.Key] = file.TryGetValue(def.Key, out var v) ? v : def.Default;
        if (values["DARNER_MENU_FRAMEGEN"] == "1") values["DARNER_MENU_FRAMEGEN"] = "2";
        if (!file.ContainsKey("DARNER_MENU_S_RES")) values["DARNER_MENU_S_RES"] = SizeForMode(values["DARNER_MENU_DLSS"]);
        if (values.TryGetValue("DARNER_WATER_LIGHT", out var water) && water != "0") values["DARNER_WATER_LIGHT"] = "";
        if (values.TryGetValue("DARNER_SHADOW_LIFT", out var lift) && lift == "") values["DARNER_SHADOW_LIFT"] = "0";
        return values;
    }

    /// <summary>(key, value, game default) for every setting the page saves.</summary>
    public static List<(string Key, string Value, string Default)> Wanted(IReadOnlyDictionary<string, string> values)
    {
        var wanted = new List<(string, string, string)>();
        var seriesS = values.GetValueOrDefault("DARNER_MENU_CONSOLE") == "series-s";
        foreach (var def in All)
        {
            var value = values.TryGetValue(def.Key, out var v) ? v : def.Default;
            if (def.IsText) value = value.Replace("\r", "").Replace("\n", "").Trim();
            var dflt = def.Default;
            // Only the picture size of the chosen console is written.
            if (def.Key == "DARNER_MENU_S_RES")
            {
                if (!seriesS) continue;
                dflt = SizeForMode(values.GetValueOrDefault("DARNER_MENU_DLSS") ?? "quality");
            }
            if (def.Key == "DARNER_MENU_RES" && seriesS) continue;
            wanted.Add((def.Key, value, dflt));
        }
        return wanted;
    }

    /// <summary>Writes <paramref name="values"/> into the file; lines for other keys stay as they are.</summary>
    public static void Save(string path, IReadOnlyDictionary<string, string> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        foreach (var (key, value, def) in Wanted(values))
        {
            var found = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var eq = lines[i].IndexOf('=');
                if (eq <= 0 || lines[i][..eq].Trim() != key) continue;
                lines[i] = key + "=" + value;
                found = true;
            }
            if (!found && value != def) lines.Add(key + "=" + value);
        }
        if (lines.Count == 0 || !lines.Any(l => l.Trim().Length > 0))
            lines.Insert(0, "# Saved by the F1 menu; applied over the play settings at every start (an empty value: unset).");
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
    }

    /// <summary>The default mouse and keyboard keys (bindings.ini); the game's F1 > KEY BINDINGS changes them.</summary>
    public static readonly (string Action, string Keys)[] DefaultKeybinds =
    [
        ("Sensitivity", "0.135"), ("Move up", "W"), ("Move down", "S"), ("Move left", "A"), ("Move right", "D"),
        ("Right trigger (RT)", "Mouse1"), ("Left trigger (LT)", "Mouse2"), ("A", "Shift, Enter"), ("B", "R, Backspace"),
        ("X", "Space"), ("Y", "F"), ("Left bumper (LB)", "Tab"), ("Right bumper (RB)", "Q"),
        ("Left stick click (LS)", "Ctrl"), ("Right stick click (RS)", "Mouse3"), ("Menu", "Esc"), ("View", "V"),
        ("D-pad up", "Up"), ("D-pad down", "Down"), ("D-pad left", "Left"), ("D-pad right", "Right"),
    ];
}

/// <summary>
/// FoxHound's launcher.ini (in %LOCALAPPDATA%\foxhound of the prefix). Path values are Windows paths with doubled
/// backslashes; on Linux they are Z:\ paths, so the page shows and takes Linux paths and converts them.
/// </summary>
public static class FoxHoundIni
{
    public static readonly string[] PathKeys = ["game_exe", "streamline_dir"];

    public static readonly (string Key, string Label, string Default, (string Value, string Label)[] Values)[] Choices =
    [
        ("resolution", "Resolution", "1440", [("1080", "1080p class: Series S (lightest)"), ("1440", "1440p: Series X (tested)"), ("4k", "4K: Series X profile")]),
        ("dlss", "DLSS", "quality", [("off", "Off"), ("dlaa", "DLAA"), ("quality", "Quality"), ("balanced", "Balanced"), ("performance", "Performance")]),
        ("framegen", "Frame generation", "off", [("off", "Off"), ("dlss", "DLSS"), ("fsr", "FSR")]),
        ("display", "Display", "fullscreen", [("fullscreen", "Fullscreen (borderless)"), ("borderless", "Borderless window"), ("window", "Window with a title bar")]),
        ("fps", "Frame rate", "title", [("title", "30 fps (the title's own)"), ("60", "60 fps (experimental)")]),
        ("textures", "Texture loading", "auto", [("auto", "Auto"), ("ondemand", "Detail on demand"), ("all", "All detail loaded")]),
        ("priority", "Process priority", "normal", [("normal", "Normal"), ("above", "Above normal"), ("high", "High")]),
        ("profile", "Profile", "1", [("1", "Profile 1"), ("2", "Profile 2"), ("3", "Profile 3"), ("4", "Profile 4")]),
    ];

    public static readonly (string Key, string Label, string Default)[] Texts =
    [
        ("vram", "VRAM limit (GB, or auto)", "auto"),
        ("ambient", "Dark areas (number, e.g. 0.8)", "0.8"),
        ("water", "Water (value from launcher.ini)", ""),
        ("log", "Log (e.g. warn)", "warn"),
    ];

    /// <summary>The value of a key (the last line wins); path keys come back as Linux paths.</summary>
    public static string? Get(IReadOnlyList<string> lines, string key, string? prefixDir = null)
    {
        string? value = null;
        foreach (var line in lines)
        {
            var eq = line.IndexOf('=');
            if (eq <= 0 || line[..eq].Trim() != key) continue;
            value = line[(eq + 1)..];
        }
        if (value == null) return null;
        return PathKeys.Contains(key) ? WinPath.ToUnix(value.Replace("\\\\", "\\"), prefixDir) : value;
    }

    /// <summary>Sets a key (all its lines, or a new line); a path key is stored as a Z:\ path with doubled backslashes.</summary>
    public static void Set(List<string> lines, string key, string value)
    {
        var stored = PathKeys.Contains(key) ? WinPath.ToWindows(value).Replace("\\", "\\\\") : value;
        var found = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var eq = lines[i].IndexOf('=');
            if (eq <= 0 || lines[i][..eq].Trim() != key) continue;
            lines[i] = key + "=" + stored;
            found = true;
        }
        if (!found) lines.Add(key + "=" + stored);
    }

    public static void Write(string path, List<string> lines) =>
        File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
}
