// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using AmericasLauncher.Linux.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>A folder on the Game Data page.</summary>
public sealed partial class DataFolderViewModel(string name, string description, string path) : ObservableObject
{
    public string Name { get; } = name;
    public string Description { get; } = description;
    public string Path { get; } = path;
    [ObservableProperty] private bool _exists;
    [ObservableProperty] private string _info = "";
}

/// <summary>
/// Game Data (the Save and Mods pages of the Windows launcher): the runners' data folders inside the Wine prefix,
/// with their size, and a button to open each. Nothing is changed here.
/// </summary>
public sealed partial class GameDataViewModel : PageViewModel
{
    private const int MaxListed = 500;

    public GameDataViewModel(AppServices app) : base(app, "Game Data", Icons.Folder) { }

    public ObservableCollection<DataFolderViewModel> Folders { get; } = new();

    [ObservableProperty] private string _modsList = "";
    [ObservableProperty] private string _prefixText = "";

    public override Task OnShownAsync() => RefreshAsync();

    /// <summary>data\&lt;TITLE_ID&gt;\saves: the newest one that has a saves folder (as the Windows launcher).</summary>
    public static string? FindSaves(string darnerHome)
    {
        try
        {
            var data = System.IO.Path.Combine(darnerHome, "data");
            if (!Directory.Exists(data)) return null;
            return Directory.EnumerateDirectories(data)
                .Select(d => System.IO.Path.Combine(d, "saves"))
                .Where(Directory.Exists)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var prefix = Core.PrefixFor("default");
        PrefixText = Core.Linux.PerRunnerPrefix
            ? $"Each runner has its own prefix in {System.IO.Path.GetDirectoryName(prefix.Dir)}; the shared folders below are those of the default prefix."
            : $"Wine prefix: {prefix.Dir}" + (prefix.IsInitialised ? "" : " (not created yet: it is made at the first start)");
        var darnerPrefix = Core.PrefixFor(RunnerCatalog.DarnerId);
        var saves = FindSaves(darnerPrefix.DarnerHome);
        var mods = System.IO.Path.Combine(darnerPrefix.DarnerHome, "mods");

        Folders.Clear();
        Folders.Add(new DataFolderViewModel("Darner saves", "data/<TITLE_ID>/saves: made when the game first saves with Darner.",
            saves ?? System.IO.Path.Combine(darnerPrefix.DarnerHome, "data")));
        Folders.Add(new DataFolderViewModel("Darner mods", "Put mods here; Darner loads them at the start.", mods));
        Folders.Add(new DataFolderViewModel("Darner settings", "darner-settings.txt and bindings.ini.", darnerPrefix.DarnerHome));
        Folders.Add(new DataFolderViewModel("VIctory data", "Caches and data of the VIctory forks (CGBJ, ReVIctory, Custom Runners).", prefix.VictoryHome));
        Folders.Add(new DataFolderViewModel("XCL data", "XCL_DATA_ROOT of the XCL runners.", prefix.XclHome));
        Folders.Add(new DataFolderViewModel("FoxHound settings", "launcher.ini.", Core.PrefixFor("foxhound").FoxHoundHome));
        Folders.Add(new DataFolderViewModel("Wine prefix", "The whole Windows side (drive_c).", prefix.Dir));

        try { Directory.CreateDirectory(mods); } catch { /* shown as missing */ }
        var (sizes, list) = await Task.Run(() =>
        {
            var s = Folders.Select(f => Directory.Exists(f.Path) ? LinuxRunnerService.FormatBytes(LinuxRunnerService.GetDirectorySize(f.Path)) : "").ToList();
            return (s, ListFiles(mods));
        });
        for (var i = 0; i < Folders.Count; i++)
        {
            Folders[i].Exists = Directory.Exists(Folders[i].Path);
            Folders[i].Info = Folders[i].Exists ? sizes[i] : "not there yet";
        }
        ModsList = list.Length == 0 ? "No mods are installed." : list;
    }

    private static string ListFiles(string root)
    {
        var names = new List<string>();
        var count = 0;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
            {
                count++;
                if (names.Count < MaxListed) names.Add(System.IO.Path.GetRelativePath(root, entry) + (Directory.Exists(entry) ? "/" : ""));
            }
        }
        catch { /* unreadable: shown as empty */ }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        if (count > names.Count) names.Add($"... and {count - names.Count} more");
        return string.Join(Environment.NewLine, names);
    }

    [RelayCommand]
    private Task Open(DataFolderViewModel folder) => App.OpenAsync(folder.Path);
}
