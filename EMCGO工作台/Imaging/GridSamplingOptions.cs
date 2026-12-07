namespace Emcgo.Imaging;

public sealed record GridSamplingOptions
{
    public int TargetSize { get; init; } = 16;
    public double X { get; init; }
    public double Y { get; init; }
    public double Side { get; init; } = 1024;
    public double SampleRatio { get; init; } = 0.6;
    public double AlphaThreshold { get; init; } = 0.5;
    public GridGeometry? DetectedGrid { get; init; }
    public TextureFitMode FitMode { get; init; } = TextureFitMode.PreservePixels;
}
