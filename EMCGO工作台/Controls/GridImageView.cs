using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Emcgo.Imaging;

namespace Emcgo.Controls;

public sealed class GridImageView : FrameworkElement
{
    private const double HandleSize = 10;
    private const double MinimumCoordinate = -8192;
    private const double MaximumCoordinate = 8192;
    private const double MaximumSide = 16384;
    private BitmapPixelReader? _pixelReader;
    private DragKind _dragKind;
    private Point _dragStart;
    private Rect _dragRegion;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(BitmapSource), typeof(GridImageView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSourceChanged));

    public static readonly DependencyProperty TargetSizeProperty = DependencyProperty.Register(
        nameof(TargetSize), typeof(int), typeof(GridImageView),
        new FrameworkPropertyMetadata(16, FrameworkPropertyMetadataOptions.AffectsRender),
        value => (int)value > 0 && (int)value <= 512);

    public static readonly DependencyProperty DetectedGridProperty = DependencyProperty.Register(
        nameof(DetectedGrid), typeof(GridGeometry), typeof(GridImageView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RegionXProperty = RegisterRegionProperty(nameof(RegionX), 0);
    public static readonly DependencyProperty RegionYProperty = RegisterRegionProperty(nameof(RegionY), 0);
    public static readonly DependencyProperty RegionSideProperty = RegisterRegionProperty(nameof(RegionSide), 1024);

    public static readonly DependencyProperty SampleRatioProperty = DependencyProperty.Register(
        nameof(SampleRatio), typeof(double), typeof(GridImageView),
        new FrameworkPropertyMetadata(0.6, FrameworkPropertyMetadataOptions.AffectsRender),
        value => double.IsFinite((double)value) && (double)value > 0 && (double)value <= 1);

    public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
        nameof(ShowGrid), typeof(bool), typeof(GridImageView),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowSampleAreaProperty = DependencyProperty.Register(
        nameof(ShowSampleArea), typeof(bool), typeof(GridImageView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(GridImageView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnReadOnlyChanged));

    public GridImageView()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public BitmapSource? Source
    {
        get => (BitmapSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int TargetSize
    {
        get => (int)GetValue(TargetSizeProperty);
        set => SetValue(TargetSizeProperty, value);
    }

    public GridGeometry? DetectedGrid
    {
        get => (GridGeometry?)GetValue(DetectedGridProperty);
        set => SetValue(DetectedGridProperty, value);
    }

    public double RegionX
    {
        get => (double)GetValue(RegionXProperty);
        set => SetValue(RegionXProperty, value);
    }

    public double RegionY
    {
        get => (double)GetValue(RegionYProperty);
        set => SetValue(RegionYProperty, value);
    }

    public double RegionSide
    {
        get => (double)GetValue(RegionSideProperty);
        set => SetValue(RegionSideProperty, value);
    }

    public double SampleRatio
    {
        get => (double)GetValue(SampleRatioProperty);
        set => SetValue(SampleRatioProperty, value);
    }

    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    public bool ShowSampleArea
    {
        get => (bool)GetValue(ShowSampleAreaProperty);
        set => SetValue(ShowSampleAreaProperty, value);
    }

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    public event EventHandler<PixelHoverEventArgs>? PixelHovered;

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Source is not { } source || !TryGetImageBounds(out Rect imageBounds, out double scale))
        {
            return;
        }

        drawingContext.DrawRectangle(BitmapPreviewDrawing.Checkerboard, null, imageBounds);
        drawingContext.DrawImage(source, imageBounds);

        GridGeometry? detected = DetectedGrid;
        Rect region = GetRegion();
        if (detected is not null)
        {
            region = new Rect(detected.ColumnEdges[0], detected.RowEdges[0],
                detected.ColumnEdges[^1] - detected.ColumnEdges[0],
                detected.RowEdges[^1] - detected.RowEdges[0]);
        }
        Rect displayRegion = ToDisplay(region, imageBounds, scale);

        if (ShowSampleArea)
        {
            int columns = detected?.Columns ?? TargetSize;
            int rows = detected?.Rows ?? TargetSize;
            for (int row = 0; row < rows; row++)
            {
                double top = detected is null ? displayRegion.Y + row * displayRegion.Height / rows
                    : imageBounds.Y + detected.RowEdges[row] * scale;
                double bottom = detected is null ? displayRegion.Y + (row + 1) * displayRegion.Height / rows
                    : imageBounds.Y + detected.RowEdges[row + 1] * scale;
                double cellHeight = bottom - top;
                double sampleHeight = cellHeight * SampleRatio;
                for (int column = 0; column < columns; column++)
                {
                    double left = detected is null ? displayRegion.X + column * displayRegion.Width / columns
                        : imageBounds.X + detected.ColumnEdges[column] * scale;
                    double right = detected is null ? displayRegion.X + (column + 1) * displayRegion.Width / columns
                        : imageBounds.X + detected.ColumnEdges[column + 1] * scale;
                    double cellWidth = right - left;
                    double sampleWidth = cellWidth * SampleRatio;
                    drawingContext.DrawRectangle(BitmapPreviewDrawing.SampleArea, null,
                        new Rect(left + (cellWidth - sampleWidth) / 2,
                            top + (cellHeight - sampleHeight) / 2, sampleWidth, sampleHeight));
                }
            }
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (ShowGrid)
        {
            DrawGrid(drawingContext, displayRegion, scale, imageBounds, DetectedGrid, dpi);
        }

        DrawRegionBorder(drawingContext, displayRegion, dpi);
        if (!IsReadOnly && IsEnabled)
        {
            Rect handle = GetHandleBounds(displayRegion);
            drawingContext.DrawRectangle(BitmapPreviewDrawing.RegionLine,
                BitmapPreviewDrawing.PixelPen(Brushes.Black, dpi.DpiScaleX), handle);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point position = e.GetPosition(this);
        if (_dragKind != DragKind.None && IsMouseCaptured)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                UpdateDrag(position);
                e.Handled = true;
            }
            else
            {
                ReleaseMouseCapture();
            }
        }

        UpdateCursor(position);
        RaisePixelHover(position);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        PixelHovered?.Invoke(this, PixelHoverEventArgs.Outside);
        if (!IsMouseCaptured)
        {
            Cursor = Cursors.Arrow;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!CanEdit || !TryGetImageBounds(out Rect bounds, out double scale))
        {
            return;
        }

        Point position = e.GetPosition(this);
        Rect region = GetRegion();
        Rect displayRegion = ToDisplay(region, bounds, scale);
        DragKind kind = IsOnHandle(position, displayRegion)
            ? DragKind.Resize
            : displayRegion.Contains(position) ? DragKind.Move : DragKind.None;
        if (kind == DragKind.None)
        {
            return;
        }

        Focus();
        if (CaptureMouse())
        {
            _dragStart = ToSource(position, bounds, scale);
            _dragRegion = region;
            _dragKind = kind;
            UpdateCursor(position);
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragKind == DragKind.None)
        {
            return;
        }

        UpdateDrag(e.GetPosition(this));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragKind = DragKind.None;
        UpdateCursor(Mouse.GetPosition(this));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!CanEdit || _dragKind != DragKind.None ||
            !TryGetImageBounds(out _, out _) || !new Rect(RenderSize).Contains(e.GetPosition(this)))
        {
            return;
        }

        Rect region = GetRegion();
        double side = Math.Clamp(region.Width * Math.Pow(1.1, -e.Delta / 120.0),
            1, MaximumSide);
        double centerX = region.X + region.Width / 2;
        double centerY = region.Y + region.Height / 2;
        double x = Math.Clamp(centerX - side / 2, MinimumCoordinate, MaximumCoordinate);
        double y = Math.Clamp(centerY - side / 2, MinimumCoordinate, MaximumCoordinate);
        SetRegion(x, y, side);
        RaisePixelHover(e.GetPosition(this));
        e.Handled = true;
    }

    private bool CanEdit => Source is not null && !IsReadOnly && IsEnabled;

    private static DependencyProperty RegisterRegionProperty(string name, double defaultValue)
    {
        return DependencyProperty.Register(name, typeof(double), typeof(GridImageView),
            new FrameworkPropertyMetadata(defaultValue,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault),
            value => double.IsFinite((double)value));
    }

    private static void OnSourceChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var view = (GridImageView)dependencyObject;
        if (view.IsMouseCaptured)
        {
            view.ReleaseMouseCapture();
        }

        view._pixelReader = e.NewValue is BitmapSource source ? new BitmapPixelReader(source) : null;
        view.Cursor = Cursors.Arrow;
        view.PixelHovered?.Invoke(view, PixelHoverEventArgs.Outside);
    }

    private static void OnReadOnlyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var view = (GridImageView)dependencyObject;
        if ((bool)e.NewValue && view.IsMouseCaptured)
        {
            view.ReleaseMouseCapture();
        }

        view.UpdateCursor(Mouse.GetPosition(view));
    }

    private bool TryGetImageBounds(out Rect bounds, out double scale)
    {
        bounds = Rect.Empty;
        scale = 0;
        if (Source is not { PixelWidth: > 0, PixelHeight: > 0 } source ||
            ActualWidth <= 0 || ActualHeight <= 0)
        {
            return false;
        }

        scale = Math.Min(ActualWidth / source.PixelWidth, ActualHeight / source.PixelHeight);
        double width = source.PixelWidth * scale;
        double height = source.PixelHeight * scale;
        bounds = new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
        return true;
    }

    private Rect GetRegion()
    {
        if (Source is null)
        {
            return Rect.Empty;
        }

        double side = Math.Clamp(RegionSide, 1, MaximumSide);
        double x = Math.Clamp(RegionX, MinimumCoordinate, MaximumCoordinate);
        double y = Math.Clamp(RegionY, MinimumCoordinate, MaximumCoordinate);
        return new Rect(x, y, side, side);
    }

    private static Rect ToDisplay(Rect sourceRegion, Rect bounds, double scale)
    {
        return new Rect(bounds.X + sourceRegion.X * scale, bounds.Y + sourceRegion.Y * scale,
            sourceRegion.Width * scale, sourceRegion.Height * scale);
    }

    private static Point ToSource(Point position, Rect bounds, double scale)
    {
        return new Point((position.X - bounds.X) / scale, (position.Y - bounds.Y) / scale);
    }

    private void DrawGrid(DrawingContext context, Rect region, double scale, Rect imageBounds,
        GridGeometry? detected, DpiScale dpi)
    {
        Pen verticalShadow = BitmapPreviewDrawing.PixelPen(BitmapPreviewDrawing.GridShadow, dpi.DpiScaleX, 3);
        Pen horizontalShadow = BitmapPreviewDrawing.PixelPen(BitmapPreviewDrawing.GridShadow, dpi.DpiScaleY, 3);
        Pen verticalLine = BitmapPreviewDrawing.PixelPen(BitmapPreviewDrawing.GridLine, dpi.DpiScaleX);
        Pen horizontalLine = BitmapPreviewDrawing.PixelPen(BitmapPreviewDrawing.GridLine, dpi.DpiScaleY);

        int columns = detected?.Columns ?? TargetSize;
        int rows = detected?.Rows ?? TargetSize;
        for (int i = 1; i < columns; i++)
        {
            double x = detected is null
                ? region.X + i * region.Width / columns
                : imageBounds.X + detected.ColumnEdges[i] * scale;
            x = BitmapPreviewDrawing.AlignLine(x, dpi.DpiScaleX);
            context.DrawLine(verticalShadow, new Point(x, region.Top), new Point(x, region.Bottom));
            context.DrawLine(verticalLine, new Point(x, region.Top), new Point(x, region.Bottom));
        }
        for (int i = 1; i < rows; i++)
        {
            double y = detected is null
                ? region.Y + i * region.Height / rows
                : imageBounds.Y + detected.RowEdges[i] * scale;
            y = BitmapPreviewDrawing.AlignLine(y, dpi.DpiScaleY);
            context.DrawLine(horizontalShadow, new Point(region.Left, y), new Point(region.Right, y));
            context.DrawLine(horizontalLine, new Point(region.Left, y), new Point(region.Right, y));
        }
    }

    private static void DrawRegionBorder(DrawingContext context, Rect region, DpiScale dpi)
    {
        DrawBorder(context, region, dpi, BitmapPreviewDrawing.GridShadow, 4);
        DrawBorder(context, region, dpi, BitmapPreviewDrawing.RegionLine, 2);
    }

    private static void DrawBorder(DrawingContext context, Rect region, DpiScale dpi, Brush brush, double pixels)
    {
        Pen vertical = BitmapPreviewDrawing.PixelPen(brush, dpi.DpiScaleX, pixels);
        Pen horizontal = BitmapPreviewDrawing.PixelPen(brush, dpi.DpiScaleY, pixels);
        double left = BitmapPreviewDrawing.AlignLine(region.Left, dpi.DpiScaleX, pixels);
        double right = BitmapPreviewDrawing.AlignLine(region.Right, dpi.DpiScaleX, pixels);
        double top = BitmapPreviewDrawing.AlignLine(region.Top, dpi.DpiScaleY, pixels);
        double bottom = BitmapPreviewDrawing.AlignLine(region.Bottom, dpi.DpiScaleY, pixels);
        context.DrawLine(vertical, new Point(left, top), new Point(left, bottom));
        context.DrawLine(vertical, new Point(right, top), new Point(right, bottom));
        context.DrawLine(horizontal, new Point(left, top), new Point(right, top));
        context.DrawLine(horizontal, new Point(left, bottom), new Point(right, bottom));
    }

    private void UpdateDrag(Point position)
    {
        if (!CanEdit || !TryGetImageBounds(out Rect bounds, out double scale))
        {
            return;
        }

        Point current = ToSource(position, bounds, scale);
        Vector delta = current - _dragStart;
        if (_dragKind == DragKind.Move)
        {
            SetCurrentValue(RegionXProperty, Math.Clamp(_dragRegion.X + delta.X, MinimumCoordinate, MaximumCoordinate));
            SetCurrentValue(RegionYProperty, Math.Clamp(_dragRegion.Y + delta.Y, MinimumCoordinate, MaximumCoordinate));
        }
        else if (_dragKind == DragKind.Resize)
        {
            double side = Math.Clamp(_dragRegion.Width + (delta.X + delta.Y) / 2, 1, MaximumSide);
            SetCurrentValue(RegionSideProperty, side);
        }
    }

    private void SetRegion(double x, double y, double side)
    {
        if (side <= RegionSide)
        {
            SetCurrentValue(RegionSideProperty, side);
            SetCurrentValue(RegionXProperty, x);
            SetCurrentValue(RegionYProperty, y);
        }
        else
        {
            SetCurrentValue(RegionXProperty, x);
            SetCurrentValue(RegionYProperty, y);
            SetCurrentValue(RegionSideProperty, side);
        }
    }

    private void UpdateCursor(Point position)
    {
        if (!CanEdit || !TryGetImageBounds(out Rect bounds, out double scale))
        {
            Cursor = Cursors.Arrow;
            return;
        }

        Rect region = ToDisplay(GetRegion(), bounds, scale);
        Cursor = _dragKind == DragKind.Resize || IsOnHandle(position, region)
            ? Cursors.SizeNWSE
            : _dragKind == DragKind.Move || region.Contains(position) ? Cursors.SizeAll : Cursors.Arrow;
    }

    private bool IsOnHandle(Point position, Rect region)
    {
        Rect handle = GetHandleBounds(region);
        Rect viewport = new(RenderSize);
        Rect visibleHandle = Rect.Intersect(handle, viewport);
        if (visibleHandle.IsEmpty || visibleHandle.Width <= 0 || visibleHandle.Height <= 0)
        {
            return false;
        }

        handle.Inflate(HandleSize / 2, HandleSize / 2);
        return Rect.Intersect(handle, viewport).Contains(position);
    }

    private static Rect GetHandleBounds(Rect region)
    {
        return new Rect(region.Right - HandleSize / 2,
            region.Bottom - HandleSize / 2, HandleSize, HandleSize);
    }

    private void RaisePixelHover(Point position)
    {
        if (_pixelReader is null || !TryGetImageBounds(out Rect bounds, out double scale) ||
            position.X < bounds.Left || position.X >= bounds.Right || position.Y < bounds.Top || position.Y >= bounds.Bottom)
        {
            PixelHovered?.Invoke(this, PixelHoverEventArgs.Outside);
            return;
        }

        Point sourcePoint = ToSource(position, bounds, scale);
        PixelHovered?.Invoke(this, _pixelReader.Read((int)Math.Floor(sourcePoint.X), (int)Math.Floor(sourcePoint.Y)));
    }

    private enum DragKind
    {
        None,
        Move,
        Resize
    }
}
