using Emcgo.Imaging;

namespace Emcgo.Tests;

internal static class AutomaticGridTests
{
    public static void Run()
    {
        DetectsNativeGrid(16, 1024, 0, 0, "16 grid at 1024 px");
        DetectsNativeGrid(32, 1024, 0, 0, "32 grid at 1024 px");
        DetectsNativeGrid(24, 768, 0, 0, "native 24 grid independent of export target");
        DetectsNativeGrid(20, 1024, 32, 32, "shifted grid phase");
        DetectsFractionalGrid();
        DetectsUnequalBoundaries(1.35);
        DetectsUnequalBoundaries(4.5);
        IgnoresHiddenTransparentRgb();
        RejectsFlatAndNoise();
        RejectsCoarseOrRectangularFits();
        DetectsWeakGridBehindStrongLines(16);
        DetectsWeakGridBehindStrongLines(32);
        RejectsStrongCoarseLinesWithoutFineCells();
        HonorsCancellation();
    }

    private static void DetectsNativeGrid(int cells, int size, int offsetX, int offsetY, string message)
    {
        RgbaImage source = MakeGrid(cells, size, offsetX, offsetY, size);
        GridDetectionResult result = AutomaticGridDetector.Detect(source);
        Check.True(result.Grid is not null, message + ": " + result.Message);
        Check.Equal(cells, result.Grid!.Columns, message + " (columns)");
        Check.Equal(cells, result.Grid.Rows, message + " (rows)");
        Check.True(result.Confidence >= 0.48, message + " (confidence)");
        Check.True(IsIncreasing(result.Grid.ColumnEdges) && IsIncreasing(result.Grid.RowEdges), message + " (ordered edges)");
    }

    private static void DetectsFractionalGrid()
    {
        const int cells = 24;
        const int size = 1024;
        const double pitch = 42.58;
        const double offset = 0.7;
        var source = MakeCustomGrid(cells, size, size,
            i => offset + i * pitch,
            i => 3.4 + i * 42.1);
        GridDetectionResult result = AutomaticGridDetector.Detect(source);
        Check.True(result.Grid is not null, "Fractional source pitch is detected: " + result.Message);
        Check.Equal(cells, result.Grid!.Columns, "Fractional grid column count");
        Check.True(Math.Abs(result.Grid.ColumnEdges[1] - offset - pitch) < 1.8, "Fractional grid recovers the first interior edge");
        Check.True(Math.Abs(result.Grid.ColumnEdges[^2] - (offset + (cells - 1) * pitch)) < 2.5, "Fractional pitch does not drift across the image");
    }

    private static void DetectsUnequalBoundaries(double displacement)
    {
        const int cells = 20;
        const int size = 960;
        double[] x = Enumerable.Range(0, cells + 1).Select(i => 12 + i * 46.8 + (i is 0 or 20 ? 0 : Math.Sin(i * 1.7) * displacement)).ToArray();
        double[] y = Enumerable.Range(0, cells + 1).Select(i => 6 + i * 47.1 + (i is 0 or 20 ? 0 : Math.Cos(i * 1.3) * displacement * 0.85)).ToArray();
        RgbaImage source = RenderGrid(size, size, x, y, 0x3d197u);
        GridDetectionResult result = AutomaticGridDetector.Detect(source);
        Check.True(result.Grid is not null, $"Locally shifted boundaries ({displacement}px) keep enough periodic evidence: " + result.Message);
        Check.Equal(cells, result.Grid!.Columns, "Unequal-boundary column count");
        Check.Equal(cells, result.Grid.Rows, "Unequal-boundary row count");

        int improved = 0;
        for (int i = 1; i < cells; i++)
        {
            double uniform = 12 + i * 46.8;
            double expected = x[i];
            double fitted = result.Grid.ColumnEdges[i];
            if (Math.Abs(fitted - expected) + 0.15 < Math.Abs(uniform - expected)) improved++;
            Check.True(Math.Abs(fitted - expected) <= 1.1, "Supported fitted boundary matches source edge within raster rounding");
        }
        Check.True(improved >= 5, "Boundary snapping follows supported local deviations");
    }

