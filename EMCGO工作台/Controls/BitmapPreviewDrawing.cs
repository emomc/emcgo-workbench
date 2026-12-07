using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Emcgo.Controls;

internal static class BitmapPreviewDrawing
{
    internal static readonly Brush Checkerboard = CreateCheckerboard();
    internal static readonly Brush GridShadow = FrozenBrush(Color.FromArgb(170, 0, 0, 0));
    internal static readonly Brush GridLine = FrozenBrush(Color.FromArgb(180, 255, 255, 255));
    internal static readonly Brush RegionLine = FrozenBrush(Color.FromRgb(32, 210, 172));
    internal static readonly Brush SampleArea = FrozenBrush(Color.FromArgb(48, 32, 210, 172));

    internal static double AlignLine(double value, double dpiScale, double pixelThickness = 1)
    {
        return (Math.Round(value * dpiScale - pixelThickness / 2) + pixelThickness / 2) / dpiScale;
    }

    internal static Pen PixelPen(Brush brush, double dpiScale, double pixelThickness = 1)
    {
        var pen = new Pen(brush, pixelThickness / dpiScale);
        pen.Freeze();
        return pen;
    }

    private static Brush CreateCheckerboard()
    {
        var drawing = new DrawingGroup();
        using (DrawingContext context = drawing.Open())
        {
            context.DrawRectangle(FrozenBrush(Color.FromRgb(232, 235, 239)), null, new Rect(0, 0, 16, 16));
            Brush alternate = FrozenBrush(Color.FromRgb(203, 210, 218));
            context.DrawRectangle(alternate, null, new Rect(0, 0, 8, 8));
            context.DrawRectangle(alternate, null, new Rect(8, 8, 8, 8));
        }

        drawing.Freeze();
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 16, 16),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 16, 16),
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top
        };
        brush.Freeze();
        return brush;
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

internal sealed class BitmapPixelReader
{
    private readonly BitmapSource _source;
    private readonly byte[] _pixel = new byte[4];

    internal BitmapPixelReader(BitmapSource source)
    {
        // Bgra32 is straight alpha, so hover values never expose premultiplied RGB.
        _source = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
    }

    internal PixelHoverEventArgs Read(int x, int y)
    {
        if (x < 0 || y < 0 || x >= _source.PixelWidth || y >= _source.PixelHeight)
        {
            return PixelHoverEventArgs.Outside;
        }

        _source.CopyPixels(new Int32Rect(x, y, 1, 1), _pixel, 4, 0);
        return new PixelHoverEventArgs(x, y, _pixel[2], _pixel[1], _pixel[0], _pixel[3], true);
    }
}
