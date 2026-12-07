namespace Emcgo.Imaging;

public sealed class RgbaImage
{
    public const int MaximumDimension = 8192;
    public const int MaximumPixelCount = 16 * 1024 * 1024;

    public RgbaImage(int width, int height, byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ValidateDimensions(width, height);
        if (pixels.Length != checked(width * height * 4))
        {
            throw new ArgumentException("The RGBA buffer length does not match the image dimensions.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }

    // Channels are straight (not premultiplied) red, green, blue, and alpha.
    public byte[] Pixels { get; }

    internal static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || width > MaximumDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Image width must be between 1 and {MaximumDimension}.");
        }

        if (height <= 0 || height > MaximumDimension || (long)width * height > MaximumPixelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(height), $"The image must contain at most {MaximumPixelCount} pixels and have no side longer than {MaximumDimension}.");
        }
    }
}
