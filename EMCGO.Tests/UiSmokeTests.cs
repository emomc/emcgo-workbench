using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Emcgo.Controls;
using Emcgo.Imaging;
using Emcgo.Services;

namespace Emcgo.Tests;

internal static class UiSmokeTests
{
    public static int Run(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var trace = new StringWriter();
        var listener = new TextWriterTraceListener(trace);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        var app = new EMCGO工作台.App();
        app.InitializeComponent();
        EMCGO工作台.MainWindow? window = null;
        var exitCode = 1;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                window = app.MainWindow as EMCGO工作台.MainWindow
                    ?? throw new InvalidOperationException("Application startup did not create the main window.");
                window.Width = 1400; window.Height = 900; window.Left = 10; window.Top = 10;
                var source = MakeSword();
                var path = Path.Combine(outputDirectory, "verification-sword-1024.png");
                await File.WriteAllBytesAsync(path, BitmapService.EncodePng(source));
                var vm = window.ViewModel;
                await vm.LoadSourceFileAsync(path);
                await WaitForSampling(window);
                Check.True(!vm.HasError, vm.ErrorText);
                Check.Equal(16, vm.ResultBitmap!.PixelWidth, "Initial result size");
                Check.True(vm.Palette.Count >= 5, "Sprite colors populated");
                Check.True(vm.SaveTextureCommand.CanExecute(null), "PNG export enabled");
                Check.True(!vm.CancelCommand.CanExecute(null), "No fake cancel action during idle");
                Check.Equal(16, vm.EffectivePaletteColors, "16px starts with a 16-color palette budget");
                Capture(window, Path.Combine(outputDirectory, "generation-16.png"));

                Find<RadioButton>(window, "Size32").SetCurrentValue(RadioButton.IsCheckedProperty, true);
                await WaitForSampling(window);
                Check.Equal(32, vm.TargetSize, "Size radio binding");
                Check.Equal(32, vm.ResultBitmap!.PixelWidth, "32px preview result");
                Check.Equal(24, vm.EffectivePaletteColors, "Automatic palette follows target size");

                var preview = Find<GridImageView>(window, "SourcePreview");
                preview.SetCurrentValue(GridImageView.RegionXProperty, -32d);
                preview.SetCurrentValue(GridImageView.RegionSideProperty, 1088d);
                await WaitForSampling(window);
                Check.Equal(-32d, vm.RegionX, "Grid movement updates VM");
                Check.Equal(1088d, vm.RegionSide, "Grid scaling updates VM");
                Check.Equal(-32d, preview.RegionX, "Outside ROI remains visible as configured");
                Check.Equal(1088d, preview.RegionSide, "Outside ROI scaling remains configured");
                vm.ResetGridCommand.Execute(null);
                await WaitForSampling(window);
                Check.Equal(0d, vm.RegionX, "Reset restores origin");
                Check.Equal(1024d, vm.RegionSide, "Reset restores square bounds");
                vm.ShowSampleArea = true;
                Capture(window, Path.Combine(outputDirectory, "generation-32.png"));
                await VerifyAutomaticGridAsync(window, outputDirectory);

                window.Width = 1080;
                window.Height = 720;
                await Task.Delay(160);
                window.UpdateLayout();
                Check.True(preview.ActualWidth > 400 && preview.ActualHeight > 250, "Minimum window preserves preview area");
                Check.True(Find<Button>(window, "ExportPng").ActualWidth > 180, "Export action fits minimum window");
                Check.True(Find<ComboBox>(window, "PaletteColors").ActualWidth > 120, "Palette control fits minimum window");
                Capture(window, Path.Combine(outputDirectory, "generation-compact.png"));

                Find<TabItem>(window, "SettingsTab").IsSelected = true;
                await Task.Delay(160);
                window.UpdateLayout();
                Check.Equal(vm.Settings.ApiKey, Find<PasswordBox>(window, "ApiKey").Password, "Settings loaded without clearing key");
                Check.Equal(vm.Settings.Model, Find<TextBox>(window, "ApiModel").Text, "Model field binding");
                Capture(window, Path.Combine(outputDirectory, "settings-compact.png"));
                window.Width = 1400;
                window.Height = 900;
                await Task.Delay(100);
                Capture(window, Path.Combine(outputDirectory, "settings.png"));

                await VerifyGenerationFlowAsync(window);
                await VerifyPaletteFlowAsync(window, outputDirectory);

                listener.Flush();
                Check.True(string.IsNullOrWhiteSpace(trace.ToString()), "WPF binding errors: " + trace);
                Console.WriteLine($"PASS WPF integration and screenshots: {Check.Count} assertions; {outputDirectory}");
                exitCode = 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                try { if (window is not null) Capture(window, Path.Combine(outputDirectory, "failure.png")); } catch { }
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
                window?.Close();
                app.Shutdown(exitCode);
            }
        }));
        app.Run();
        return exitCode;
    }

    private static async Task WaitForSampling(EMCGO工作台.MainWindow window)
    {
        await Task.Delay(120);
        var stopwatch = Stopwatch.StartNew();
        while (window.ViewModel.IsSampling && stopwatch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(30);
        window.UpdateLayout();
        Check.True(!window.ViewModel.IsSampling, "Sampling completed within time limit");
    }

    private static async Task WaitForDetection(EMCGO工作台.MainWindow window)
    {
        var timeout = Stopwatch.StartNew();
        while (window.ViewModel.IsGridDetecting && timeout.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(25);
        Check.True(!window.ViewModel.IsGridDetecting, "Grid detection completed within time limit");
        await WaitForSampling(window);
    }

    private static async Task VerifyAutomaticGridAsync(EMCGO工作台.MainWindow window, string outputDirectory)
    {
        var vm = window.ViewModel;
        var preview = Find<GridImageView>(window, "SourcePreview");
        var autoButton = Find<Button>(window, "AutoGrid");
        Check.True(ReferenceEquals(autoButton.Command, vm.AutoGridCommand), "Auto-grid button command is connected");
        autoButton.Command!.Execute(null);
        Check.True(!vm.SaveTextureCommand.CanExecute(null), "Export waits for grid detection");
        await WaitForDetection(window);
        Check.True(vm.DetectedGrid is not null, vm.GridDetectionMessage);
        Check.Equal(16, vm.DetectedGrid!.Columns, "Sword native columns are independent of the 32px output");
        Check.Equal(16, vm.DetectedGrid.Rows, "Sword native rows are independent of the 32px output");
        Check.True(ReferenceEquals(vm.DetectedGrid, preview.DetectedGrid), "Overlay and sampler use identical boundaries");
        Check.True(preview.IsReadOnly && !Find<TextBox>(window, "RegionX").IsEnabled,
            "Detected grid does not expose inactive uniform ROI editing");
        var originalGrid = vm.DetectedGrid;
        var small = ReadBitmap(vm.ResultBitmap!);
        var native = GridSampler.SampleNative(vm.SelectedCandidate!.Image, vm.SamplingOptions());
        var expected = TextureCanvasFitter.Fit(native, 32, TextureFitMode.PreservePixels);
        Check.True(small.Pixels.SequenceEqual(expected.Pixels), "Detected 16px artwork is preserved on the 32px canvas");
        Capture(window, Path.Combine(outputDirectory, "auto-grid-native.png"));

        var fit = Find<ComboBox>(window, "TextureFit");
        fit.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, TextureFitMode.FitCanvas);
        vm.SampleRatio = .7;
        await WaitForSampling(window);
        Check.Equal(TextureFitMode.FitCanvas, vm.FitMode, "Fit mode binding updates sampling");
        Check.True(ReferenceEquals(originalGrid, vm.DetectedGrid), "Sampling adjustments do not rerun detection");
        var fitted = ReadBitmap(vm.ResultBitmap!);
        Check.True(!small.Pixels.SequenceEqual(fitted.Pixels), "Fit mode visibly changes the canvas placement");
        Check.Equal(32, fitted.Width, "Detected grid output remains 32px");
        Capture(window, Path.Combine(outputDirectory, "auto-grid-fit.png"));

        var bundlePath = Path.Combine(outputDirectory, "automatic-sword.png");
        await TextureExportService.SaveBundleAsync(bundlePath, vm.SelectedCandidate.Bytes, fitted,
            new TextureSession { Grid = vm.SamplingOptions(), PaletteColors = vm.EffectivePaletteColors, AutomaticPalette = true });
        vm.ManualGridCommand.Execute(null);
        await WaitForSampling(window);
        Check.True(vm.DetectedGrid is null && !preview.IsReadOnly && Find<TextBox>(window, "RegionX").IsEnabled,
            "Manual command restores editable uniform grid");
        await vm.LoadSessionFileAsync(Path.ChangeExtension(bundlePath, ".texture.json"));
        await WaitForSampling(window);
        Check.True(!vm.HasError, vm.ErrorText);
        Check.True(originalGrid.Equals(vm.DetectedGrid), "Session restores detected boundary values");
        Check.True(ReadBitmap(vm.ResultBitmap!).Pixels.SequenceEqual(fitted.Pixels), "Restored detected grid reproduces the exported texture");

        window.Width = 1080; window.Height = 720;
        await Task.Delay(100);
        window.UpdateLayout();
        Check.True(fit.ActualWidth >= 180, "Automatic fit options fit compact sidebar");
        Check.True(Find<TextBlock>(window, "GridSummary").ActualWidth > 300, "Grid summary fits compact preview header");
        Capture(window, Path.Combine(outputDirectory, "auto-grid-compact.png"));
        window.Width = 1400; window.Height = 900;

        vm.AutoGridCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        await WaitForDetection(window);
        Check.True(originalGrid.Equals(vm.DetectedGrid), "Cancelled detection retains the current grid");
        Check.True(!vm.CanCancelOperation, "Detection cancellation clears stop action");
        vm.SelectedCandidate = vm.SelectedCandidate! with { Name = "same-size replacement" };
        await WaitForSampling(window);
        Check.True(vm.DetectedGrid is null, "Changing source clears the previous detected geometry");
        Check.True(Find<TextBlock>(window, "GridSummary").Text.StartsWith("手动网格"),
            "Replacing a same-size source clears the old automatic grid summary binding");

        byte[] flatPixels = new byte[1024 * 1024 * 4];
        for (int i = 0; i < flatPixels.Length; i += 4) { flatPixels[i] = 100; flatPixels[i + 3] = 255; }
        var flat = new RgbaImage(1024, 1024, flatPixels);
        vm.SelectedCandidate = new Emcgo.ViewModels.SourceCandidate("flat", BitmapService.EncodePng(flat), flat,
            BitmapService.ToBitmap(flat), "", null, null);
        await WaitForSampling(window);
        var beforeFailure = ReadBitmap(vm.ResultBitmap!);
        vm.AutoGridCommand.Execute(null);
        await WaitForDetection(window);
        Check.True(vm.DetectedGrid is null && ReadBitmap(vm.ResultBitmap!).Pixels.SequenceEqual(beforeFailure.Pixels),
            "Insufficient evidence leaves the current result unchanged");
        Check.True(vm.SaveTextureCommand.CanExecute(null), "Low-confidence detection does not disable export");
        vm.ResetGridCommand.Execute(null);
        await WaitForSampling(window);
        Check.True(vm.DetectedGrid is null && preview.DetectedGrid is null, "Reset clears detected overlay and sampler together");
        vm.SampleRatio = .6;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            try { return Find<T>(VisualTreeHelper.GetChild(root, i), id); }
            catch (KeyNotFoundException) { }
        }
        throw new KeyNotFoundException("UI element not found: " + id);
    }

    private static void Capture(Window window, string path)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static async Task VerifyGenerationFlowAsync(EMCGO工作台.MainWindow window)
    {
        Find<TabItem>(window, "GenerationTab").IsSelected = true;
        await Task.Delay(100);
        var generatedNative32 = MakeNative32Grid();
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        var responseBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            data = new[] { new { b64_json = Convert.ToBase64String(BitmapService.EncodePng(generatedNative32)) } },
            usage = new { total_tokens = 42 }
        }));
        var serverTask = Task.Run(async () =>
        {
            var context = await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check.Equal("/v1/images/generations", context.Request.Url!.AbsolutePath, "Live command uses Images endpoint");
            using var request = await JsonDocument.ParseAsync(context.Request.InputStream);
            Check.Equal(1, request.RootElement.GetProperty("n").GetInt32(), "Live command serializes image count");
            Check.True(request.RootElement.GetProperty("prompt").GetString()!.Contains("diamond sword"), "Live command expands item prompt");
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = responseBytes.Length;
            await context.Response.OutputStream.WriteAsync(responseBytes);
            context.Response.Close();
        });
        var vm = window.ViewModel;
        vm.Settings.BaseUrl = $"http://127.0.0.1:{port}/v1";
        vm.Settings.ApiKey = "local-test-only";
        vm.Settings.Size = "1024x1024";
        vm.Settings.Model = "gpt-image-2.5-sunburst";
        vm.Settings.TimeoutSeconds = 10;
        vm.Settings.Count = 1;
        vm.Settings.Stream = false;
        vm.Settings.OutputFormat = "png";
        vm.Settings.Background = "transparent";
        vm.Settings.Quality = "high";
        vm.Settings.PromptTemplate = Emcgo.Generation.ApiSettings.DefaultPromptTemplate;
        vm.ItemName = "diamond sword";
        vm.TargetSize = 16;
        vm.GenerateCommand.Execute(null);
        var stopwatch = Stopwatch.StartNew();
        while (vm.IsBusy && stopwatch.Elapsed < TimeSpan.FromSeconds(12)) await Task.Delay(40);
        await serverTask;
        await WaitForDetection(window);
        Check.True(!vm.IsBusy && !vm.HasError, "End-to-end generation command: " + vm.ErrorText);
        Check.Equal(1, vm.Candidates.Count, "Generation populates candidates");
        Check.Equal(16, vm.TargetSize, "Generation keeps the requested 16px output size");
        Check.Equal(32, vm.DetectedGrid!.Columns, "Generation detects 32 native columns for a 16px request");
        Check.Equal(32, vm.DetectedGrid.Rows, "Generation detects 32 native rows for a 16px request");
        Check.Equal(16, vm.ResultBitmap!.PixelWidth, "Generation invokes grid extraction");
        Check.True(Find<TextBlock>(window, "GridSummary").Text.Contains("32 × 32 格 → 16 × 16"),
            "Grid summary explains native-to-requested size conversion");
        Check.True(vm.FitSummary.Contains("缩小"), "Generation explains that native blocks are downsampled");
        Check.True(vm.UsageText.Contains("42"), "Usage survives generation flow");
        Check.True(vm.SelectedCandidate!.Prompt.Contains("diamond sword"), "Actual prompt snapshot retained");
        Check.True(vm.SaveBundleCommand.CanExecute(null), "Generated result can be exported");
        server.Stop();
        await VerifyGenerationCancellationAsync(window);
    }

    private static async Task VerifyGenerationCancellationAsync(EMCGO工作台.MainWindow window)
    {
        var generatedNative32 = MakeNative32Grid();
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        var responseBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            data = new[] { new { b64_json = Convert.ToBase64String(BitmapService.EncodePng(generatedNative32)) } }
        }));
        var serverTask = Task.Run(async () =>
        {
            var context = await server.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check.Equal("/v1/images/generations", context.Request.Url!.AbsolutePath,
                "Cancellation flow uses the Images endpoint");
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = responseBytes.Length;
            await context.Response.OutputStream.WriteAsync(responseBytes);
            context.Response.Close();
        });

        var vm = window.ViewModel;
        vm.Settings.BaseUrl = $"http://127.0.0.1:{port}/v1";
        vm.Settings.ApiKey = "local-test-only";
        vm.Settings.Size = "1024x1024";
        vm.Settings.Model = "gpt-image-2.5-sunburst";
        vm.Settings.TimeoutSeconds = 10;
        vm.Settings.Count = 1;
        vm.Settings.Stream = false;
        vm.Settings.OutputFormat = "png";
        vm.Settings.Background = "transparent";
        vm.Settings.Quality = "high";
        vm.Settings.PromptTemplate = Emcgo.Generation.ApiSettings.DefaultPromptTemplate;
        vm.ItemName = "apple";
        vm.TargetSize = 16;

        var cancellationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        System.ComponentModel.PropertyChangedEventHandler? handler = null;
        handler = (_, args) =>
        {
            if (args.PropertyName != nameof(vm.IsGridDetecting) || !vm.IsGridDetecting) return;
            vm.PropertyChanged -= handler;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                Check.True(vm.IsGridDetecting, "Generated image enters automatic grid detection");
                Check.True(vm.CancelCommand.CanExecute(null), "Detection exposes its cancel action");
                vm.CancelCommand.Execute(null);
                cancellationRequested.TrySetResult();
            }), DispatcherPriority.Send);
        };
        vm.PropertyChanged += handler;
        vm.GenerateCommand.Execute(null);

        await serverTask;
        await cancellationRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForDetection(window);
        Check.True(!vm.IsBusy && !vm.IsSampling, "Cancelled generated detection settles all work");
        Check.True(!vm.HasError, vm.ErrorText);
        Check.True(vm.DetectedGrid is null, "Cancelled generation does not apply partial grid geometry");
        Check.True(vm.SelectedCandidate is not null && vm.Candidates.Contains(vm.SelectedCandidate),
            "Cancelling detection retains the generated source candidate");
        Check.Equal(16, vm.ResultBitmap!.PixelWidth, "Cancelled detection keeps the 16px manual sampling result");
        Check.True(vm.GridDetectionMessage.Contains("停止"), "Cancellation is reported as a stopped detection");
        Check.True(vm.SaveTextureCommand.CanExecute(null), "Cancelled generated result remains exportable as PNG");
        Check.True(vm.SaveBundleCommand.CanExecute(null), "Cancelled generated result remains exportable as a bundle");
        server.Stop();
    }

    private static RgbaImage MakeNative32Grid()
    {
        const int cellSize = 32;
        const int gridSize = 32;
        const int imageSize = cellSize * gridSize;
        var pixels = new byte[imageSize * imageSize * 4];
        for (var cellY = 0; cellY < gridSize; cellY++)
            for (var cellX = 0; cellX < gridSize; cellX++)
            {
                byte red = (byte)(cellX * 37 + cellY * 11);
                byte green = (byte)(cellX * 13 + cellY * 43);
                byte blue = (byte)(cellX * 61 + cellY * 7);
                for (var y = cellY * cellSize; y < (cellY + 1) * cellSize; y++)
                    for (var x = cellX * cellSize; x < (cellX + 1) * cellSize; x++)
                    {
                        var offset = (y * imageSize + x) * 4;
                        pixels[offset] = red;
                        pixels[offset + 1] = green;
                        pixels[offset + 2] = blue;
                        pixels[offset + 3] = 255;
                    }
            }

        return new RgbaImage(imageSize, imageSize, pixels);
    }

    private static RgbaImage MakeSword()
    {
        string[] pattern =
        [
            "................", "..........DDDD..", ".........DHHBD..", "........DHHBD...",
            ".......DHHBD....", "......DHHBD.....", ".....DHHBD......", "....DHHBD.......",
            "...DDHBD........", "..DGGDD.........", "...DGDD.........", "...DWGD.........",
            "..DWWD..........", ".DWWD...........", ".DDD............", "................"
        ];
        var colors = new Dictionary<char, byte[]>
        {
            ['.'] = [0, 0, 0, 0], ['D'] = [36, 58, 64, 255], ['H'] = [128, 239, 222, 255],
            ['B'] = [38, 158, 165, 255], ['G'] = [235, 195, 85, 255], ['W'] = [144, 83, 56, 255]
        };
        var pixels = new byte[1024 * 1024 * 4];
        for (var y = 0; y < 1024; y++)
            for (var x = 0; x < 1024; x++)
                colors[pattern[y / 64][x / 64]].CopyTo(pixels, (y * 1024 + x) * 4);
        return new RgbaImage(1024, 1024, pixels);
    }

    private static async Task VerifyPaletteFlowAsync(EMCGO工作台.MainWindow window, string outputDirectory)
    {
        var pixels = new byte[32 * 32 * 4];
        for (var y = 2; y < 30; y++)
            for (var x = 2; x < 30; x++)
            {
                var i = (y * 32 + x) * 4;
                pixels[i] = (byte)(90 + 5 * x);
                pixels[i + 1] = (byte)(40 + 5 * y);
                pixels[i + 2] = (byte)(20 + x + y);
                pixels[i + 3] = 255;
            }
        var path = Path.Combine(outputDirectory, "verification-palette.png");
        await File.WriteAllBytesAsync(path, BitmapService.EncodePng(new RgbaImage(32, 32, pixels)));
        Find<TabItem>(window, "GenerationTab").IsSelected = true;
        var vm = window.ViewModel;
        vm.TargetSize = 32;
        vm.PaletteColors = -1;
        await vm.LoadSourceFileAsync(path);
        await WaitForSampling(window);
        Check.True(vm.Palette.Count <= 25, "Default palette reduces a gradient to at most 24 visible colors plus transparency");
        var limited = ReadBitmap(vm.ResultBitmap!);
        Find<ComboBox>(window, "PaletteColors").SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, 0);
        await WaitForSampling(window);
        Check.Equal(0, vm.PaletteColors, "Palette control switches to original sampling");
        Check.True(vm.Palette.Count > 700, "Original comparison restores unsimplified RGB values");
        var raw = ReadBitmap(vm.ResultBitmap!);
        Check.True(Enumerable.Range(0, 1024).All(i => raw.Pixels[i * 4 + 3] == limited.Pixels[i * 4 + 3]),
            "UI palette changes keep the same transparent silhouette");
        Find<ComboBox>(window, "PaletteColors").SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, 12);
        await WaitForSampling(window);
        Check.True(vm.Palette.Count <= 13 && vm.EffectivePaletteColors == 12, "Custom palette control updates output and color list");
        Check.True(vm.SaveBundleCommand.CanExecute(null), "Limited-color output remains exportable");
        Check.True(vm.PaletteSummary.Contains("784"), "Palette summary shows the original visible color count");
    }

    private static RgbaImage ReadBitmap(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return BitmapService.Decode(stream.ToArray());
    }
}
