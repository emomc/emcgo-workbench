using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Emcgo.Imaging;

public static class BitmapService
{
    public const int MaximumEncodedByteCount = 32 * 1024 * 1024;

    public static RgbaImage Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0 || bytes.Length > MaximumEncodedByteCount)
        {
            throw new InvalidDataException($"Encoded image size must be between 1 byte and {MaximumEncodedByteCount} bytes.");
        }

        if (bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
            bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            return DecodeWebP(bytes);
        }

        using MemoryStream stream = new(bytes, writable: false);
        BitmapDecoder decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnDemand);
        BitmapFrame frame = decoder.Frames[0];
        try
        {
            RgbaImage.ValidateDimensions(frame.PixelWidth, frame.PixelHeight);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new InvalidDataException("The decoded image exceeds the supported dimensions or pixel count.", error);
        }

        // Bgra32 is straight alpha. Copying Pbgra32 as if it were straight RGBA
        // would darken translucent edges during sampling and export.
        BitmapSource straight = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = checked(frame.PixelWidth * 4);
        byte[] pixels = new byte[checked(stride * frame.PixelHeight)];
        straight.CopyPixels(pixels, stride, 0);
        SwapRedAndBlue(pixels);
        return new RgbaImage(frame.PixelWidth, frame.PixelHeight, pixels);
    }

    private static RgbaImage DecodeWebP(byte[] bytes)
    {
        using SKData data = SKData.CreateCopy(bytes);
        using SKCodec codec = SKCodec.Create(data)
            ?? throw new InvalidDataException("The WebP image could not be read.");
        SKImageInfo sourceInfo = codec.Info;
        try
        {
            RgbaImage.ValidateDimensions(sourceInfo.Width, sourceInfo.Height);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new InvalidDataException("The decoded WebP image exceeds the supported dimensions or pixel count.", error);
        }

        SKImageInfo outputInfo = new(sourceInfo.Width, sourceInfo.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using SKBitmap bitmap = new(outputInfo);
        SKCodecResult result = codec.GetPixels(outputInfo, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
        {
            throw new InvalidDataException($"The WebP image could not be fully decoded ({result}).");
        }

        return new RgbaImage(outputInfo.Width, outputInfo.Height, bitmap.Bytes);
    }

    public static BitmapSource ToBitmap(RgbaImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        byte[] pixels = (byte[])image.Pixels.Clone();
        SwapRedAndBlue(pixels);
        BitmapSource bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96,
            PixelFormats.Bgra32, null, pixels, checked(image.Width * 4));
        bitmap.Freeze();
        return bitmap;
    }

    public static byte[] EncodePng(RgbaImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(ToBitmap(image)));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void SwapRedAndBlue(byte[] pixels)
    {
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            (pixels[offset], pixels[offset + 2]) = (pixels[offset + 2], pixels[offset]);
        }
    }
}
