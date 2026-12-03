// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.ViewModels;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace AmericasLauncher.Linux.Views;

public partial class MainWindow : Window
{
    public MainWindow() => AvaloniaXamlLoader.Load(this);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        (DataContext as MainViewModel)?.OnClosing();
        base.OnClosing(e);
    }
}

public static class Converters
{
    /// <summary>Path data (a string) to a Geometry, for the sidebar icons.</summary>
    public static readonly IValueConverter Geometry =
        new FuncValueConverter<string?, Geometry?>(s => string.IsNullOrEmpty(s) ? null : StreamGeometry.Parse(s));
}
