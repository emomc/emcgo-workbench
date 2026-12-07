namespace Emcgo.Imaging;

public static class GridSampler
{
    public static RgbaImage Sample(
        RgbaImage image,
        GridSamplingOptions options,
        CancellationToken cancellationToken = default)
    {
        var native = SampleNative(image, options, cancellationToken);
        return options.DetectedGrid is null ? native :
            TextureCanvasFitter.Fit(native, options.TargetSize, options.FitMode, cancellationToken);
    }

    public static RgbaImage SampleNative(
        RgbaImage image,
        GridSamplingOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        cancellationToken.ThrowIfCancellationRequested();

        if (options.DetectedGrid is { } grid)
            return SampleDetected(image, options, grid, cancellationToken);

        int size = options.TargetSize;
        double pitch = options.Side / size;
        double inset = pitch * (1 - options.SampleRatio) / 2;
        double sampleSide = pitch * options.SampleRatio;
        double sampleArea = sampleSide * sampleSide;
        if (!double.IsFinite(sampleArea) || sampleArea <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The sampling area must be finite and greater than zero.");
        }

        byte[] output = new byte[size * size * 4];
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double left = options.X + column * pitch + inset;
                double top = options.Y + row * pitch + inset;
                SampleCell(image, left, top, sampleSide, sampleSide, sampleArea, options.AlphaThreshold,
                    output, (row * size + column) * 4, cancellationToken);
            }
        }

        return new RgbaImage(size, size, output);
    }

    private static RgbaImage SampleDetected(RgbaImage image, GridSamplingOptions options,
        GridGeometry grid, CancellationToken cancellationToken)
    {
        byte[] output = new byte[grid.Columns * grid.Rows * 4];
        for (int row = 0; row < grid.Rows; row++)
        {
            for (int column = 0; column < grid.Columns; column++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double width = grid.ColumnEdges[column + 1] - grid.ColumnEdges[column];
                double height = grid.RowEdges[row + 1] - grid.RowEdges[row];
                double left = grid.ColumnEdges[column] + width * (1 - options.SampleRatio) / 2;
                double top = grid.RowEdges[row] + height * (1 - options.SampleRatio) / 2;
                double sampleWidth = width * options.SampleRatio;
                double sampleHeight = height * options.SampleRatio;
                double area = sampleWidth * sampleHeight;
                if (!double.IsFinite(area) || area <= 0)
                    throw new ArgumentOutOfRangeException(nameof(options), "The sampling area must be finite and positive.");
                SampleCell(image, left, top, sampleWidth, sampleHeight, area, options.AlphaThreshold,
                    output, (row * grid.Columns + column) * 4, cancellationToken);
            }
        }
        return new RgbaImage(grid.Columns, grid.Rows, output);
    }

    internal static void ValidateOptions(GridSamplingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.FitMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown texture fitting mode.");
        if (options.TargetSize is not (16 or 32))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Target size must be 16 or 32.");
        }

        if (!double.IsFinite(options.X) || !double.IsFinite(options.Y) ||
            !double.IsFinite(options.Side) || options.Side <= 0 ||
            !double.IsFinite(options.X + options.Side) || !double.IsFinite(options.Y + options.Side))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The ROI must have finite coordinates and a positive, finite side length.");
        }

        if (!double.IsFinite(options.SampleRatio) || options.SampleRatio <= 0 || options.SampleRatio > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Sample ratio must be greater than zero and at most one.");
        }

        if (!double.IsFinite(options.AlphaThreshold) || options.AlphaThreshold < 0 || options.AlphaThreshold > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Alpha threshold must be between zero and one.");
        }
    }

    private static void SampleCell(
        RgbaImage image,
        double left,
        double top,
        double width,
        double height,
        double fullArea,
        double alphaThreshold,
        byte[] output,
        int outputOffset,
        CancellationToken cancellationToken)
    {
        double alphaArea = 0;
        byte maximumAlpha = 0;
        Dictionary<int, ColorBucket> buckets = new();
        foreach (PixelSample sample in EnumerateSamples(image, left, top, width, height, cancellationToken))
        {
            alphaArea += sample.Weight;
            maximumAlpha = Math.Max(maximumAlpha, sample.Alpha);
            if (sample.Alpha >= 128)
            {
                AddToBucket(buckets, sample, image.Pixels);
            }
        }

        // The denominator includes out-of-image area, which is transparent.
        if (alphaArea <= 0 || alphaArea / fullArea + 1e-12 < alphaThreshold)
        {
            return;
        }

        // Prefer solid samples. With a lower threshold, an entirely translucent
        // cell can still retain its highest-alpha samples without using hidden RGB.
        int minimumAlpha = maximumAlpha >= 128 ? 128 : maximumAlpha;
        if (maximumAlpha < 128)
        {
            foreach (PixelSample sample in EnumerateSamples(image, left, top, width, height, cancellationToken))
            {
                if (sample.Alpha == maximumAlpha)
                {
                    AddToBucket(buckets, sample, image.Pixels);
                }
            }
        }

        ColorBucket? winner = null;
        foreach (ColorBucket bucket in buckets.Values)
        {
            if (winner is null || IsPreferredBucket(bucket, winner))
            {
                winner = bucket;
            }
        }

        if (winner is null)
        {
            return;
        }

        // Re-scan instead of retaining pixel lists; even an oversized ROI has
        // bounded temporary memory (at most the 32,768 color buckets).
        Span<double> redHistogram = stackalloc double[256];
        Span<double> greenHistogram = stackalloc double[256];
        Span<double> blueHistogram = stackalloc double[256];
        redHistogram.Clear();
        greenHistogram.Clear();
        blueHistogram.Clear();
        foreach (PixelSample sample in EnumerateSamples(image, left, top, width, height, cancellationToken))
        {
            if (sample.Alpha >= minimumAlpha && BucketKey(image.Pixels, sample.Offset) == winner.Key)
            {
                redHistogram[image.Pixels[sample.Offset]] += sample.Weight;
                greenHistogram[image.Pixels[sample.Offset + 1]] += sample.Weight;
                blueHistogram[image.Pixels[sample.Offset + 2]] += sample.Weight;
            }
        }

        int red = WeightedMedian(redHistogram, winner.Weight);
        int green = WeightedMedian(greenHistogram, winner.Weight);
        int blue = WeightedMedian(blueHistogram, winner.Weight);
        PixelSample representative = default;
        int bestDistance = int.MaxValue;
        foreach (PixelSample sample in EnumerateSamples(image, left, top, width, height, cancellationToken))
        {
            if (sample.Alpha < minimumAlpha || BucketKey(image.Pixels, sample.Offset) != winner.Key)
            {
                continue;
            }

            int dr = image.Pixels[sample.Offset] - red;
            int dg = image.Pixels[sample.Offset + 1] - green;
            int db = image.Pixels[sample.Offset + 2] - blue;
            int distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance ||
                (distance == bestDistance && (sample.CenterDistance < representative.CenterDistance ||
                 (sample.CenterDistance == representative.CenterDistance && sample.Offset < representative.Offset))))
            {
                representative = sample;
                bestDistance = distance;
            }
        }

        Buffer.BlockCopy(image.Pixels, representative.Offset, output, outputOffset, 3);
        output[outputOffset + 3] = 255;
    }

    private static IEnumerable<PixelSample> EnumerateSamples(
        RgbaImage image, double left, double top, double width, double height, CancellationToken cancellationToken)
    {
        double right = left + width;
        double bottom = top + height;
        int firstX = (int)Math.Clamp(Math.Floor(left), 0, image.Width);
        int lastX = (int)Math.Clamp(Math.Ceiling(right), 0, image.Width);
        int firstY = (int)Math.Clamp(Math.Floor(top), 0, image.Height);
        int lastY = (int)Math.Clamp(Math.Ceiling(bottom), 0, image.Height);
        double centerX = left + width / 2;
        double centerY = top + height / 2;
        for (int y = firstY; y < lastY; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double overlapY = Math.Min(y + 1, bottom) - Math.Max(y, top);
            for (int x = firstX; x < lastX; x++)
            {
                int offset = (y * image.Width + x) * 4;
                byte alpha = image.Pixels[offset + 3];
                if (alpha == 0)
                {
                    continue;
                }

                double overlapX = Math.Min(x + 1, right) - Math.Max(x, left);
                double weight = overlapX * overlapY * (alpha / 255.0);
                if (weight > 0)
                {
                    double dx = x + 0.5 - centerX;
                    double dy = y + 0.5 - centerY;
                    yield return new PixelSample(offset, alpha, weight, dx * dx + dy * dy);
                }
            }
        }
    }

    private static void AddToBucket(Dictionary<int, ColorBucket> buckets, PixelSample sample, byte[] pixels)
    {
        int key = BucketKey(pixels, sample.Offset);
        if (!buckets.TryGetValue(key, out ColorBucket? bucket))
        {
            bucket = new ColorBucket(key);
            buckets.Add(key, bucket);
        }

        bucket.Weight += sample.Weight;
        bucket.WeightedDistance += sample.Weight * sample.CenterDistance;
    }

    private static int BucketKey(byte[] pixels, int offset) =>
        ((pixels[offset] >> 3) << 10) | ((pixels[offset + 1] >> 3) << 5) | (pixels[offset + 2] >> 3);

    private static bool IsPreferredBucket(ColorBucket candidate, ColorBucket current)
    {
        int byWeight = Compare(candidate.Weight, current.Weight);
        if (byWeight != 0)
        {
            return byWeight > 0;
        }

        int byDistance = Compare(candidate.WeightedDistance / candidate.Weight,
            current.WeightedDistance / current.Weight);
        return byDistance < 0 || (byDistance == 0 && candidate.Key < current.Key);
    }

    private static int Compare(double left, double right)
    {
        double tolerance = Math.Max(Math.Abs(left), Math.Abs(right)) * 1e-12;
        return Math.Abs(left - right) <= tolerance ? 0 : left.CompareTo(right);
    }

    private static int WeightedMedian(ReadOnlySpan<double> histogram, double totalWeight)
    {
        double accumulated = 0;
        double half = totalWeight / 2;
        for (int value = 0; value < histogram.Length; value++)
        {
            accumulated += histogram[value];
            if (accumulated >= half)
            {
                return value;
            }
        }

        return 255;
    }

    private readonly record struct PixelSample(int Offset, byte Alpha, double Weight, double CenterDistance);

    private sealed class ColorBucket(int key)
    {
        public int Key { get; } = key;
        public double Weight { get; set; }
        public double WeightedDistance { get; set; }
    }
}
