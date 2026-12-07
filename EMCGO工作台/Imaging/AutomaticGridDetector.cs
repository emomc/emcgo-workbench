namespace Emcgo.Imaging;

public sealed record GridDetectionResult(GridGeometry? Grid, double Confidence, string Message);

public static class AutomaticGridDetector
{
    private const int MaximumCells = 256;
    private const int PhaseBins = 128;
    private const double MinimumConcentration = 2.25;

    public static GridDetectionResult Detect(RgbaImage image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<AxisFit> horizontal = DetectAxes(image, horizontal: true, cancellationToken);
        IReadOnlyList<AxisFit> vertical = DetectAxes(image, horizontal: false, cancellationToken);
        if (horizontal.Count == 0 || vertical.Count == 0)
        {
            return new(null, 0, "未能在两个方向都找到可靠的重复网格。可保留手动网格并调整取样区域。");
        }

        GridGeometry? bestGrid = null;
        double bestConfidence = 0;
        double bestScore = double.NegativeInfinity;
        foreach (AxisFit x in horizontal)
        foreach (AxisFit y in vertical)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double confidence = Math.Sqrt(x.Confidence * y.Confidence);
            if (confidence < 0.48) continue;
            try
            {
                GridGeometry grid = new(x.Edges, y.Edges);
                // Generated sprites should use a dense, nearly square logical lattice.
                if (grid.Columns < 8 || grid.Rows < 8) continue;

                double xPitch = (grid.ColumnEdges[^1] - grid.ColumnEdges[0]) / grid.Columns;
                double yPitch = (grid.RowEdges[^1] - grid.RowEdges[0]) / grid.Rows;
                double pitchRatio = Math.Max(xPitch, yPitch) / Math.Max(1e-9, Math.Min(xPitch, yPitch));
                if (!double.IsFinite(pitchRatio) || pitchRatio > 1.25) continue;

                double xOverflow = Math.Max(0, -grid.ColumnEdges[0]) + Math.Max(0, grid.ColumnEdges[^1] - image.Width);
                double yOverflow = Math.Max(0, -grid.RowEdges[0]) + Math.Max(0, grid.RowEdges[^1] - image.Height);
                if (xOverflow > xPitch * .45 || yOverflow > yPitch * .45) continue;

                double purity = MeasureGridPurity(image, grid, cancellationToken);
                double score = purity * Math.Sqrt(x.Confidence * y.Confidence) *
                    Math.Log(1 + Math.Sqrt(x.Rank * y.Rank)) / pitchRatio;
                if (score <= bestScore) continue;
                bestGrid = grid;
                bestConfidence = confidence;
                bestScore = score;
            }
            catch (ArgumentException)
            {
                // Invalid candidate pairs are skipped so a lower-ranked pair can still fit.
            }
        }

