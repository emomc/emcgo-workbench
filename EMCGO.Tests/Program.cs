using System.IO;

namespace Emcgo.Tests;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "--ui-smoke")
                return UiSmokeTests.Run(args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "ui-artifacts"));
            if (args.Length > 0 && args[0] == "--quality-preview")
            {
                if (args.Length != 4) throw new ArgumentException("Use --quality-preview <screenshot32> <screenshot16> <outputDirectory>.");
                return PaletteTests.GeneratePreview(args[1], args[2], args[3]);
            }
            ImagingTests.Run();
            AdaptiveSamplingTests.Run();
            AdaptiveSamplingTests.RunAsync().GetAwaiter().GetResult();
            AutomaticGridTests.Run();
            Console.WriteLine("PASS Automatic grid: detection, irregular boundaries, native sizing, canvas fitting, sessions.");
            Console.WriteLine("PASS Imaging: exact recovery, grid noise, alpha, ROI, determinism, PNG/WebP.");
            PaletteTests.Run();
            Console.WriteLine("PASS Palette: color budget, alpha, source preservation, determinism, cancellation.");
            GenerationTests.RunAsync().GetAwaiter().GetResult();
            Console.WriteLine("PASS Generation: requests, templates, JSON/SSE, failures, cancellation, encrypted settings.");
            ExportTests.RunAsync().GetAwaiter().GetResult();
            Console.WriteLine("PASS Export: transparent PNG, source preservation, session roundtrip, no credentials.");
            Console.WriteLine($"PASS {Check.Count} assertions");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}

internal static class Check
{
    private static int count;
    public static int Count => count;
    public static void True(bool condition, string message = "Expected true")
    {
        Interlocked.Increment(ref count);
        if (!condition) throw new InvalidOperationException(message);
    }
    public static void Equal<T>(T expected, T actual, string message = "Values must match")
    {
        Interlocked.Increment(ref count);
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message}: expected {expected}, actual {actual}");
    }
    public static T Throws<T>(Action action, string message = "Expected exception") where T : Exception
    {
        Interlocked.Increment(ref count);
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException(message + ": " + typeof(T).Name);
    }
    public static async Task<T> ThrowsAsync<T>(Func<Task> action, string message = "Expected exception") where T : Exception
    {
        Interlocked.Increment(ref count);
        try { await action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException(message + ": " + typeof(T).Name);
    }
}
