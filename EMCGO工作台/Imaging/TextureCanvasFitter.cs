namespace Emcgo.Imaging;

public static class TextureCanvasFitter
{
    public static RgbaImage Fit(RgbaImage source, int targetSize, TextureFitMode mode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (targetSize is not (16 or 32)) throw new ArgumentOutOfRangeException(nameof(targetSize));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        cancellationToken.ThrowIfCancellationRequested();
        double scale = (double)targetSize / Math.Max(source.Width, source.Height);
        if (mode == TextureFitMode.PreservePixels) scale = Math.Min(scale, 1);
        int width = Math.Clamp((int)Math.Round(source.Width * scale, MidpointRounding.AwayFromZero), 1, targetSize);
        int height = Math.Clamp((int)Math.Round(source.Height * scale, MidpointRounding.AwayFromZero), 1, targetSize);
        int left = (targetSize - width) / 2;
        int top = (targetSize - height) / 2;
        byte[] pixels = new byte[targetSize * targetSize * 4];
        bool downscaling = width < source.Width || height < source.Height;
        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int outputOffset = ((top + y) * targetSize + left + x) * 4;
                if (downscaling)
                {
                    SampleArea(source, x * (double)source.Width / width, y * (double)source.Height / height,
                        (x + 1d) * source.Width / width, (y + 1d) * source.Height / height,
                        pixels, outputOffset, cancellationToken);
                }
                else
                {
                    int sourceY = Math.Min(source.Height - 1, (int)((y + .5) * source.Height / height));
                    int sourceX = Math.Min(source.Width - 1, (int)((x + .5) * source.Width / width));
                    Buffer.BlockCopy(source.Pixels, (sourceY * source.Width + sourceX) * 4,
                        pixels, outputOffset, 4);
                }
            }
        }
        return new RgbaImage(targetSize, targetSize, pixels);
    }

    private static void SampleArea(RgbaImage source, double left, double top, double right, double bottom,
        byte[] output, int outputOffset, CancellationToken cancellationToken)
    {
        double totalArea = (right - left) * (bottom - top);
        double opaqueArea = 0;
        var colors = new Dictionary<uint, double>();
        int firstX = (int)Math.Floor(left);
        int lastX = (int)Math.Ceiling(right);
        int firstY = (int)Math.Floor(top);
        int lastY = (int)Math.Ceiling(bottom);
        for (int y = firstY; y < lastY; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double overlapY = Math.Max(0, Math.Min(bottom, y + 1) - Math.Max(top, y));
            if (y < 0 || y >= source.Height) continue;
            for (int x = firstX; x < lastX; x++)
            {
                if (x < 0 || x >= source.Width) continue;
                double overlapX = Math.Max(0, Math.Min(right, x + 1) - Math.Max(left, x));
                double area = overlapX * overlapY;
                if (area <= 0) continue;
                int offset = (y * source.Width + x) * 4;
                byte alpha = source.Pixels[offset + 3];
                if (alpha == 0) continue;
                double weight = area * alpha / 255d;
                opaqueArea += weight;
                uint color = ((uint)source.Pixels[offset] << 16) |
                    ((uint)source.Pixels[offset + 1] << 8) | source.Pixels[offset + 2];
                colors[color] = colors.GetValueOrDefault(color) + weight;
            }
        }

        if (opaqueArea + 1e-12 < totalArea * .5 || colors.Count == 0) return;
        uint selected = 0;
        double selectedWeight = -1;
        foreach ((uint color, double weight) in colors)
        {
            double tolerance = Math.Max(Math.Abs(weight), Math.Abs(selectedWeight)) * 1e-12;
            if (weight > selectedWeight + tolerance ||
                (Math.Abs(weight - selectedWeight) <= tolerance && color < selected))
            {
                selected = color;
                selectedWeight = weight;
            }
        }

        output[outputOffset] = (byte)(selected >> 16);
        output[outputOffset + 1] = (byte)(selected >> 8);
        output[outputOffset + 2] = (byte)selected;
        output[outputOffset + 3] = 255;
    }
}
