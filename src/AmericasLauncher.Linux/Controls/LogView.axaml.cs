// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace AmericasLauncher.Linux.Controls;

/// <summary>The log box: coloured lines, follows the end unless you scrolled up, Copy all, Clear, and an input line.</summary>
public partial class LogView : UserControl
{
    private LogViewModel? _vm;
    private ListBox? _list;

    public LogView()
    {
        AvaloniaXamlLoader.Load(this);
        _list = this.FindControl<ListBox>("List");
        _list?.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.LinesAdded -= ScrollToEnd;
        _vm = DataContext as LogViewModel;
        if (_vm != null)
        {
            _vm.LinesAdded += ScrollToEnd;
            _vm.CopyToClipboard = async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            };
            ScrollToEnd();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_vm != null) _vm.LinesAdded -= ScrollToEnd;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_vm != null)
        {
            _vm.LinesAdded -= ScrollToEnd;
            _vm.LinesAdded += ScrollToEnd;
            ScrollToEnd();
        }
    }

    // True while the view shows the end of the log; scrolling up to read stops the following until you scroll back down.
    private bool _following = true;

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y != 0 || e.OffsetDelta.Y == 0 || _list?.Scroll is not { } s) return;
        _following = s.Offset.Y + s.Viewport.Height >= s.Extent.Height - 40;
    }

    private void ScrollToEnd()
    {
        if (_list == null || _vm == null || _vm.Lines.Count == 0 || !_following) return;
        _list.ScrollIntoView(_vm.Lines.Count - 1);
    }
}
