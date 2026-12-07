using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Emcgo.Imaging;
using SkiaSharp;

namespace Emcgo.Tests;

internal static class ImagingTests
{
    public static void Run()
    {
        RestoresLogicalPixels(16);
        RestoresLogicalPixels(32);
        ExcludesGridLinesAndIsolatedNoise();
        HonorsRoiTranslationAndScale();
        WeightsFractionalCoverageAndOutsideArea();
        IgnoresHiddenTransparentColors();
        UsesAlphaWeightedMedianAndRealColors();
        ResolvesTiesDeterministically();
        HandlesTranslucentThresholds();
        ValidatesOptionsAndCancellation();
        PreservesStraightAlphaThroughPng();
        ConvertsPremultipliedInput();
        DecodesWebPWithoutSystemCodec();
        RejectsOversizedImages();
    }

    private static void RestoresLogicalPixels(int size)
    {
        RgbaImage logical = CreateLogicalImage(size);
        RgbaImage source = Enlarge(logical, 1024 / size);
        Stopwatch stopwatch = Stopwatch.StartNew();
        RgbaImage result = GridSampler.Sample(source, new GridSamplingOptions { TargetSize = size });
        stopwatch.Stop();
        Console.WriteLine($"Imaging sample 1024 -> {size}: {stopwatch.ElapsedMilliseconds} ms");
        EqualPixels(logical, result, $"{size}-pixel image is recovered exactly from 1024 pixels");
    }

