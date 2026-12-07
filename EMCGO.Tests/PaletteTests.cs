using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Emcgo.Imaging;

namespace Emcgo.Tests;

internal static class PaletteTests
{
    public static void Run()
    {
        MaterialClustersStayDistinct();
        foreach (var size in new[] { 16, 32 })
        {
            var budget = size == 16 ? 16 : 24;
            var source = MakeGradient(size);
            var original = (byte[])source.Pixels.Clone();
            Check.True(PaletteReducer.CountColors(source) > budget, "Gradient exercises actual palette reduction.");
            var result = PaletteReducer.Reduce(source, budget);
            Check.Equal(size, result.Width, "Palette reduction preserves texture width.");
            Check.Equal(size, result.Height, "Palette reduction preserves texture height.");
            Check.True(PaletteReducer.CountColors(result) <= budget, "Output fits the opaque color budget.");
            Check.True(PaletteReducer.CountColors(result) > 1, "Palette reduction preserves color variation.");
            Check.True(source.Pixels.SequenceEqual(original), "Palette reduction never mutates its source.");
            Check.True(Alpha(source).SequenceEqual(Alpha(result)), "Every alpha byte, including partial alpha, is preserved.");
            Check.True(result.Pixels.SequenceEqual(PaletteReducer.Reduce(source, budget).Pixels), "Palette reduction is deterministic.");
            Check.True(PaletteReducer.Reduce(source, 0).Pixels.SequenceEqual(original), "Disabled reduction is byte-for-byte lossless.");

            var changedHidden = new RgbaImage(size, size, (byte[])source.Pixels.Clone());
            for (var offset = 0; offset < changedHidden.Pixels.Length; offset += 4)
            {
                if (changedHidden.Pixels[offset + 3] != 0) continue;
                changedHidden.Pixels[offset] = (byte)(offset % 256);
                changedHidden.Pixels[offset + 1] = 255;
                changedHidden.Pixels[offset + 2] = 127;
            }
            var hiddenResult = PaletteReducer.Reduce(changedHidden, budget);
            Check.True(VisiblePixels(result).SequenceEqual(VisiblePixels(hiddenResult)), "Hidden transparent RGB cannot affect any visible output color.");
            Check.True(Alpha(result).SequenceEqual(Alpha(hiddenResult)), "Hidden transparent RGB cannot affect the silhouette.");
        }

        var fewColors = new RgbaImage(16, 16, new byte[16 * 16 * 4]);
        for (var offset = 4; offset < fewColors.Pixels.Length; offset += 4)
        {
            var green = offset % 8 == 0;
            fewColors.Pixels[offset] = green ? (byte)36 : (byte)242;
            fewColors.Pixels[offset + 1] = green ? (byte)119 : (byte)189;
            fewColors.Pixels[offset + 2] = green ? (byte)42 : (byte)25;
            fewColors.Pixels[offset + 3] = 255;
        }
        fewColors.Pixels[0] = 255;
        Check.Equal(2, PaletteReducer.CountColors(fewColors), "Transparency does not consume a palette entry.");
        Check.True(fewColors.Pixels.SequenceEqual(PaletteReducer.Reduce(fewColors, 16).Pixels), "Existing small palettes are preserved exactly, including hidden bytes.");
        var empty = new RgbaImage(16, 16, new byte[16 * 16 * 4]);
        Check.Equal(0, PaletteReducer.CountColors(PaletteReducer.Reduce(empty, 16)), "A fully transparent image remains transparent.");
        foreach (var budget in new[] { -1, 1, 257 })
            Check.Throws<ArgumentOutOfRangeException>(() => PaletteReducer.Reduce(fewColors, budget), "Invalid palette budgets are rejected.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Check.Throws<OperationCanceledException>(() => PaletteReducer.Reduce(MakeGradient(32), 24, cancellation.Token), "Cancelled palette processing stops before work.");
    }

    private static void MaterialClustersStayDistinct()
    {
        byte[][] materials = [[70, 30, 9], [238, 127, 14], [250, 226, 75], [73, 122, 25]];
        var pixels = new byte[16 * 16 * 4];
        var sourceColors = new HashSet<int>();
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var material = materials[(y / 8) * 2 + x / 8];
                var offset = (y * 16 + x) * 4;
                pixels[offset] = (byte)(material[0] + (x * 7 + y * 3) % 9 - 4);
                pixels[offset + 1] = (byte)(material[1] + (x * 2 + y * 5) % 9 - 4);
                pixels[offset + 2] = (byte)(material[2] + (x * 4 + y * 7) % 9 - 4);
                pixels[offset + 3] = 255;
                sourceColors.Add((pixels[offset] << 16) | (pixels[offset + 1] << 8) | pixels[offset + 2]);
            }
        }

