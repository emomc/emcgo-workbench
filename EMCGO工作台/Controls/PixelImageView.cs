using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Emcgo.Controls;

public sealed class PixelImageView : FrameworkElement
{
    private BitmapPixelReader? _pixelReader;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(BitmapSource), typeof(PixelImageView),
        new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            OnSourceChanged));

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(int), typeof(PixelImageView),
        new FrameworkPropertyMetadata(16,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender),
        value => (int)value > 0 && (int)value <= 256);

    public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
        nameof(ShowGrid), typeof(bool), typeof(PixelImageView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public PixelImageView()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public BitmapSource? Source
    {
        get => (BitmapSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int Zoom
    {
        get => (int)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    public event EventHandler<PixelHoverEventArgs>? PixelHovered;

    protected override Size MeasureOverride(Size availableSize)
    {
        return Source is { } source
            ? new Size(source.PixelWidth * (double)Zoom, source.PixelHeight * (double)Zoom)
            : new Size(0, 0);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Source is not { } source)
        {
            return;
        }

        var imageBounds = new Rect(0, 0, source.PixelWidth * (double)Zoom, source.PixelHeight * (double)Zoom);
        drawingContext.DrawRectangle(BitmapPreviewDrawing.Checkerboard, null, imageBounds);
        drawingContext.DrawImage(source, imageBounds);
        if (!ShowGrid)
        {
            return;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Pen vertical = BitmapPreviewDrawing.PixelPen(BitmapPreviewDrawing.GridShadow, dpi.DpiScaleX);
        Pen horizontal = BitmapPreviewDrawing.PixelPen(BitmapPreviewDrawing.GridShadow, dpi.DpiScaleY);
        for (int column = 1; column < source.PixelWidth; column++)
        {
            double x = BitmapPreviewDrawing.AlignLine(column * (double)Zoom, dpi.DpiScaleX);
            drawingContext.DrawLine(vertical, new Point(x, 0), new Point(x, imageBounds.Height));
        }

        for (int row = 1; row < source.PixelHeight; row++)
        {
            double y = BitmapPreviewDrawing.AlignLine(row * (double)Zoom, dpi.DpiScaleY);
            drawingContext.DrawLine(horizontal, new Point(0, y), new Point(imageBounds.Width, y));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point position = e.GetPosition(this);
        if (_pixelReader is null || Source is not { } source || position.X < 0 || position.Y < 0 ||
            position.X >= source.PixelWidth * (double)Zoom || position.Y >= source.PixelHeight * (double)Zoom)
        {
            PixelHovered?.Invoke(this, PixelHoverEventArgs.Outside);
            return;
        }

        PixelHovered?.Invoke(this, _pixelReader.Read((int)Math.Floor(position.X / Zoom), (int)Math.Floor(position.Y / Zoom)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        PixelHovered?.Invoke(this, PixelHoverEventArgs.Outside);
    }

    private static void OnSourceChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var view = (PixelImageView)dependencyObject;
        view._pixelReader = e.NewValue is BitmapSource source ? new BitmapPixelReader(source) : null;
        view.PixelHovered?.Invoke(view, PixelHoverEventArgs.Outside);
    }
}
