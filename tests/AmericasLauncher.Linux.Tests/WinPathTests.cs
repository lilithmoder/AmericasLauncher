// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Linux.Tests;

public class WinPathTests
{
    [Theory]
    [InlineData("/home/me/My Game/game.exe", @"Z:\home\me\My Game\game.exe")]
    [InlineData("/home/me/My Game/", @"Z:\home\me\My Game")]
    [InlineData("/home/me/My Game///", @"Z:\home\me\My Game")]
    [InlineData("/", @"Z:\")]
    [InlineData(@"C:\users\steamuser", @"C:\users\steamuser")]
    [InlineData("relative/dir", @"relative\dir")]
    [InlineData("", "")]
    public void ToWindows(string linux, string windows) => Assert.Equal(windows, WinPath.ToWindows(linux));

    [Theory]
    [InlineData(@"Z:\home\me\My Game\game.exe", null, "/home/me/My Game/game.exe")]
    [InlineData(@"z:\mnt\games", null, "/mnt/games")]
    [InlineData(@"C:\users\steamuser\AppData", "/pfx", "/pfx/drive_c/users/steamuser/AppData")]
    [InlineData(@"C:\users", null, "C:/users")]
    [InlineData(@"some\relative", null, "some/relative")]
    public void ToUnix(string windows, string? prefix, string linux) => Assert.Equal(linux, WinPath.ToUnix(windows, prefix));

    [Theory]
    [InlineData("/home/me/a b/c.exe")]
    [InlineData("/mnt/Games/Forza Horizon 6/game_scarlett.exe")]
    public void RoundTrip(string path) => Assert.Equal(path, WinPath.ToUnix(WinPath.ToWindows(path)));

    [Fact]
    public void FillPlaceholdersUsesWindowsPathsAndLeavesFileForLater()
    {
        var text = WinPath.FillPlaceholders(
            "{gameFolder}|{gameExe}|{sourceDir}|{file:lists\\skip.txt}",
            "/games/My Game/", "/games/My Game/g.exe", "/src/cgbj");
        Assert.Equal(@"Z:\games\My Game|Z:\games\My Game\g.exe|Z:\src\cgbj|{file:lists/skip.txt}", text);
    }

    [Fact]
    public void IsWindowsPath()
    {
        Assert.True(WinPath.IsWindowsPath(@"C:\x"));
        Assert.True(WinPath.IsWindowsPath("Z:/x"));
        Assert.True(WinPath.IsWindowsPath("D:"));
        Assert.False(WinPath.IsWindowsPath("/x"));
        Assert.False(WinPath.IsWindowsPath("C:x"));
        Assert.False(WinPath.IsWindowsPath(null));
    }

    [Fact]
    public void DataFolderIsRedirectedForTests() =>
        Assert.StartsWith(TestEnvironment.DataHome, Paths.Root);
}

public class CommandLineTests
{
    [Theory]
    [InlineData("run \"{gameExe}\" --execute", new[] { "run", "{gameExe}", "--execute" })]
    [InlineData("run \"{gameFolder}\"", new[] { "run", "{gameFolder}" })]
    [InlineData("  a   b  ", new[] { "a", "b" })]
    [InlineData("\"a b\"c d", new[] { "a bc", "d" })]
    [InlineData(@"x\y\z", new[] { @"x\y\z" })]
    [InlineData(@"a\\""b c"" d", new[] { @"a\b c", "d" })]
    [InlineData(@"a\""b", new[] { "a\"b" })]
    [InlineData(@"""a""""b""", new[] { "a\"b" })]
    [InlineData("\"\"", new[] { "" })]
    [InlineData(@"""C:\Program Files\""", new[] { "C:\\Program Files\"" })]
    public void SplitFollowsWindowsRules(string line, string[] expected) => Assert.Equal(expected, CommandLine.Split(line));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void SplitEmpty(string? line) => Assert.Empty(CommandLine.Split(line));

    [Fact]
    public void JoinQuotesOnlyWhatNeedsIt() =>
        Assert.Equal("run \"Z:\\a b\\g.exe\" --execute \"\"", CommandLine.Join(["run", @"Z:\a b\g.exe", "--execute", ""]));
}