        var result = PaletteReducer.Reduce(new RgbaImage(16, 16, pixels), 4);
        var representatives = new HashSet<int>();
        for (var block = 0; block < 4; block++)
        {
            var colors = new HashSet<int>();
            for (var y = block / 2 * 8; y < block / 2 * 8 + 8; y++)
            {
                for (var x = block % 2 * 8; x < block % 2 * 8 + 8; x++)
                {
                    var offset = (y * 16 + x) * 4;
                    colors.Add((result.Pixels[offset] << 16) | (result.Pixels[offset + 1] << 8) | result.Pixels[offset + 2]);
                }
            }
            Check.Equal(1, colors.Count, "A noisy material block consolidates to one shared color.");
            var color = colors.Single();
            representatives.Add(color);
            var original = materials[block];
            Check.True(Math.Abs((color >> 16) - original[0]) <= 12
                && Math.Abs(((color >> 8) & 255) - original[1]) <= 12
                && Math.Abs((color & 255) - original[2]) <= 12,
                "Brown outline, orange body, yellow highlight, and green leaf retain their respective colors.");
        }
        Check.Equal(4, representatives.Count, "The palette preserves four distinct material and shading groups.");
        Check.True(representatives.IsSubsetOf(sourceColors), "Every output representative is an actual source color.");
    }

    public static int GeneratePreview(string screenshot32Path, string screenshot16Path, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        // These fixtures reconstruct the displayed result, not the original generated image.
        var before32 = ReconstructScreenshot(screenshot32Path, 2126, 322, 384, 32);
        var before16 = ReconstructScreenshot(screenshot16Path, 2114, 318, 384, 16);
        var after32 = PaletteReducer.Reduce(before32, 24);
        var after16 = PaletteReducer.Reduce(before16, 16);
        foreach (var pair in new[] { (before32, after32), (before16, after16) })
        {
            var prefix = $"mango-{pair.Item1.Width}-screenshot-reconstructed";
            File.WriteAllBytes(Path.Combine(outputDirectory, prefix + "-before.png"), BitmapService.EncodePng(pair.Item1));
            File.WriteAllBytes(Path.Combine(outputDirectory, prefix + "-after.png"), BitmapService.EncodePng(pair.Item2));
            Console.WriteLine($"Screenshot reconstruction {pair.Item1.Width}px: {PaletteReducer.CountColors(pair.Item1)} -> {PaletteReducer.CountColors(pair.Item2)} opaque colors; alpha unchanged: {Alpha(pair.Item1).SequenceEqual(Alpha(pair.Item2))}.");
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(visual, EdgeMode.Aliased);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 880, 1080));
            DrawText(drawing, "Local palette processing", 24, 22, 24, Brushes.Black);
            DrawText(drawing, "Reconstructed from the supplied screenshots. No new image generation.", 24, 56, 15, Brushes.DimGray);
            DrawPair(drawing, before32, after32, 102);
            DrawPair(drawing, before16, after16, 568);
            DrawText(drawing, "The transparency mask and silhouette are unchanged; only colors are consolidated.", 24, 1024, 15, Brushes.DimGray);
            DrawText(drawing, "This is a local comparison, not a verification of the original source or a new model result.", 24, 1048, 14, Brushes.DimGray);
        }
        var rendered = new RenderTargetBitmap(880, 1080, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        var path = Path.GetFullPath(Path.Combine(outputDirectory, "mango-palette-comparison.png"));
        using (var output = File.Create(path)) encoder.Save(output);
        Console.WriteLine(path);
        return 0;
    }

    private static RgbaImage MakeGradient(int size)
    {
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = (y * size + x) * 4;
                pixels[offset] = (byte)(40 + 180 * x / (size - 1));
                pixels[offset + 1] = (byte)(30 + 190 * y / (size - 1));
                pixels[offset + 2] = (byte)(15 + (x * 13 + y * 17) % 130);
                pixels[offset + 3] = x == 0 || y == 0 || x == size - 1 || y == size - 1 ? (byte)0 : (byte)255;
            }
        }
        pixels[(size + 1) * 4 + 3] = 128;
        return new RgbaImage(size, size, pixels);
    }

    private static RgbaImage ReconstructScreenshot(string path, int left, int top, int side, int size)
    {
        var source = BitmapService.Decode(File.ReadAllBytes(path));
        if (left + side > source.Width || top + side > source.Height)
            throw new InvalidDataException("The screenshot is smaller than the supplied result-preview bounds.");
        var pixels = new byte[size * size * 4];
        var step = side / size;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var sourceOffset = ((top + y * step + step / 2) * source.Width + left + x * step + step / 2) * 4;
                var r = source.Pixels[sourceOffset];
                var g = source.Pixels[sourceOffset + 1];
                var b = source.Pixels[sourceOffset + 2];
                var maximum = Math.Max(r, Math.Max(g, b));
                var minimum = Math.Min(r, Math.Min(g, b));
                if (maximum - minimum <= 20 && minimum >= 180) continue;
                var destinationOffset = (y * size + x) * 4;
                pixels[destinationOffset] = r;
                pixels[destinationOffset + 1] = g;
                pixels[destinationOffset + 2] = b;
                pixels[destinationOffset + 3] = 255;
            }
        }
        return new RgbaImage(size, size, pixels);
    }

    private static IEnumerable<byte> Alpha(RgbaImage image)
    {
        for (var offset = 3; offset < image.Pixels.Length; offset += 4) yield return image.Pixels[offset];
    }

    private static IEnumerable<byte> VisiblePixels(RgbaImage image)
    {
        for (var offset = 0; offset < image.Pixels.Length; offset += 4)
            if (image.Pixels[offset + 3] != 0)
                for (var channel = 0; channel < 4; channel++) yield return image.Pixels[offset + channel];
    }

    private static void DrawPair(DrawingContext drawing, RgbaImage before, RgbaImage after, int top)
    {
        DrawText(drawing, $"{before.Width} x {before.Height} | Before: {PaletteReducer.CountColors(before)} colors", 24, top, 18, Brushes.Black);
        DrawText(drawing, $"After: {PaletteReducer.CountColors(after)} colors", 464, top, 18, Brushes.Black);
        DrawTexture(drawing, before, 24, top + 34);
        DrawTexture(drawing, after, 464, top + 34);
    }

    private static void DrawTexture(DrawingContext drawing, RgbaImage image, int left, int top)
    {
        var light = new SolidColorBrush(Color.FromRgb(238, 241, 244));
        var dark = new SolidColorBrush(Color.FromRgb(210, 217, 224));
        for (var y = 0; y < 32; y++)
            for (var x = 0; x < 32; x++)
                drawing.DrawRectangle((x + y) % 2 == 0 ? light : dark, null, new Rect(left + x * 12, top + y * 12, 12, 12));
        var scale = 384 / image.Width;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var offset = (y * image.Width + x) * 4;
                if (image.Pixels[offset + 3] == 0) continue;
                var brush = new SolidColorBrush(Color.FromArgb(image.Pixels[offset + 3],
                    image.Pixels[offset], image.Pixels[offset + 1], image.Pixels[offset + 2]));
                drawing.DrawRectangle(brush, null, new Rect(left + x * scale, top + y * scale, scale, scale));
            }
        }
    }

    private static void DrawText(DrawingContext drawing, string text, double left, double top, double size, Brush brush)
        => drawing.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, 1), new Point(left, top));
}
