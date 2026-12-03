// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using AmericasLauncher.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>One log line: the raw text (with its colour codes) and the plain text.</summary>
public sealed class LogLine
{
    public LogLine(string raw)
    {
        Raw = raw;
        Plain = TerminalText.StripControlSequences(raw);
    }

    public string Raw { get; }
    public string Plain { get; }
}

/// <summary>
/// A log box: any thread writes lines, the UI thread shows them every 50 ms (as AnsiLogBox does), at most
/// <see cref="MaxLines"/> lines are kept, and the input line under it can be sent to a running program.
/// </summary>
public sealed partial class LogViewModel : ObservableObject
{
    public const int MaxLines = 2500;
    private const int FlushBatch = 400;

    private readonly ConcurrentQueue<string> _queue = new();
    private DispatcherTimer? _timer;

    public LogViewModel(bool showInput = false) => ShowInput = showInput;

    public ObservableCollection<LogLine> Lines { get; } = new();

    public bool ShowInput { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _input = "";

    /// <summary>Where typed lines go (the running game's input); null when nothing is running.</summary>
    public Action<string>? Sender { get; set; }

    /// <summary>Raised on the UI thread after lines were added (the view scrolls down).</summary>
    public event Action? LinesAdded;

    /// <summary>Copies the whole log (the view sets this; it needs the window's clipboard).</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    public void Write(string line)
    {
        foreach (var part in line.Replace("\r\n", "\n").Split('\n'))
            _queue.Enqueue(part.TrimEnd('\r'));
        if (Dispatcher.UIThread.CheckAccess()) EnsureTimer();
        else Dispatcher.UIThread.Post(EnsureTimer);
    }

    private void EnsureTimer()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => Flush());
        _timer.Start();
    }

    /// <summary>Moves queued lines into <see cref="Lines"/> (called by the timer; tests call it directly).</summary>
    public void Flush()
    {
        if (_queue.IsEmpty) return;
        var batch = new List<string>();
        while (batch.Count < FlushBatch && _queue.TryDequeue(out var line)) batch.Add(line);
        // A flood: what is still queued beyond the limit would be trimmed at once anyway.
        while (_queue.Count > MaxLines && _queue.TryDequeue(out _)) { }

        foreach (var line in batch) Lines.Add(new LogLine(line));
        if (Lines.Count > MaxLines + 200)
            while (Lines.Count > MaxLines) Lines.RemoveAt(0);
        LinesAdded?.Invoke();
    }

    public string AllText => string.Join(Environment.NewLine, Lines.Select(l => l.Plain));

    private bool CanSend() => Input.Length > 0;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private void Send()
    {
        var text = Input;
        Input = "";
        Write("> " + text);
        if (Sender != null) Sender(text);
        else Write("(Nothing is running, so nothing received this.)");
    }

    [RelayCommand]
    private void Clear()
    {
        while (_queue.TryDequeue(out _)) { }
        Lines.Clear();
    }

    [RelayCommand]
    private async Task CopyAll()
    {
        if (CopyToClipboard != null) await CopyToClipboard(AllText);
    }
}
