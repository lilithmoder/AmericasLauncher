// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using AmericasLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>Port Status: "The race" from portwatch-vi.xyz (unchanged from the Windows launcher).</summary>
public sealed partial class PortStatusViewModel : PageViewModel
{
    private readonly PortStatusService _service = new();
    private bool _loaded;

    public PortStatusViewModel(AppServices app) : base(app, "Port Status", Icons.Chart) { }

    public ObservableCollection<RaceEntry> Race { get; } = new();

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _leader = "";
    [ObservableProperty] private bool _busy;

    public override Task OnShownAsync() => _loaded ? Task.CompletedTask : Refresh();

    [RelayCommand]
    private async Task Refresh()
    {
        if (Busy) return;
        Busy = true;
        Status = "Loading...";
        try
        {
            var report = await _service.FetchAsync();
            Race.Clear();
            foreach (var r in report.Race) Race.Add(r);
            Leader = report.Leader is { } l ? $"Leader: {l.Name} ({l.ScoreText})   Top 3 average: {report.Top3Average:0.0}" : "";
            Status = $"Updated {report.UpdatedAt}";
            _loaded = true;
        }
        catch (Exception ex)
        {
            Status = "Could not load the race: " + ex.Message;
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private Task OpenSite() => App.OpenAsync(PortStatusService.SiteUrl);

    [RelayCommand]
    private Task OpenEntry(RaceEntry entry) =>
        App.OpenAsync(entry.ReportUrl.Length > 0 ? entry.ReportUrl : entry.HasRepo ? entry.RepoUrl : PortStatusService.SiteUrl);
}
