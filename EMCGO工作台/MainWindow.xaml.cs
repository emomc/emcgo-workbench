using System.ComponentModel;
using System.Windows;
using Emcgo.Controls;
using Emcgo.ViewModels;

namespace EMCGO工作台;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        var arguments = Environment.GetCommandLineArgs();
        if (arguments.Length > 1 && System.IO.File.Exists(arguments[1]))
            await ViewModel.LoadSourceFileAsync(arguments[1]);
    }

    private void SourcePixelHovered(object? sender, PixelHoverEventArgs e) => UpdateHover("原图", e);
    private void ResultPixelHovered(object? sender, PixelHoverEventArgs e) => UpdateHover("贴图", e);
    private void UpdateHover(string name, PixelHoverEventArgs e) => ViewModel.PixelStatus = e.IsInside
        ? $"{name} ({e.X}, {e.Y})   RGBA {e.R}, {e.G}, {e.B}, {e.A}" : "";

    private void ResultFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        var maximum = Math.Max(1, (int)(Math.Min(e.NewSize.Width, e.NewSize.Height) - 4) / ViewModel.TargetSize);
        if (ViewModel.ResultZoom > maximum)
            ViewModel.ResultZoom = ViewModel.ZoomLevels.LastOrDefault(zoom => zoom <= maximum, 1);
    }

    private void WindowClosing(object? sender, CancelEventArgs e) => ViewModel.Dispose();
}
