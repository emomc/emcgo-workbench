using System.IO;
using System.Text.Json;
using Emcgo.Imaging;
using Emcgo.Services;

namespace Emcgo.Tests;

internal static class AdaptiveSamplingTests
{
    public static void Run()
    {
        GeometryCopiesAndComparesEdges();
        SamplesUnevenNativeCells();
        KeepsDetectedTransparentCellsTransparent();
        WeightsOutsideRectangularCoverage();
        PreservesSmallNativeCellsOnCanvas();
        FitsLargeNativeGridWithoutBlending();
        DownscalesByAreaMajority();
        RejectsInvalidGeometry();
    }

    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "Emcgo.Tests", "adaptive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await RoundTripsDetectedGridAsync(root);
            await LoadsVersionOneUniformSessionAsync(root);
        }
        finally
        {
            string temporaryRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Emcgo.Tests"));
            string fullRoot = Path.GetFullPath(root);
            if (!fullRoot.StartsWith(temporaryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The test directory is outside its temporary root.");
            if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
        }
    }

    private static void GeometryCopiesAndComparesEdges()
    {
        double[] x = [0, 3, 8];
        double[] y = [1, 5, 9];
        var first = new GridGeometry(x, y);
        x[1] = 4;
        Check.Equal(3d, first.ColumnEdges[1], "Grid geometry copies its input edges");
        Check.True(first.Equals(new GridGeometry([0, 3, 8], [1, 5, 9])), "Grid geometry compares edge values");
        Check.Equal(first.GetHashCode(), new GridGeometry([0, 3, 8], [1, 5, 9]).GetHashCode(),
            "Equal grid geometry has a stable structural hash");
        var options = new GridSamplingOptions { DetectedGrid = first };
        Check.Equal(options, options with { DetectedGrid = new GridGeometry([0, 3, 8], [1, 5, 9]) },
            "Sampling option equality compares grid contents for the sampling cache");
    }

    private static void SamplesUnevenNativeCells()
    {
        var geometry = new GridGeometry([1, 4, 9, 15], [2, 6, 13]);
        var source = PaintCells(17, 15, geometry,
        [
            [220, 30, 40], [20, 210, 50], [30, 40, 220],
            [240, 190, 20], [30, 190, 210], [200, 30, 210]
        ]);
        var options = new GridSamplingOptions { TargetSize = 16, DetectedGrid = geometry, SampleRatio = 1 };
        var native = GridSampler.SampleNative(source, options);
        Check.Equal(3, native.Width, "Detected sampling uses the native column count");
        Check.Equal(2, native.Height, "Detected sampling uses the native row count");
        byte[] expected = [220, 30, 40, 255, 20, 210, 50, 255, 30, 40, 220, 255,
            240, 190, 20, 255, 30, 190, 210, 255, 200, 30, 210, 255];
        Check.True(expected.SequenceEqual(native.Pixels), "Uneven cell widths and heights preserve every RGBA color");
        Check.True(native.Pixels.SequenceEqual(GridSampler.SampleNative(source,
            options with { DetectedGrid = new GridGeometry([1, 4, 9, 15], [2, 6, 13]) }).Pixels),
            "Repeated sampling with equivalent detected geometry is deterministic");
    }

    private static void PreservesSmallNativeCellsOnCanvas()
    {
        var geometry = new GridGeometry([0, 3, 7], [0, 2, 5]);
        var source = PaintCells(7, 5, geometry,
        [
            [210, 20, 30], [20, 210, 30],
            [30, 20, 210], [210, 210, 30]
        ]);
        var output = GridSampler.Sample(source, new GridSamplingOptions
        {
            TargetSize = 16,
            DetectedGrid = geometry,
            SampleRatio = 1,
            FitMode = TextureFitMode.PreservePixels
        });
        Check.Equal(16, output.Width, "Small native art is placed on the requested output canvas");
        PixelIs(output, 7, 7, 210, 20, 30, "Native art is centered without enlargement");
        PixelIs(output, 8, 7, 20, 210, 30, "All native cells retain one-to-one color identity");
        Check.Equal(4, Enumerable.Range(0, 256).Count(i => output.Pixels[i * 4 + 3] != 0),
            "Native two-by-two art occupies exactly four canvas pixels");
    }

    private static void WeightsOutsideRectangularCoverage()
    {
        var source = new RgbaImage(2, 1, [200, 100, 50, 255, 200, 100, 50, 255]);
        var options = new GridSamplingOptions
        {
            DetectedGrid = new GridGeometry([-1, 3], [0, 1]),
            SampleRatio = 1,
            AlphaThreshold = .5
        };
        PixelIs(GridSampler.SampleNative(source, options), 0, 0, 200, 100, 50,
            "Rectangular cell counts out-of-image area as transparent coverage");
        Check.True(GridSampler.SampleNative(source, options with { AlphaThreshold = .501 }).Pixels.All(value => value == 0),
            "A rectangle below the coverage threshold becomes transparent");
        var outside = options with { DetectedGrid = new GridGeometry([5, 9], [-3, -1]) };
        Check.True(GridSampler.SampleNative(source, outside).Pixels.All(value => value == 0),
            "A detected cell completely outside the source stays transparent");
    }

    private static void KeepsDetectedTransparentCellsTransparent()
    {
        var geometry = new GridGeometry([0, 4, 8], [0, 4, 8]);
        var source = PaintCells(8, 8, geometry,
        [
            [250, 0, 250], [30, 200, 40],
            [30, 40, 200], [200, 200, 30]
        ]);
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
        {
            int offset = (y * source.Width + x) * 4;
            source.Pixels[offset] = 255;
            source.Pixels[offset + 1] = 1;
            source.Pixels[offset + 2] = 255;
            source.Pixels[offset + 3] = 0;
        }
        var native = GridSampler.SampleNative(source,
            new GridSamplingOptions { DetectedGrid = geometry, SampleRatio = 1 });
        Check.Equal((byte)0, native.Pixels[3], "Transparent detected cell remains transparent");
        Check.Equal((byte)0, native.Pixels[0], "Hidden RGB in a transparent cell is ignored");
        for (int i = 0; i < source.Pixels.Length; i += 4)
        {
            if (source.Pixels[i + 3] != 0) continue;
            source.Pixels[i] = 0;
            source.Pixels[i + 1] = 250;
            source.Pixels[i + 2] = 1;
        }
        Check.True(native.Pixels.SequenceEqual(GridSampler.SampleNative(source,
                new GridSamplingOptions { DetectedGrid = geometry, SampleRatio = 1 }).Pixels),
            "Changing only transparent hidden RGB cannot change detected-grid output");
    }

    private static void FitsLargeNativeGridWithoutBlending()
    {
        double[] x = Enumerable.Range(0, 25).Select(i => (double)i).ToArray();
        double[] y = Enumerable.Range(0, 13).Select(i => (double)i).ToArray();
        var geometry = new GridGeometry(x, y);
        byte[] pixels = new byte[24 * 12 * 4];
        for (int i = 0; i < 24 * 12; i++)
        {
            pixels[i * 4] = (byte)((i % 4) * 60);
            pixels[i * 4 + 1] = (byte)((i / 24 % 4) * 60);
            pixels[i * 4 + 2] = (byte)((i % 3) * 90);
            pixels[i * 4 + 3] = 255;
        }
        var source = new RgbaImage(24, 12, pixels);
        var output = GridSampler.Sample(source, new GridSamplingOptions
        {
            TargetSize = 16,
            DetectedGrid = geometry,
            SampleRatio = 1,
            FitMode = TextureFitMode.FitCanvas
        });
        Check.Equal(16, output.Width, "Fit mode honors output width");
        Check.Equal(16, output.Height, "Fit mode honors output height");
        var sourceColors = Enumerable.Range(0, 24 * 12).Select(i => BitConverter.ToUInt32(pixels, i * 4)).ToHashSet();
        bool colorsRetained = true;
        bool aspectRetained = true;
        for (int i = 0; i < output.Pixels.Length; i += 4)
        {
            int row = i / 4 / 16;
            bool inside = row is >= 4 and < 12;
            aspectRetained &= output.Pixels[i + 3] == (inside ? 255 : 0);
            if (inside) colorsRetained &= sourceColors.Contains(BitConverter.ToUInt32(output.Pixels, i));
        }
        Check.True(aspectRetained, "A 24 by 12 native grid fits to a centered 16 by 8 region");
        Check.True(colorsRetained, "Nearest fitting uses only original RGBA colors without interpolation");
    }

    private static void DownscalesByAreaMajority()
    {
        byte[] pixels = new byte[32 * 32 * 4];
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            int offset = (y * 32 + x) * 4;
            pixels[offset] = 220;
            pixels[offset + 3] = 255;
        }
        SetPixel(pixels, 32, 1, 1, [20, 40, 240, 255]);
        var majority = TextureCanvasFitter.Fit(new RgbaImage(32, 32, pixels), 16, TextureFitMode.FitCanvas);
        PixelIs(majority, 0, 0, 220, 0, 0, "Downscaling chooses the area-majority source color instead of a center sample");

        pixels = new byte[32 * 32 * 4];
        for (int i = 0; i < pixels.Length; i += 4) pixels[i + 3] = 0;
        SetPixel(pixels, 32, 0, 0, [255, 20, 30, 255]);
        var transparent = TextureCanvasFitter.Fit(new RgbaImage(32, 32, pixels), 16, TextureFitMode.FitCanvas);
        Check.Equal((byte)0, transparent.Pixels[3], "A transparent majority stays transparent");
        pixels[0] = 1; pixels[1] = 222; pixels[2] = 93;
        Check.True(transparent.Pixels.SequenceEqual(TextureCanvasFitter.Fit(
            new RgbaImage(32, 32, pixels), 16, TextureFitMode.FitCanvas).Pixels),
            "Hidden RGB in transparent downsample cells is ignored");

        pixels = new byte[32 * 32 * 4];
        SetPixel(pixels, 32, 0, 0, [20, 0, 0, 255]);
        SetPixel(pixels, 32, 1, 0, [10, 0, 0, 255]);
        var tied = TextureCanvasFitter.Fit(new RgbaImage(32, 32, pixels), 16, TextureFitMode.FitCanvas);
        PixelIs(tied, 0, 0, 10, 0, 0, "Equal-area color ties use a stable channel-order tie break");
    }

    private static void SetPixel(byte[] pixels, int width, int x, int y, byte[] color) =>
        color.CopyTo(pixels, (y * width + x) * 4);

    private static void RejectsInvalidGeometry()
    {
        Check.Throws<ArgumentException>(() => new GridGeometry([0, 1, 1], [0, 1]), "Duplicate grid edges are invalid");
        Check.Throws<ArgumentException>(() => new GridGeometry([0, double.NaN], [0, 1]), "Non-finite grid edges are invalid");
        Check.Throws<ArgumentException>(() => new GridGeometry([0, 16385], [0, 1]), "Out-of-range grid edges are invalid");
        Check.Throws<ArgumentException>(() => new GridGeometry([0], [0, 1]), "An axis must contain at least one cell");
        var source = new RgbaImage(1, 1, [200, 100, 50, 255]);
        var options = new GridSamplingOptions { DetectedGrid = new GridGeometry([0, 1], [0, 1]) };
        Check.Throws<OperationCanceledException>(() => GridSampler.Sample(source, options, new CancellationToken(true)),
            "Detected sampling honors cancellation");
    }

    private static async Task RoundTripsDetectedGridAsync(string root)
    {
        var grid = new GridGeometry([2.25, 8.5, 17], [1, 9.75, 19]);
        var options = new GridSamplingOptions
        {
            TargetSize = 16,
            X = 0,
            Y = 0,
            Side = 19,
            DetectedGrid = grid,
            FitMode = TextureFitMode.FitCanvas
        };
        var source = PaintCells(19, 19, grid, [[200, 30, 40], [30, 200, 40], [30, 40, 200], [200, 200, 30]]);
        var path = Path.Combine(root, "adaptive.png");
        await TextureExportService.SaveBundleAsync(path, BitmapService.EncodePng(source),
            GridSampler.Sample(source, options), new TextureSession { Grid = options });
        var loaded = await TextureExportService.LoadBundleAsync(Path.ChangeExtension(path, ".texture.json"));
        Check.Equal(2, loaded.Session.Version, "New bundles use session version two");
        Check.True(grid.Equals(loaded.Session.Grid.DetectedGrid), "Detected grid edges round trip structurally");
        Check.Equal(TextureFitMode.FitCanvas, loaded.Session.Grid.FitMode, "Canvas fit mode round trips");
        Check.True(GridSampler.Sample(source, options).Pixels.SequenceEqual(
                GridSampler.Sample(BitmapService.Decode(loaded.Source), loaded.Session.Grid).Pixels),
            "Reloaded detected-grid parameters reproduce every exported pixel");
        var invalidVersionPath = Path.Combine(root, "legacy-with-detection.texture.json");
        await File.WriteAllTextAsync(invalidVersionPath, JsonSerializer.Serialize(loaded.Session with { Version = 1 }));
        await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(invalidVersionPath),
            "Version one sessions cannot silently contain detected-grid data");
    }

    private static async Task LoadsVersionOneUniformSessionAsync(string root)
    {
        string sourceName = "legacy.png";
        await File.WriteAllBytesAsync(Path.Combine(root, sourceName), BitmapService.EncodePng(new RgbaImage(2, 2,
            [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255])));
        string path = Path.Combine(root, "legacy.texture.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
        {
            Version = 1,
            SourceFile = sourceName,
            Grid = new { TargetSize = 16, X = 0, Y = 0, Side = 2, SampleRatio = 0.6, AlphaThreshold = 0.5 }
        }));
        var loaded = await TextureExportService.LoadBundleAsync(path);
        Check.Equal(1, loaded.Session.Version, "Version one uniform sessions remain supported");
        Check.True(loaded.Session.Grid.DetectedGrid is null, "Version one session restores the uniform grid path");
    }

    private static RgbaImage PaintCells(int width, int height, GridGeometry geometry, byte[][] colors)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int row = 0; row < geometry.Rows; row++)
        for (int column = 0; column < geometry.Columns; column++)
        {
            byte[] color = colors[row * geometry.Columns + column];
            int left = (int)Math.Ceiling(geometry.ColumnEdges[column]);
            int right = (int)Math.Floor(geometry.ColumnEdges[column + 1]);
            int top = (int)Math.Ceiling(geometry.RowEdges[row]);
            int bottom = (int)Math.Floor(geometry.RowEdges[row + 1]);
            for (int y = Math.Max(0, top); y < Math.Min(height, bottom); y++)
            for (int x = Math.Max(0, left); x < Math.Min(width, right); x++)
            {
                int offset = (y * width + x) * 4;
                color.CopyTo(pixels, offset);
                pixels[offset + 3] = 255;
            }
        }
        return new RgbaImage(width, height, pixels);
    }

    private static void PixelIs(RgbaImage image, int x, int y, byte r, byte g, byte b, string message)
    {
        int offset = (y * image.Width + x) * 4;
        Check.Equal(r, image.Pixels[offset], message);
        Check.Equal(g, image.Pixels[offset + 1], message);
        Check.Equal(b, image.Pixels[offset + 2], message);
        Check.Equal((byte)255, image.Pixels[offset + 3], message);
    }
}