    private static void ExcludesGridLinesAndIsolatedNoise()
    {
        RgbaImage logical = CreateLogicalImage(16);
        RgbaImage source = Enlarge(logical, 64);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                if (x % 64 < 3 || y % 64 < 3)
                {
                    SetPixel(source, x, y, 0, 0, 0, 255);
                }
            }
        }

        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                SetPixel(source, x * 64 + 32, y * 64 + 32, 255, 0, 255, 255);
            }
        }

        EqualPixels(logical, GridSampler.Sample(source, new GridSamplingOptions()),
            "Central sampling excludes grid lines and isolated color noise");
    }

    private static void HonorsRoiTranslationAndScale()
    {
        RgbaImage logical = CreateLogicalImage(16);
        RgbaImage source = Enlarge(logical, 7, 11, 9);
        GridSamplingOptions options = new() { X = 11, Y = 9, Side = 112 };
        EqualPixels(logical, GridSampler.Sample(source, options), "Translated and scaled ROI restores the logical image");
        EqualPixels(logical, GridSampler.Sample(source, options with { X = 11.25, Y = 8.75 }),
            "Fractional ROI adjustments keep sampling inside each uniform cell");
    }

    private static void WeightsFractionalCoverageAndOutsideArea()
    {
        RgbaImage source = new(2, 1, [200, 100, 50, 255, 0, 0, 0, 0]);
        GridSamplingOptions options = new() { Side = 16, X = 0.25, SampleRatio = 1, AlphaThreshold = 0.75 };
        PixelEquals(GridSampler.Sample(source, options), 0, 0, 200, 100, 50, 255,
            "A fractional source-pixel overlap meets the exact coverage threshold");
        PixelEquals(GridSampler.Sample(source, options with { AlphaThreshold = 0.751 }), 0, 0, 0, 0, 0, 0,
            "A fractional source-pixel overlap below threshold is transparent");
        PixelEquals(GridSampler.Sample(source, options with { X = -0.25 }), 0, 0, 200, 100, 50, 255,
            "Out-of-image area contributes transparent coverage");
        PixelEquals(GridSampler.Sample(source, options with { X = -0.5 }), 0, 0, 0, 0, 0, 0,
            "Outside coverage is included in the denominator");
        RgbaImage outside = GridSampler.Sample(source, options with { X = 10000, Y = -10000 });
        Check.True(outside.Pixels.All(value => value == 0), "A fully outside ROI returns a transparent image");
    }

    private static void IgnoresHiddenTransparentColors()
    {
        RgbaImage blackHidden = NewImage(32, 32);
        SetPixel(blackHidden, 0, 0, 216, 96, 48, 255);
        SetPixel(blackHidden, 1, 0, 216, 96, 48, 255);
        SetPixel(blackHidden, 0, 1, 216, 96, 48, 255);
        RgbaImage whiteHidden = new(32, 32, (byte[])blackHidden.Pixels.Clone());
        for (int offset = 0; offset < whiteHidden.Pixels.Length; offset += 4)
        {
            if (whiteHidden.Pixels[offset + 3] == 0)
            {
                whiteHidden.Pixels[offset] = 255;
                whiteHidden.Pixels[offset + 1] = 255;
                whiteHidden.Pixels[offset + 2] = 255;
            }
        }

        GridSamplingOptions options = new() { Side = 32, SampleRatio = 1 };
        RgbaImage blackResult = GridSampler.Sample(blackHidden, options);
        EqualPixels(blackResult, GridSampler.Sample(whiteHidden, options), "Invisible RGB never affects the result");
        PixelEquals(blackResult, 0, 0, 216, 96, 48, 255, "Transparent black does not darken an opaque edge");
    }

    private static void UsesAlphaWeightedMedianAndRealColors()
    {
        RgbaImage source = NewImage(32, 32);
        SetPixel(source, 0, 0, 80, 80, 80, 128);
        SetPixel(source, 1, 0, 80, 80, 80, 128);
        SetPixel(source, 0, 1, 87, 87, 87, 255);
        SetPixel(source, 1, 1, 87, 87, 87, 255);
        GridSamplingOptions options = new() { Side = 32, SampleRatio = 1 };
        PixelEquals(GridSampler.Sample(source, options), 0, 0, 87, 87, 87, 255,
            "Median weights account for alpha within the winning color bucket");

        SetPixel(source, 0, 0, 80, 87, 80, 255);
        SetPixel(source, 1, 0, 87, 80, 80, 255);
        SetPixel(source, 0, 1, 80, 80, 87, 255);
        SetPixel(source, 1, 1, 80, 87, 80, 255);
        PixelEquals(GridSampler.Sample(source, options), 0, 0, 80, 87, 80, 255,
            "A nonexistent median color is replaced by a deterministic real sample");
    }

    private static void ResolvesTiesDeterministically()
    {
        RgbaImage source = NewImage(32, 32);
        SetPixel(source, 0, 0, 240, 0, 0, 255);
        SetPixel(source, 1, 0, 0, 0, 240, 255);
        SetPixel(source, 0, 1, 240, 0, 0, 255);
        SetPixel(source, 1, 1, 0, 0, 240, 255);
        GridSamplingOptions options = new() { Side = 32, SampleRatio = 1 };
        RgbaImage first = GridSampler.Sample(source, options);
        PixelEquals(first, 0, 0, 0, 0, 240, 255, "Equal weight and equal distance use the lower bucket key");
        EqualPixels(first, GridSampler.Sample(source, options), "Repeated sampling has deterministic output");

        source = NewImage(64, 64);
        foreach ((int x, int y) in new[] { (0, 0), (3, 0), (0, 3), (3, 3) })
        {
            SetPixel(source, x, y, 0, 0, 240, 255);
        }

        foreach ((int x, int y) in new[] { (1, 1), (2, 1), (1, 2), (2, 2) })
        {
            SetPixel(source, x, y, 240, 0, 0, 255);
        }

        PixelEquals(GridSampler.Sample(source, options with { Side = 64 }), 0, 0, 240, 0, 0, 255,
            "Equal color weights prefer the group closer to the cell center");
    }

    private static void HandlesTranslucentThresholds()
    {
        RgbaImage source = new(1, 1, [200, 100, 50, 64]);
        GridSamplingOptions options = new() { Side = 16, SampleRatio = 1, AlphaThreshold = 0.2 };
        PixelEquals(GridSampler.Sample(source, options), 0, 0, 200, 100, 50, 255,
            "A low threshold supports a cell with only translucent samples");
        PixelEquals(GridSampler.Sample(source, options with { AlphaThreshold = 0.5 }), 0, 0, 0, 0, 0, 0,
            "Default coverage rejects low-alpha cells");
        PixelEquals(GridSampler.Sample(NewImage(1, 1), options with { AlphaThreshold = 0 }), 0, 0, 0, 0, 0, 0,
            "A zero threshold never promotes an entirely transparent cell");
    }

    private static void ValidatesOptionsAndCancellation()
    {
        RgbaImage source = NewImage(16, 16);
        GridSamplingOptions valid = new() { Side = 16 };
        foreach (GridSamplingOptions invalid in new[]
        {
            valid with { TargetSize = 24 }, valid with { Side = 0 }, valid with { Side = double.PositiveInfinity },
            valid with { X = double.NaN }, valid with { Y = double.NegativeInfinity },
            valid with { SampleRatio = 0 }, valid with { SampleRatio = 1.1 },
            valid with { AlphaThreshold = -0.1 }, valid with { AlphaThreshold = double.NaN },
        })
        {
            Check.Throws<ArgumentOutOfRangeException>(() => GridSampler.Sample(source, invalid), "Invalid sampling options are rejected");
        }

        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Check.Throws<OperationCanceledException>(() => GridSampler.Sample(source, valid, cancellation.Token),
            "Sampling observes a cancelled token");
    }

    private static void PreservesStraightAlphaThroughPng()
    {
        RgbaImage source = new(2, 1, [200, 100, 50, 128, 20, 40, 80, 255]);
        BitmapSource bitmap = BitmapService.ToBitmap(source);
        Check.True(bitmap.IsFrozen, "Display bitmap is frozen for cross-thread access");
        Check.Equal(PixelFormats.Bgra32, bitmap.Format, "Display bitmap uses straight-alpha BGRA");
        byte[] bgra = new byte[8];
        bitmap.CopyPixels(bgra, 8, 0);
        Check.True(bgra.SequenceEqual(new byte[] { 50, 100, 200, 128, 80, 40, 20, 255 }),
            "Display conversion swaps channels without premultiplication");
        EqualPixels(source, BitmapService.Decode(BitmapService.EncodePng(source)), "PNG round trip preserves straight RGBA");
    }

    private static void ConvertsPremultipliedInput()
    {
        BitmapSource premultiplied = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null,
            new byte[] { 25, 50, 100, 128 }, 4);
        RgbaImage decoded = BitmapService.Decode(EncodeWpfPng(premultiplied));
        Check.True(Math.Abs(decoded.Pixels[0] - 199) <= 2 && Math.Abs(decoded.Pixels[1] - 100) <= 2 &&
            Math.Abs(decoded.Pixels[2] - 50) <= 2, "Premultiplied input becomes straight color without a dark fringe");
        Check.Equal((byte)128, decoded.Pixels[3], "Premultiplied input retains alpha");
    }

    private static void RejectsOversizedImages()
    {
        Check.Throws<ArgumentOutOfRangeException>(() => new RgbaImage(8192, 8192, []), "RGBA pixel count is bounded before buffer use");
        Check.Throws<ArgumentException>(() => new RgbaImage(2, 2, new byte[4]), "RGBA buffer length must match the dimensions");
        Check.Throws<InvalidDataException>(() => BitmapService.Decode([]), "An empty encoded image is rejected");
        Check.Throws<InvalidDataException>(() => BitmapService.Decode(new byte[BitmapService.MaximumEncodedByteCount + 1]),
            "Encoded image bytes are bounded before decoding");
        int width = RgbaImage.MaximumDimension + 1;
        BitmapSource oversized = BitmapSource.Create(width, 1, 96, 96, PixelFormats.Bgra32, null, new byte[width * 4], width * 4);
        Check.Throws<InvalidDataException>(() => BitmapService.Decode(EncodeWpfPng(oversized)),
            "Decoded image dimensions are bounded before pixel allocation");
        using SKBitmap webpBitmap = new(new SKImageInfo(width, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using SKImage webpImage = SKImage.FromBitmap(webpBitmap);
        using SKData webp = webpImage.Encode(SKEncodedImageFormat.Webp, 100);
        Check.Throws<InvalidDataException>(() => BitmapService.Decode(webp.ToArray()),
            "WebP dimensions are bounded before decoding pixels");
    }

    private static void DecodesWebPWithoutSystemCodec()
    {
        RgbaImage source = NewImage(32, 32);
        for (int y = 0; y < 24; y++)
        {
            for (int x = 0; x < 24; x++)
            {
                SetPixel(source, x, y, 192, 96, 48, 128);
            }
        }

        using SKBitmap bitmap = new(new SKImageInfo(32, 32, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Marshal.Copy(source.Pixels, 0, bitmap.GetPixels(), source.Pixels.Length);
        using SKImage image = SKImage.FromBitmap(bitmap);
        foreach (int quality in new[] { 85, 100 })
        {
            using SKData encoded = image.Encode(SKEncodedImageFormat.Webp, quality);
            RgbaImage decoded = BitmapService.Decode(encoded.ToArray());
            Check.Equal(32, decoded.Width, "WebP width is decoded without a system codec");
            Check.Equal(32, decoded.Height, "WebP height is decoded without a system codec");
            int center = (12 * 32 + 12) * 4;
            Check.True(Math.Abs(decoded.Pixels[center] - 192) <= 10 &&
                Math.Abs(decoded.Pixels[center + 1] - 96) <= 10 &&
                Math.Abs(decoded.Pixels[center + 2] - 48) <= 10,
                "WebP color is straight alpha, allowing for lossy compression");
            Check.Equal((byte)128, decoded.Pixels[center + 3], "WebP retains partial alpha");
            Check.Equal((byte)0, decoded.Pixels[(31 * 32 + 31) * 4 + 3], "WebP retains full transparency");
        }
    }

    private static byte[] EncodeWpfPng(BitmapSource bitmap)
    {
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static RgbaImage CreateLogicalImage(int size)
    {
        RgbaImage image = NewImage(size, size);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if ((x + y) % 7 != 0)
                {
                    SetPixel(image, x, y, (byte)(32 + x * 5), (byte)(48 + y * 5), (byte)(40 + (x + y) * 3), 255);
                }
            }
        }

        return image;
    }

    private static RgbaImage Enlarge(RgbaImage source, int scale, int offsetX = 0, int offsetY = 0)
    {
        RgbaImage result = NewImage(source.Width * scale + offsetX * 2, source.Height * scale + offsetY * 2);
        for (int y = 0; y < source.Height * scale; y++)
        {
            for (int x = 0; x < source.Width * scale; x++)
            {
                Buffer.BlockCopy(source.Pixels, ((y / scale) * source.Width + x / scale) * 4,
                    result.Pixels, ((y + offsetY) * result.Width + x + offsetX) * 4, 4);
            }
        }

        return result;
    }

    private static RgbaImage NewImage(int width, int height) => new(width, height, new byte[width * height * 4]);

    private static void SetPixel(RgbaImage image, int x, int y, byte red, byte green, byte blue, byte alpha)
    {
        int offset = (y * image.Width + x) * 4;
        image.Pixels[offset] = red;
        image.Pixels[offset + 1] = green;
        image.Pixels[offset + 2] = blue;
        image.Pixels[offset + 3] = alpha;
    }

    private static void EqualPixels(RgbaImage expected, RgbaImage actual, string message)
    {
        Check.Equal(expected.Width, actual.Width, message + " (width)");
        Check.Equal(expected.Height, actual.Height, message + " (height)");
        Check.True(expected.Pixels.SequenceEqual(actual.Pixels), message + " (RGBA)");
    }

    private static void PixelEquals(RgbaImage image, int x, int y, byte red, byte green, byte blue, byte alpha, string message)
    {
        int offset = (y * image.Width + x) * 4;
        Check.True(image.Pixels.AsSpan(offset, 4).SequenceEqual(new byte[] { red, green, blue, alpha }), message);
    }
}