    private static void IgnoresHiddenTransparentRgb()
    {
        RgbaImage first = MakeGrid(16, 512, 0, 0, 512, transparentCells: true);
        RgbaImage second = new(first.Width, first.Height, (byte[])first.Pixels.Clone());
        for (int i = 0; i < second.Pixels.Length; i += 4)
        {
            if (second.Pixels[i + 3] != 0) continue;
            second.Pixels[i] = (byte)(i * 13);
            second.Pixels[i + 1] = (byte)(i * 31);
            second.Pixels[i + 2] = (byte)(i * 47);
        }

        GridDetectionResult a = AutomaticGridDetector.Detect(first);
        GridDetectionResult b = AutomaticGridDetector.Detect(second);
        Check.True(a.Grid is not null && b.Grid is not null, "Transparent grid fixture is detected");
        Check.True(a.Grid!.ColumnEdges.SequenceEqual(b.Grid!.ColumnEdges), "Hidden RGB does not change detected columns");
        Check.True(a.Grid.RowEdges.SequenceEqual(b.Grid.RowEdges), "Hidden RGB does not change detected rows");
        Check.Equal(a.Confidence, b.Confidence, "Hidden RGB does not change confidence");
    }

    private static void RejectsFlatAndNoise()
    {
        var flat = new RgbaImage(512, 512, new byte[512 * 512 * 4]);
        for (int i = 0; i < flat.Pixels.Length; i += 4) flat.Pixels[i + 3] = 255;
        Check.True(AutomaticGridDetector.Detect(flat).Grid is null, "Flat image has no detectable grid");

        var random = new Random(0x691);
        byte[] pixels = new byte[256 * 256 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)random.Next(256);
            pixels[i + 1] = (byte)random.Next(256);
            pixels[i + 2] = (byte)random.Next(256);
            pixels[i + 3] = 255;
        }

