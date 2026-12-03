// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.CompilerServices;

namespace AmericasLauncher.Linux.Tests;

/// <summary>
/// Runs before any test: the launcher's data folder (Paths.Root, from XDG_DATA_HOME) goes to a temporary folder, so
/// tests never touch ~/.local/share/AmericasLauncher.
/// </summary>
internal static class TestEnvironment
{
    public static readonly string DataHome = Path.Combine(Path.GetTempPath(), "al-tests-" + Environment.ProcessId);

    [ModuleInitializer]
    internal static void Init()
    {
        Directory.CreateDirectory(DataHome);
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", DataHome);
    }
}

/// <summary>A temporary folder that is deleted afterwards.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "al-test-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string File(string relative, string content = "")
    {
        var full = Sub(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}
