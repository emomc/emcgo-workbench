using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Emcgo.Imaging;

public static class PaletteReducer
{
    public static int CountColors(RgbaImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return VisibleColors(image).Count;
    }

    public static RgbaImage Reduce(RgbaImage image, int maxColors, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (maxColors != 0 && maxColors is < 2 or > 256)
            throw new ArgumentOutOfRangeException(nameof(maxColors), "Use zero to disable the palette, or 2 to 256 colors.");
        token.ThrowIfCancellationRequested();
        if (maxColors == 0) return image;

        var colors = VisibleColors(image);
        if (colors.Count <= maxColors) return image;
        if ((long)image.Width * image.Height > 4096)
            throw new ArgumentException("Palette reduction expects a sampled texture with at most 4096 pixels.", nameof(image));

        // WIC computes the shared palette from visible pixels only. Keeping their
        // frequency, without a checkerboard or transparent RGB, preserves shading.
        var opaqueCount = 0;
        for (var i = 3; i < image.Pixels.Length; i += 4)
            if (image.Pixels[i] != 0) opaqueCount++;
        var rgb = new byte[opaqueCount * 3];
        for (int i = 0, target = 0; i < image.Pixels.Length; i += 4)
        {
            if (image.Pixels[i + 3] == 0) continue;
            Array.Copy(image.Pixels, i, rgb, target, 3);
            target += 3;
        }
        var bitmap = BitmapSource.Create(opaqueCount, 1, 96, 96, PixelFormats.Rgb24, null, rgb, rgb.Length);
        bitmap.Freeze();
        var palette = new BitmapPalette(bitmap, maxColors).Colors;
        token.ThrowIfCancellationRequested();

        // Snap palette entries to real source colors so the reduction cannot
        // introduce washed-out intermediate RGB values. Ties use numeric RGB order.
        var sourceColors = colors.Order().ToArray();
        var representatives = palette.Select(color => Nearest(Key(color.R, color.G, color.B), sourceColors))
            .Distinct().Order().ToArray();
        // WIC entries may collapse onto the same source RGB. Reuse those slots
        // for the worst represented source colors instead of losing shade steps.
        var frequencies = new Dictionary<int, int>();
        for (var i = 0; i < image.Pixels.Length; i += 4)
        {
            if (image.Pixels[i + 3] == 0) continue;
            var key = Key(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
            frequencies[key] = frequencies.GetValueOrDefault(key) + 1;
        }
        while (representatives.Length < maxColors)
        {
            token.ThrowIfCancellationRequested();
            var missing = sourceColors.MaxBy(color => (long)Distance(color, Nearest(color, representatives)) * frequencies[color]);
            representatives = [.. representatives, missing];
            Array.Sort(representatives);
        }
        representatives = Refine(representatives, sourceColors, frequencies, token);
        var mapping = sourceColors.ToDictionary(color => color, color => Nearest(color, representatives));
        var pixels = (byte[])image.Pixels.Clone();
        for (var i = 0; i < pixels.Length; i += 4)
        {
            token.ThrowIfCancellationRequested();
            if (pixels[i + 3] == 0)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
                continue;
            }
            var color = mapping[Key(pixels[i], pixels[i + 1], pixels[i + 2])];
            pixels[i] = (byte)(color >> 16);
            pixels[i + 1] = (byte)(color >> 8);
            pixels[i + 2] = (byte)color;
        }
        return new RgbaImage(image.Width, image.Height, pixels);
    }

    private static int[] Refine(int[] palette, int[] colors, Dictionary<int, int> frequencies, CancellationToken token)
    {
        // Refine WIC's seeds against the actual texture. Each cluster keeps a real
        // source color nearest its weighted center, without creating new RGB values.
        for (var iteration = 0; iteration < 12; iteration++)
        {
            token.ThrowIfCancellationRequested();
            var refined = new List<int>();
            foreach (var group in colors.GroupBy(color => Nearest(color, palette)))
            {
                var weight = group.Sum(color => frequencies[color]);
                var r = group.Sum(color => (double)(color >> 16) * frequencies[color]) / weight;
                var g = group.Sum(color => (double)((color >> 8) & 255) * frequencies[color]) / weight;
                var b = group.Sum(color => (double)(color & 255) * frequencies[color]) / weight;
                var representative = group.MinBy(color =>
                    Math.Pow((color >> 16) - r, 2) + Math.Pow(((color >> 8) & 255) - g, 2) + Math.Pow((color & 255) - b, 2));
                refined.Add(representative);
            }
            var next = refined.Order().ToArray();
            if (palette.SequenceEqual(next)) break;
            palette = next;
        }
        return palette;
    }

    private static HashSet<int> VisibleColors(RgbaImage image)
    {
        var colors = new HashSet<int>();
        for (var i = 0; i < image.Pixels.Length; i += 4)
            if (image.Pixels[i + 3] != 0) colors.Add(Key(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]));
        return colors;
    }

    private static int Nearest(int color, int[] palette)
    {
        var best = palette[0];
        var bestDistance = int.MaxValue;
        foreach (var entry in palette)
        {
            var distance = Distance(color, entry);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = entry;
        }
        return best;
    }

    private static int Distance(int color, int entry)
    {
        var r = (color >> 16) - (entry >> 16);
        var g = ((color >> 8) & 255) - ((entry >> 8) & 255);
        var b = (color & 255) - (entry & 255);
        return r * r + g * g + b * b;
    }

    private static int Key(byte r, byte g, byte b) => (r << 16) | (g << 8) | b;
}
