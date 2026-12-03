// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.ViewModels;
using AmericasLauncher.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace AmericasLauncher.Linux.Controls;

/// <summary>One log line with its terminal colours (cargo, git and the runners colour their output).</summary>
public sealed class LogLineBlock : SelectableTextBlock
{
    public static readonly StyledProperty<LogLine?> LineProperty =
        AvaloniaProperty.Register<LogLineBlock, LogLine?>(nameof(Line));

    private static readonly Dictionary<Color, IBrush> Brushes = new();

    public LogLine? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LineProperty) Build(change.GetNewValue<LogLine?>());
    }

    private static IBrush BrushFor(Color c)
    {
        lock (Brushes)
        {
            if (!Brushes.TryGetValue(c, out var b)) Brushes[c] = b = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c);
            return b;
        }
    }

    private void Build(LogLine? line)
    {
        Inlines?.Clear();
        if (line == null) return;
        if (line.Raw.IndexOf('\x1b') < 0 && line.Raw.IndexOf('\x9b') < 0)
        {
            Text = line.Raw;
            return;
        }
        Text = null;
        var inlines = Inlines ??= new InlineCollection();
        foreach (var seg in TerminalText.Segments(line.Raw))
        {
            if (seg.Text.Length == 0) continue;
            var run = new Run(seg.Text);
            if (seg.Style.Foreground is { } fg) run.Foreground = BrushFor(seg.Style.Dim ? Color.FromArgb(170, fg.R, fg.G, fg.B) : fg);
            if (seg.Style.Background is { } bg) run.Background = BrushFor(bg);
            if (seg.Style.Bold) run.FontWeight = FontWeight.Bold;
            if (seg.Style.Italic) run.FontStyle = FontStyle.Italic;
            if (seg.Style.Underline) run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
            inlines.Add(run);
        }
    }
}