        return bestGrid is null
            ? new(null, 0, "横纵网格比例不一致或格距不稳定，未自动应用。请使用原始图片或手动调整网格。")
            : new(bestGrid, bestConfidence,
                $"识别到 {bestGrid.Columns} × {bestGrid.Rows} 格；匹配度 {bestConfidence:P0}。");
    }

    private static double MeasureGridPurity(RgbaImage image, GridGeometry grid, CancellationToken cancellationToken)
    {
        const int samplesPerAxis = 4;
        long matchingSamples = 0;
        long totalSamples = 0;
        for (int row = 0; row < grid.Rows; row++)
        for (int column = 0; column < grid.Columns; column++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double left = grid.ColumnEdges[column];
            double right = grid.ColumnEdges[column + 1];
            double top = grid.RowEdges[row];
            double bottom = grid.RowEdges[row + 1];
            var colors = new Dictionary<int, int>();
            for (int sampleY = 0; sampleY < samplesPerAxis; sampleY++)
            for (int sampleX = 0; sampleX < samplesPerAxis; sampleX++)
            {
                int pixelX = (int)Math.Floor(left + (sampleX + .5) / samplesPerAxis * (right - left));
                int pixelY = (int)Math.Floor(top + (sampleY + .5) / samplesPerAxis * (bottom - top));
                int key = 0;
                if (pixelX >= 0 && pixelX < image.Width && pixelY >= 0 && pixelY < image.Height)
                {
                    int offset = (pixelY * image.Width + pixelX) * 4;
                    if (image.Pixels[offset + 3] >= 128)
                        key = 1 + (image.Pixels[offset] >> 5) * 512 +
                            (image.Pixels[offset + 1] >> 5) * 64 + (image.Pixels[offset + 2] >> 5) * 8;
                }
                colors[key] = colors.GetValueOrDefault(key) + 1;
                totalSamples++;
            }

            matchingSamples += colors.Values.Max();
        }

        return totalSamples == 0 ? 0 : (double)matchingSamples / totalSamples;
    }

    private static IReadOnlyList<AxisFit> DetectAxes(RgbaImage image, bool horizontal, CancellationToken cancellationToken)
    {
        int length = horizontal ? image.Width : image.Height;
        int crossLength = horizontal ? image.Height : image.Width;
        if (length < 12 || crossLength < 4) return [];

        double[] edge = BuildProjection(image, horizontal, cancellationToken);
        double total = 0;
        for (int i = 1; i < length; i++) total += edge[i];
        double mean = total / Math.Max(1, length - 1);
        if (!double.IsFinite(total) || total < 1e-7 || mean < 1e-8) return [];

        double[] prefix = new double[length + 1];
        for (int i = 1; i < length; i++) prefix[i + 1] = prefix[i] + edge[i];

        double minPitch = Math.Max(2, (double)length / MaximumCells);
        double maxPitch = length / 8.0;
        if (maxPitch <= minPitch) return [];

        var candidates = new List<AxisCandidate>();
        int candidateNumber = 0;
        for (double pitch = minPitch; pitch <= maxPitch + 1e-9; pitch += 0.5)
        {
            if ((candidateNumber++ & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
            candidates.AddRange(ScorePitch(edge, prefix, length, total, mean, pitch)
                .Where(candidate => candidate.Coverage >= 0.68));
        }

        var fits = new List<AxisFit>(24);
        foreach (AxisCandidate coarse in candidates.OrderByDescending(candidate => candidate.Rank))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fits.Count == 24) break;
            if (fits.Any(fit =>
                    Math.Abs(fit.Pitch - coarse.Pitch) < Math.Max(1.5, coarse.Pitch * .06) &&
                    PhaseDistance(fit.Phase, coarse.Phase, coarse.Pitch) < coarse.Pitch * .08))
                continue;

            AxisCandidate? refined = null;
            double refineStart = Math.Max(minPitch, coarse.Pitch - 0.5);
            double refineEnd = Math.Min(maxPitch, coarse.Pitch + 0.5);
            for (double pitch = refineStart; pitch <= refineEnd + 1e-9; pitch += 0.05)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (AxisCandidate candidate in ScorePitch(edge, prefix, length, total, mean, pitch))
                {
                    if (candidate.Coverage < 0.68 ||
                        PhaseDistance(candidate.Phase, coarse.Phase, pitch) > Math.Max(coarse.Tolerance * 2, pitch * .08))
                        continue;
                    if (refined is null || candidate.Rank > refined.Value.Rank) refined = candidate;
                }
            }

            AxisCandidate fit = refined ?? coarse;
            if (fit.Concentration < MinimumConcentration || fit.BoundaryContrast < 1.28 ||
                fit.SupportedLines < 4)
                continue;

            double phase = RefinePhase(edge, length, fit.Pitch, fit.Phase, fit.Tolerance, cancellationToken);
            (double fittedPitch, phase) = RefineLattice(edge, length, fit.Pitch, phase, mean, cancellationToken);
            (int visibleStart, int visibleEnd) = VisibleBounds(image, horizontal, cancellationToken);
            double[] edges = BuildFittedEdges(edge, length, fittedPitch, phase, mean,
                visibleStart, visibleEnd, cancellationToken);
            int cells = edges.Length - 1;
            if (cells is < 2 or > MaximumCells) continue;

            double concentrationConfidence = Math.Clamp((fit.Concentration - 1.25) / 8.0, 0, 1);
            double supportConfidence = Math.Clamp((fit.Coverage - 0.08) / 0.62, 0, 1);
            double repeatConfidence = Math.Clamp(fit.SupportedLines / 8.0, 0, 1);
            double confidence = 0.52 * concentrationConfidence + 0.30 * supportConfidence + 0.18 * repeatConfidence;
            if (confidence >= 0.34)
                fits.Add(new AxisFit(fittedPitch, phase, edges, confidence, fit.Rank));
        }

        return fits;
    }

    private static double PhaseDistance(double first, double second, double pitch)
    {
        double distance = Math.Abs(Mod(first - second, pitch));
        return Math.Min(distance, pitch - distance);
    }

    private static double[] BuildProjection(RgbaImage image, bool horizontal, CancellationToken cancellationToken)
    {
        int length = horizontal ? image.Width : image.Height;
        int crossLength = horizontal ? image.Height : image.Width;
        double[] edge = new double[length + 1];
        byte[] pixels = image.Pixels;
        int stride = image.Width * 4;

        for (int coordinate = 1; coordinate < length; coordinate++)
        {
            if ((coordinate & 15) == 0) cancellationToken.ThrowIfCancellationRequested();
            double energy = 0;
            for (int cross = 0; cross < crossLength; cross++)
            {
                int left = horizontal ? (cross * image.Width + coordinate - 1) * 4 : ((coordinate - 1) * image.Width + cross) * 4;
                int right = left + (horizontal ? 4 : stride);
                int alphaA = pixels[left + 3];
                int alphaB = pixels[right + 3];
                if (alphaA == 0 && alphaB == 0) continue;

                double alpha = Math.Abs(alphaA - alphaB) / 255.0;
                double visible = Math.Min(alphaA, alphaB) / 255.0;
                double color = (Math.Abs(pixels[left] - pixels[right]) +
                    Math.Abs(pixels[left + 1] - pixels[right + 1]) +
                    Math.Abs(pixels[left + 2] - pixels[right + 2])) / 765.0;
                energy += alpha + visible * color;
            }

            edge[coordinate] = energy / crossLength;
        }

        // A short smoothing window tolerates antialiased cell edges without
        // allowing hidden RGB in transparent pixels to contribute evidence.
        double[] smooth = new double[length + 1];
        for (int coordinate = 1; coordinate < length; coordinate++)
        {
            smooth[coordinate] = edge[coordinate] * 0.5 +
                (edge[Math.Max(1, coordinate - 1)] + edge[Math.Min(length - 1, coordinate + 1)]) * 0.25;
        }

        // A few strong outline or overlay edges should not erase weaker,
        // repeated cell boundaries from the projection used for pitch fitting.
        double[] positiveEdges = smooth.Where(value => value > 0).Order().ToArray();
        if (positiveEdges.Length > 0)
        {
            double cap = positiveEdges[(int)Math.Floor((positiveEdges.Length - 1) * 0.35)];
            for (int coordinate = 1; coordinate < length; coordinate++)
                smooth[coordinate] = Math.Min(smooth[coordinate], cap);
        }

        return smooth;
    }

    private static IReadOnlyList<AxisCandidate> ScorePitch(double[] edge, double[] prefix, int length,
        double total, double mean, double pitch)
    {
        int lineCount = (int)Math.Floor((length - 1) / pitch);
        if (lineCount < 2 || lineCount > MaximumCells) return [];

        double tolerance = Math.Min(4.5, pitch * 0.09);
        int radius = Math.Clamp((int)Math.Ceiling(tolerance / pitch * PhaseBins), 1, PhaseBins / 4);
        double[] folded = new double[PhaseBins];
        for (int position = 1; position < length; position++)
        {
            double value = edge[position];
            if (value <= 0) continue;
            double residue = position % pitch;
            int bin = (int)Math.Round(residue / pitch * PhaseBins) % PhaseBins;
            folded[bin] += value;
        }

        double[] phaseScores = new double[PhaseBins];
        for (int center = 0; center < PhaseBins; center++)
        {
            double sum = 0;
            for (int offset = -radius; offset <= radius; offset++)
                sum += folded[(center + offset + PhaseBins) % PhaseBins];
            phaseScores[center] = sum;
        }

        if (total <= 0 || phaseScores.All(score => score <= 0)) return [];
        var results = new List<AxisCandidate>(4);
        var selectedCenters = new List<int>(4);
        foreach (int center in Enumerable.Range(0, PhaseBins).OrderByDescending(index => phaseScores[index]))
        {
            if (phaseScores[center] <= 0) break;
            if (selectedCenters.Any(selected =>
            {
                int distance = Math.Abs(center - selected);
                distance = Math.Min(distance, PhaseBins - distance);
                return distance <= Math.Max(2, radius * 2);
            }))
                continue;

            double peak = phaseScores[center];
            double phase = center * pitch / PhaseBins;
            int expectedLines = 0;
            int supportedLines = 0;
            double lineThreshold = Math.Max(mean * Math.Max(1, tolerance * 2) * 1.7,
                peak / Math.Max(1, lineCount) * 0.10);
            double firstK = Math.Ceiling((1 - phase) / pitch);
            for (int k = (int)firstK; ; k++)
            {
                double line = phase + k * pitch;
                if (line >= length - 0.25) break;
                if (line < 0.25) continue;
                expectedLines++;
                int left = Math.Max(1, (int)Math.Floor(line - tolerance));
                int right = Math.Min(length - 1, (int)Math.Ceiling(line + tolerance));
                double lineEnergy = prefix[right + 1] - prefix[left];
                if (lineEnergy >= lineThreshold) supportedLines++;
            }

            if (expectedLines < 2) continue;
            double coverage = (double)supportedLines / expectedLines;
            double expectedWindowFraction = Math.Clamp((2 * tolerance) / pitch, 1.0 / PhaseBins, 0.9);
            double concentration = peak / total / expectedWindowFraction;
            double explained = Math.Clamp(peak / total, 0, 1);
            double boundaryContrast = MeasureBoundaryContrast(edge, length, pitch, phase, tolerance);
            double rank = Math.Log(Math.Max(1, concentration)) * Math.Sqrt(coverage * explained) *
                Math.Log(Math.Max(1, boundaryContrast)) *
                (0.45 + 0.55 * Math.Min(1, supportedLines / 8.0));
            results.Add(new AxisCandidate(pitch, phase, tolerance, concentration, coverage,
                boundaryContrast, supportedLines, rank));
            selectedCenters.Add(center);
            if (results.Count == 4) break;
        }

        return results;
    }

    private static double MeasureBoundaryContrast(double[] edge, int length, double pitch, double phase, double tolerance)
    {
        double boundary = 0, interior = 0;
        int boundaryCount = 0, interiorCount = 0;
        double first = phase;
        if (first < tolerance * 0.5 || pitch - first < tolerance * 0.5) first = 0;
        for (double line = first; line < length; line += pitch)
        {
            if (line <= 0) continue;
            int from = Math.Max(1, (int)Math.Ceiling(line - tolerance));
            int to = Math.Min(length - 1, (int)Math.Floor(line + tolerance));
            for (int position = from; position <= to; position++)
            {
                boundary += edge[position];
                boundaryCount++;
            }

            double middle = line + pitch * 0.5;
            if (middle >= length) continue;
            int innerFrom = Math.Max(1, (int)Math.Ceiling(middle - tolerance));
            int innerTo = Math.Min(length - 1, (int)Math.Floor(middle + tolerance));
            for (int position = innerFrom; position <= innerTo; position++)
            {
                if (Math.Abs(position - line) <= tolerance || Math.Abs(position - (line + pitch)) <= tolerance) continue;
                interior += edge[position];
                interiorCount++;
            }
        }

        if (boundaryCount == 0 || interiorCount == 0) return 0;
        double boundaryMean = boundary / boundaryCount;
        double interiorMean = interior / interiorCount;
        return boundaryMean / Math.Max(1e-8, interiorMean);
    }

    private static double RefinePhase(double[] edge, int length, double pitch, double initial,
        double tolerance, CancellationToken cancellationToken)
    {
        double step = 0.05;
        double radius = Math.Max(step * 2, pitch / PhaseBins * 1.5);
        double bestPhase = initial;
        double bestScore = double.NegativeInfinity;
        for (double candidate = initial - radius; candidate <= initial + radius + 1e-9; candidate += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double phase = Mod(candidate, pitch);
            double score = 0;
            for (int lineIndex = -1; ; lineIndex++)
            {
                double line = phase + lineIndex * pitch;
                if (line >= length) break;
                if (line <= 0) continue;
                int first = Math.Max(1, (int)Math.Floor(line - tolerance));
                int last = Math.Min(length - 1, (int)Math.Ceiling(line + tolerance));
                for (int position = first; position <= last; position++)
                {
                    double distance = Math.Abs(position - line);
                    if (distance <= tolerance) score += edge[position] * (1 - distance / (tolerance + 1));
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestPhase = phase;
            }
        }

        return bestPhase;
    }

    private static (double Pitch, double Phase) RefineLattice(double[] edge, int length,
        double initialPitch, double initialPhase, double mean, CancellationToken cancellationToken)
    {
        double pitch = initialPitch;
        double phase = initialPhase;
        for (int iteration = 0; iteration < 3; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double sumW = 0, sumK = 0, sumX = 0, sumKK = 0, sumKX = 0;
            int supported = 0;
            double radius = Math.Max(2, Math.Min(8, pitch * 0.14));
            for (int index = -1; ; index++)
            {
                double predicted = phase + index * pitch;
                if (predicted >= length) break;
                if (predicted <= 0) continue;
                int left = Math.Max(1, (int)Math.Ceiling(predicted - radius));
                int right = Math.Min(length - 1, (int)Math.Floor(predicted + radius));
                int peakIndex = -1;
                double peak = mean * 1.65;
                for (int position = left; position <= right; position++)
                {
                    if (edge[position] > peak)
                    {
                        peak = edge[position];
                        peakIndex = position;
                    }
                }
                if (peakIndex < 0) continue;

                double weighted = 0, weight = 0;
                for (int position = Math.Max(1, peakIndex - 1); position <= Math.Min(length - 1, peakIndex + 1); position++)
                {
                    double contribution = Math.Max(0, edge[position] - mean * 0.5);
                    weight += contribution;
                    weighted += position * contribution;
                }
                if (weight <= 0) continue;
                double measured = weighted / weight;
                sumW += weight;
                sumK += weight * index;
                sumX += weight * measured;
                sumKK += weight * index * index;
                sumKX += weight * index * measured;
                supported++;
            }

            double denominator = sumW * sumKK - sumK * sumK;
            if (supported < 3 || denominator <= 0) break;
            double nextPitch = (sumW * sumKX - sumK * sumX) / denominator;
            if (Math.Abs(nextPitch - initialPitch) > initialPitch * 0.07 || nextPitch < 2) break;
            double nextPhase = Mod((sumX - nextPitch * sumK) / sumW, nextPitch);
            pitch = nextPitch;
            phase = nextPhase;
        }

        return (pitch, phase);
    }

    private static double[] BuildFittedEdges(double[] edge, int length, double pitch, double phase,
        double mean, int visibleStart, int visibleEnd, CancellationToken cancellationToken)
    {
        var result = new List<double>(MaximumCells + 1);
        double first = phase;
        double endTolerance = Math.Min(1, pitch * 0.035);
        if (first < endTolerance || pitch - first < endTolerance) first = 0;
        else if (first >= pitch) first -= pitch;

        var predicted = new List<double>(MaximumCells + 1);
        for (double position = first; position <= length + endTolerance && predicted.Count <= MaximumCells + 1; position += pitch)
        {
            if (position >= -endTolerance && position <= length + endTolerance)
                predicted.Add(Math.Clamp(position, 0, length));
        }

        double extentTolerance = Math.Max(1, pitch * 0.08);
        if (predicted.Count > 0 && visibleStart < predicted[0] - extentTolerance)
            predicted.Insert(0, predicted[0] - pitch);
        if (predicted.Count > 0 && visibleEnd > predicted[^1] + extentTolerance)
            predicted.Add(predicted[^1] + pitch);

        if (predicted.Count < 3) return [];
        double maximumShift = Math.Min(8, pitch * 0.14);
        result.Add(predicted[0]);
        for (int i = 1; i < predicted.Count - 1; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double center = predicted[i];
            int from = Math.Max(1, (int)Math.Ceiling(center - maximumShift));
            int to = Math.Min(length - 1, (int)Math.Floor(center + maximumShift));
            int peakAt = -1;
            double peak = mean * 1.65;
            for (int p = from; p <= to; p++)
            {
                if (edge[p] > peak)
                {
                    peak = edge[p];
                    peakAt = p;
                }
            }

            double fitted = center;
            if (peakAt >= 0)
            {
                double weighted = 0, weight = 0;
                for (int p = Math.Max(from, peakAt - 1); p <= Math.Min(to, peakAt + 1); p++)
                {
                    double localWeight = Math.Max(0, edge[p] - mean * 0.65);
                    weighted += p * localWeight;
                    weight += localWeight;
                }

                if (weight > 0) fitted = Math.Clamp(weighted / weight, center - maximumShift, center + maximumShift);
            }

            double minimum = result[^1] + pitch * 0.55;
            double maximum = predicted[i + 1] - pitch * 0.55;
            result.Add(Math.Clamp(fitted, minimum, maximum));
        }

        result.Add(predicted[^1]);
        return result.ToArray();
    }

    private static (int Start, int End) VisibleBounds(RgbaImage image, bool horizontal,
        CancellationToken cancellationToken)
    {
        int start = horizontal ? image.Width : image.Height;
        int end = 0;
        for (int y = 0; y < image.Height; y++)
        {
            if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < image.Width; x++)
            {
                if (image.Pixels[(y * image.Width + x) * 4 + 3] == 0) continue;
                int position = horizontal ? x : y;
                start = Math.Min(start, position);
                end = Math.Max(end, position + 1);
            }
        }
        return (start, end);
    }

    private static double Mod(double value, double modulus)
    {
        double result = value % modulus;
        return result < 0 ? result + modulus : result;
    }

    private readonly record struct AxisCandidate(double Pitch, double Phase, double Tolerance,
        double Concentration, double Coverage, double BoundaryContrast, int SupportedLines, double Rank);
    private readonly record struct AxisFit(double Pitch, double Phase, double[] Edges, double Confidence, double Rank);
}