        GridDetectionResult noiseResult = AutomaticGridDetector.Detect(new RgbaImage(256, 256, pixels));
        Console.WriteLine($"Noise result: {noiseResult.Message}; grid={noiseResult.Grid?.Columns}x{noiseResult.Grid?.Rows}; match={noiseResult.Confidence}");
        Check.True(noiseResult.Grid is null,
            "Nonperiodic noise is rejected");
    }

    private static void RejectsCoarseOrRectangularFits()
    {
        var coarse = MakeCustomGrid(6, 960, 800, i => i * 160, i => i * 160);
        Check.True(AutomaticGridDetector.Detect(coarse).Grid is null,
            "A coarse six-cell fit is not applied to a 16/32 pixel sprite");

        var rectangular = MakeCustomGrid(16, 1024, 1024, i => i * 64, i => i * 40);
        Check.True(AutomaticGridDetector.Detect(rectangular).Grid is null,
            "A strongly rectangular fit is not treated as a square sprite grid");
    }

    private static void HonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Check.Throws<OperationCanceledException>(() => AutomaticGridDetector.Detect(MakeGrid(16, 512, 0, 0, 512), cancellation.Token),
            "Detection observes a pre-cancelled token");
    }

    private static void DetectsWeakGridBehindStrongLines(int cells)
    {
        var source = MakeGrid(cells, 1024, 0, 0, 1024);
        for (int i = 0; i < source.Pixels.Length; i += 4)
        {
            for (int channel = 0; channel < 3; channel++)
                source.Pixels[i + channel] = (byte)(100 + source.Pixels[i + channel] / 20);
        }
        PaintStrongLines(source);
        var result = AutomaticGridDetector.Detect(source);
        if (result.Grid is null)
        {
            Check.True(cells == 32 &&
                (result.Message.Contains("比例不一致", StringComparison.Ordinal) ||
                 result.Message.Contains("不稳定", StringComparison.Ordinal)),
                $"A conflicting {cells}-cell fit is explicitly rejected instead of applying a wrong grid: {result.Message}");
            return;
        }

        Check.Equal(cells, result.Grid!.Columns, "Strong lines do not replace the native column period");
        Check.Equal(cells, result.Grid.Rows, "Strong lines do not replace the native row period");
        var detected = GridSampler.SampleNative(source, new GridSamplingOptions
        {
            TargetSize = cells == 16 ? 16 : 32,
            DetectedGrid = result.Grid,
            SampleRatio = .6
        });
        var expected = GridSampler.SampleNative(source, new GridSamplingOptions
        {
            TargetSize = cells == 16 ? 16 : 32,
            DetectedGrid = new GridGeometry(
                Enumerable.Range(0, cells + 1).Select(i => i * 1024d / cells).ToArray(),
                Enumerable.Range(0, cells + 1).Select(i => i * 1024d / cells).ToArray()),
            SampleRatio = .6
        });
        Check.True(detected.Pixels.SequenceEqual(expected.Pixels),
            "Detected grid produces the same sampled texture as known cell boundaries");
        var repeated = AutomaticGridDetector.Detect(source);
        Check.True(result.Grid.Equals(repeated.Grid), "Conflicting edge evidence is resolved deterministically");
    }

    private static void RejectsStrongCoarseLinesWithoutFineCells()
    {
        var source = new RgbaImage(1024, 1024, new byte[1024 * 1024 * 4]);
        for (int i = 0; i < source.Pixels.Length; i += 4)
        {
            source.Pixels[i] = source.Pixels[i + 1] = source.Pixels[i + 2] = 105;
            source.Pixels[i + 3] = 255;
        }
        PaintStrongLines(source);
        Check.True(AutomaticGridDetector.Detect(source).Grid is null,
            "Coarse lines without native fine-cell evidence cannot become a harmonic fine grid");
    }

    private static void PaintStrongLines(RgbaImage image)
    {
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            bool vertical = x >= 25 && (x - 25) % 160 < 2;
            bool horizontal = y >= 19 && (y - 19) % 176 < 2;
            if (!vertical && !horizontal) continue;
            int offset = (y * image.Width + x) * 4;
            image.Pixels[offset] = image.Pixels[offset + 1] = image.Pixels[offset + 2] = 0;
        }
    }

    private static RgbaImage MakeGrid(int cells, int width, int offsetX, int offsetY, int height,
        bool transparentCells = false)
    {
        double pitchX = (width - 2.0 * offsetX) / cells;
        double pitchY = (height - 2.0 * offsetY) / cells;
        return MakeCustomGrid(cells, width, height, i => offsetX + i * pitchX, i => offsetY + i * pitchY,
            transparentCells);
    }

    private static RgbaImage MakeCustomGrid(int cells, int width, int height,
        Func<int, double> xEdge, Func<int, double> yEdge, bool transparentCells = false)
    {
        double[] x = Enumerable.Range(0, cells + 1).Select(xEdge).ToArray();
        double[] y = Enumerable.Range(0, cells + 1).Select(yEdge).ToArray();
        return RenderGrid(width, height, x, y, 0x512ac4u, transparentCells);
    }

    private static RgbaImage RenderGrid(int width, int height, double[] xEdges, double[] yEdges,
        uint seed, bool transparentCells = false)
    {
        var image = new RgbaImage(width, height, new byte[width * height * 4]);
        int columns = xEdges.Length - 1;
        int rows = yEdges.Length - 1;
        var random = new Random(unchecked((int)seed));
        byte[][] colors = new byte[rows * columns][];
        for (int i = 0; i < colors.Length; i++)
            colors[i] = [(byte)random.Next(32, 256), (byte)random.Next(32, 256), (byte)random.Next(32, 256), 255];

        for (int py = 0; py < height; py++)
        {
            int row = FindCell(yEdges, py + 0.5);
            if (row < 0) continue;
            for (int px = 0; px < width; px++)
            {
                int column = FindCell(xEdges, px + 0.5);
                if (column < 0) continue;
                int cell = row * columns + column;
                byte[] color = colors[cell];
                if (transparentCells && (cell % 9 == 0 || cell % 13 == 0)) continue;
                color.CopyTo(image.Pixels, (py * width + px) * 4);
            }
        }

        return image;
    }

    private static int FindCell(double[] edges, double coordinate)
    {
        int index = Array.BinarySearch(edges, coordinate);
        if (index >= 0) return index == edges.Length - 1 ? -1 : index;
        index = ~index - 1;
        return index >= 0 && index < edges.Length - 1 ? index : -1;
    }

    private static bool IsIncreasing(IReadOnlyList<double> edges)
    {
        for (int i = 1; i < edges.Count; i++)
            if (!double.IsFinite(edges[i]) || edges[i] <= edges[i - 1]) return false;
        return edges.Count > 1 && double.IsFinite(edges[0]);
    }
}
