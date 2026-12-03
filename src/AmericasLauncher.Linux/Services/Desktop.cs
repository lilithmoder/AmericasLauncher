// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using AmericasLauncher.Linux.Platform;

namespace AmericasLauncher.Linux.Services;

/// <summary>Opens folders and links with the desktop's own programs (xdg-open), in place of explorer.exe.</summary>
public static class Desktop
{
    /// <summary>Opens a folder or a URL; returns a problem to show, or null.</summary>
    public static string? Open(string target)
    {
        try
        {
            if (!target.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(target) && !File.Exists(target))
                return $"{target} does not exist.";
            var opener = ToolchainService.Which("xdg-open") ?? ToolchainService.Which("gio");
            if (opener == null) return $"xdg-open is missing ({ToolchainService.InstallHint("xdg-open")}). The path is: {target}";
            var psi = new ProcessStartInfo(opener) { UseShellExecute = false };
            if (opener.EndsWith("gio", StringComparison.Ordinal)) psi.ArgumentList.Add("open");
            psi.ArgumentList.Add(target);
            using var _ = Process.Start(psi);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
