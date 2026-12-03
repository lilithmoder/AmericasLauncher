// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;

namespace AmericasLauncher.Linux;

public static class AppInfo
{
    /// <summary>The launcher version, e.g. "2.1.1-linux" (the upstream version it was ported from, plus "-linux").</summary>
    public static readonly string Version =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0-linux";
}
