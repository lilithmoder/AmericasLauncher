// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Linux.Platform;

/// <summary>
/// Paths as the Windows process under Proton sees them. Wine maps the whole Linux file system to drive Z:, so
/// /home/me/Game/game.exe is Z:\home\me\Game\game.exe. Every path that reaches a runner (arguments, environment
/// values, settings files the runner reads) goes through here.
/// </summary>
public static partial class WinPath
{
    /// <summary>True for "C:\..." or "C:/..." (a path that is already a Windows path).</summary>
    public static bool IsWindowsPath(string? path) =>
        path is { Length: >= 2 } && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        (path.Length == 2 || path[2] is '\\' or '/');

    /// <summary>
    /// An absolute Linux path as a Z:\ path; a Windows path is returned as it is; a relative path only has its
    /// separators turned into backslashes. Trailing separators are dropped (except for the root, "Z:\").
    /// </summary>
    public static string ToWindows(string path)
    {
        if (string.IsNullOrEmpty(path) || IsWindowsPath(path)) return path;
        var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
        if (trimmed.Length == 0) trimmed = "/";
        var backslashed = trimmed.Replace('/', '\\');
        return trimmed.StartsWith('/') ? "Z:" + backslashed : backslashed;
    }

    /// <summary>
    /// A Windows path as a Linux path: Z:\a\b is /a/b; C:\... is inside the prefix's drive_c when
    /// <paramref name="prefixDir"/> is given. Anything else is returned with its backslashes turned into slashes.
    /// </summary>
    public static string ToUnix(string path, string? prefixDir = null)
    {
        if (string.IsNullOrEmpty(path)) return path;
        if (!IsWindowsPath(path)) return path.Replace('\\', '/');
        var drive = char.ToLowerInvariant(path[0]);
        var rest = path.Length > 3 ? path[3..].Replace('\\', '/') : "";
        if (drive == 'z') return "/" + rest;
        if (drive == 'c' && prefixDir != null) return Path.Combine(prefixDir, "drive_c", rest);
        return path.Replace('\\', '/');
    }

    /// <summary>
    /// Fills {gameFolder}, {gameExe} and {sourceDir} with their Windows paths. {file:...} placeholders are left for
    /// <c>LaunchOptionsService.ExpandValue</c>, which reads them from the Linux file system; their backslashes (a
    /// value written for Windows, {file:lists\skip.txt}) become slashes so the file is found.
    /// </summary>
    public static string FillPlaceholders(string text, string gameFolder, string gameExe, string sourceDir) =>
        FilePlaceholder().Replace(
            text
                .Replace("{sourceDir}", ToWindows(sourceDir))
                .Replace("{gameFolder}", ToWindows(gameFolder))
                .Replace("{gameExe}", ToWindows(gameExe)),
            m => "{file:" + m.Groups[1].Value.Replace('\\', '/') + "}");

    [GeneratedRegex(@"\{file:([^}]+)\}")]
    private static partial Regex FilePlaceholder();
}

/// <summary>Windows command lines (the format of a runner's launchArgs) to and from argument lists.</summary>
public static class CommandLine
{
    /// <summary>
    /// Splits a command line the way Windows programs (CommandLineToArgvW / the MSVC runtime) do: spaces separate,
    /// double quotes group, 2n backslashes before a quote are n backslashes, 2n+1 backslashes before a quote are n
    /// backslashes and a literal quote, "" inside quotes is a literal quote, other backslashes are literal.
    /// </summary>
    public static List<string> Split(string? commandLine)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine)) return args;

        var current = new StringBuilder();
        var inQuotes = false;
        var hasArg = false;
        var s = commandLine;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\')
            {
                var start = i;
                while (i < s.Length && s[i] == '\\') i++;
                var count = i - start;
                if (i < s.Length && s[i] == '"')
                {
                    current.Append('\\', count / 2);
                    if (count % 2 == 1) current.Append('"');
                    else i--;   // the quote is handled by the next step
                }
                else
                {
                    current.Append('\\', count);
                    i--;
                }
                hasArg = true;
                continue;
            }
            if (c == '"')
            {
                if (inQuotes && i + 1 < s.Length && s[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                hasArg = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasArg) args.Add(current.ToString());
                current.Clear();
                hasArg = false;
                continue;
            }
            current.Append(c);
            hasArg = true;
        }
        if (hasArg) args.Add(current.ToString());
        return args;
    }

    /// <summary>For the log only: the arguments as one line, quoted where needed.</summary>
    public static string Join(IEnumerable<string> args) =>
        string.Join(' ', args.Select(a => a.Length == 0 || a.Any(ch => char.IsWhiteSpace(ch) || ch == '"')
            ? "\"" + a.Replace("\"", "\\\"") + "\""
            : a));
}
