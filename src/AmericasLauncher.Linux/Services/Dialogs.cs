// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace AmericasLauncher.Linux.Services;

/// <summary>Message boxes, questions and file pickers (in place of WPF's MessageBox and the hand-built dialogs).</summary>
public interface IDialogs
{
    Task Message(string title, string text);
    Task<bool> Confirm(string title, string text, string ok = "OK", string cancel = "Cancel");
    Task<string?> Prompt(string title, string label, string initial = "");

    /// <summary>A list of choices as buttons; the index of the one clicked, or -1.</summary>
    Task<int> Choose(string title, string text, IReadOnlyList<string> items);

    Task<string?> PickFolder(string title, string? start);
    Task<string?> PickFile(string title, string? start, string? filterName = null, string[]? patterns = null);

    /// <summary>Shows any content in a dialog with a Close button.</summary>
    Task Show(string title, Control content, double width = 640, double height = 520);

    Task CopyText(string text);
}

/// <summary>Dialogs as small windows owned by the main window.</summary>
public sealed class WindowDialogs : IDialogs
{
    private static Window? Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    private static Window NewWindow(string title, double width, double? height = null) => new()
    {
        Title = title,
        Width = width,
        Height = height ?? double.NaN,
        SizeToContent = height == null ? SizeToContent.Height : SizeToContent.Manual,
        MaxHeight = 760,
        CanResize = height != null,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
    };

    private static async Task<T?> ShowAsync<T>(Window w)
    {
        if (Owner is { IsVisible: true } owner) return await w.ShowDialog<T?>(owner);
        var done = new TaskCompletionSource<T?>();
        T? result = default;
        w.Closed += (_, _) => done.TrySetResult(result);
        w.Tag = (Action<T?>)(r => result = r);
        w.Show();
        return await done.Task;
    }

    private static void Close<T>(Window w, T value)
    {
        if (w.Tag is Action<T?> set) set(value);
        w.Close(value);
    }

    private static Control Layout(Window w, Control body, params Button[] buttons)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons) bar.Children.Add(b);
        var dock = new DockPanel { Margin = new Thickness(20), LastChildFill = true };
        DockPanel.SetDock(bar, Dock.Bottom);
        bar.Margin = new Thickness(0, 16, 0, 0);
        dock.Children.Add(bar);
        dock.Children.Add(body);
        return dock;
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };

    private static Button Btn(string text, bool accent = false)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        return b;
    }

    public async Task Message(string title, string text)
    {
        var w = NewWindow(title, 520);
        var ok = Btn("OK", true);
        ok.Click += (_, _) => Close(w, true);
        w.Content = Layout(w, new ScrollViewer { Content = Text(text) }, ok);
        await ShowAsync<bool>(w);
    }

    public async Task<bool> Confirm(string title, string text, string ok = "OK", string cancel = "Cancel")
    {
        var w = NewWindow(title, 520);
        var yes = Btn(ok, true);
        var no = Btn(cancel);
        yes.Click += (_, _) => Close(w, true);
        no.Click += (_, _) => Close(w, false);
        w.Content = Layout(w, new ScrollViewer { Content = Text(text) }, no, yes);
        return await ShowAsync<bool>(w);
    }

    public async Task<string?> Prompt(string title, string label, string initial = "")
    {
        var w = NewWindow(title, 520);
        var box = new TextBox { Text = initial };
        var ok = Btn("OK", true);
        var cancel = Btn("Cancel");
        ok.Click += (_, _) => Close<string?>(w, box.Text ?? "");
        cancel.Click += (_, _) => Close<string?>(w, null);
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Close<string?>(w, box.Text ?? ""); };
        var body = new StackPanel { Spacing = 8, Children = { Text(label), box } };
        w.Content = Layout(w, body, cancel, ok);
        w.Opened += (_, _) => box.Focus();
        return await ShowAsync<string?>(w);
    }

    public async Task<int> Choose(string title, string text, IReadOnlyList<string> items)
    {
        var w = NewWindow(title, 560, Math.Min(640, 180 + items.Count * 44));
        var list = new StackPanel { Spacing = 6 };
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var b = new Button { Content = items[i], HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += (_, _) => Close(w, index);
            list.Children.Add(b);
        }
        var cancel = Btn("Cancel");
        cancel.Click += (_, _) => Close(w, -1);
        var body = new DockPanel();
        var header = Text(text);
        header.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(new ScrollViewer { Content = list });
        w.Content = Layout(w, body, cancel);
        var result = await ShowAsync<int?>(w);
        return result ?? -1;
    }

    public async Task Show(string title, Control content, double width = 640, double height = 520)
    {
        var w = NewWindow(title, width, height);
        var close = Btn("Close", true);
        close.Click += (_, _) => Close(w, true);
        w.Content = Layout(w, content, close);
        await ShowAsync<bool>(w);
    }

    private static IStorageProvider? Storage => Owner?.StorageProvider;

    public async Task<string?> PickFolder(string title, string? start)
    {
        if (Storage is not { CanPickFolder: true } sp) return await Prompt(title, "Folder path:", start ?? "");
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
            options.SuggestedStartLocation = await sp.TryGetFolderFromPathAsync(start);
        var picked = await sp.OpenFolderPickerAsync(options);
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFile(string title, string? start, string? filterName = null, string[]? patterns = null)
    {
        if (Storage is not { CanOpen: true } sp) return await Prompt(title, "File path:", start ?? "");
        var options = new FilePickerOpenOptions { Title = title, AllowMultiple = false };
        if (patterns != null)
            options.FileTypeFilter = [new FilePickerFileType(filterName ?? "Files") { Patterns = patterns }, FilePickerFileTypes.All];
        var dir = Directory.Exists(start) ? start : Path.GetDirectoryName(start ?? "");
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            options.SuggestedStartLocation = await sp.TryGetFolderFromPathAsync(dir);
        var picked = await sp.OpenFilePickerAsync(options);
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public async Task CopyText(string text)
    {
        if (Owner?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }
}
