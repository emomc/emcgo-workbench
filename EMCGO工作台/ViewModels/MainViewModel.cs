using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Emcgo.Generation;
using Emcgo.Imaging;
using Emcgo.Infrastructure;
using Emcgo.Persistence;
using Emcgo.Services;
using Microsoft.Win32;

namespace Emcgo.ViewModels;

public sealed record SourceCandidate(string Name, byte[] Bytes, RgbaImage Image, BitmapSource Bitmap,
    string Prompt, ApiSettings? Settings, string? UsageJson, string? Warning = null);

public sealed record PaletteEntry(string Hex, string Rgba, int Count, Brush Brush);
public sealed record PaletteChoice(int Value, string Name);
public sealed record TextureFitChoice(TextureFitMode Value, string Name);

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsStore settingsStore = new();
    private readonly OpenAiImageClient client = new();
    private CancellationTokenSource? generationCancellation;
    private CancellationTokenSource? samplingCancellation;
    private CancellationTokenSource? gridDetectionCancellation;
    private bool disposed;
    private string itemName = "";
    private int targetSize = 16;
    private double regionX, regionY, regionSide = 1024, sampleRatio = .6, alphaThreshold = .5;
    private bool showGrid = true, showSampleArea, showPixelGrid;
    private bool isBusy, isSampling, isPartialPreview;
    private bool isGridDetecting;
    private string statusText = "就绪", errorText = "", warningText = "", pixelStatus = "", settingsStatus = "";
    private int resultZoom = 16;
    private SourceCandidate? selectedCandidate;
    private BitmapSource? displaySource, resultBitmap;
    private RgbaImage? resultImage;
    private RgbaImage? rawResultImage, sampledSource;
    private GridSamplingOptions? sampledOptions;
    private GridGeometry? detectedGrid;
    private TextureFitMode fitMode;
    private double? gridConfidence;
    private string gridDetectionMessage = "自动识别尚未运行";
    private int paletteColors = -1, originalColorCount, reducedColorCount;

    public MainViewModel()
    {
        ApiSettings loaded;
        try { loaded = settingsStore.Load(); }
        catch (Exception error) { loaded = new(); errorText = "无法读取已保存的设置：" + error.Message; }
        Settings = new SettingsViewModel(loaded);
        Settings.Edited += (_, _) => { Raise(nameof(ExpandedPrompt)); Raise(nameof(SourcePrompt)); SettingsStatus = "有未保存的修改"; };
        GenerateCommand = new AsyncCommand(GenerateAsync, () => !IsBusy && !IsGridDetecting && !string.IsNullOrWhiteSpace(ItemName));
        ImportCommand = new AsyncCommand(ImportAsync, () => !IsBusy && !IsGridDetecting);
        OpenSessionCommand = new AsyncCommand(OpenSessionAsync, () => !IsBusy && !IsGridDetecting);
        SaveTextureCommand = new AsyncCommand(() => ExportAsync(false), CanExport);
        SaveBundleCommand = new AsyncCommand(() => ExportAsync(true), CanExport);
        SaveSourceCommand = new AsyncCommand(SaveSourceAsync, () => !IsBusy && SelectedCandidate is not null);
        CancelCommand = new RelayCommand(() => { generationCancellation?.Cancel(); gridDetectionCancellation?.Cancel(); }, () => CanCancelOperation);
        ResetGridCommand = new RelayCommand(ResetGrid, () => SelectedCandidate is not null && !IsBusy);
        AutoGridCommand = new AsyncCommand(DetectGridAsync, CanDetectGrid);
        ManualGridCommand = new RelayCommand(UseManualGrid, () => DetectedGrid is not null && !IsBusy);
        SaveSettingsCommand = new RelayCommand(SaveSettings, () => !IsBusy);
        RestorePromptCommand = new RelayCommand(() => Settings.PromptTemplate = ApiSettings.DefaultPromptTemplate, () => !IsBusy);
        TestConnectionCommand = new AsyncCommand(TestConnectionAsync, () => !IsBusy && !IsGridDetecting);
    }

    public SettingsViewModel Settings { get; }
    public ObservableCollection<SourceCandidate> Candidates { get; } = [];
    public ObservableCollection<PaletteEntry> Palette { get; } = [];
    public int[] ZoomLevels { get; } = [1, 2, 4, 6, 8, 12, 16, 24, 32];
    public ObservableCollection<PaletteChoice> PaletteChoices { get; } =
    [
        new(-1, "自动（16 / 24 色）"), new(0, "关闭（原始取色）"),
        new(8, "8 色"), new(12, "12 色"), new(16, "16 色"), new(24, "24 色"),
        new(32, "32 色"), new(48, "48 色"), new(64, "64 色")
    ];
    public IReadOnlyList<TextureFitChoice> TextureFitChoices { get; } =
    [
        new(TextureFitMode.PreservePixels, "保留像素并透明补边"),
        new(TextureFitMode.FitCanvas, "等比缩放至画布")
    ];
    public AsyncCommand GenerateCommand { get; }
    public AsyncCommand ImportCommand { get; }
    public AsyncCommand OpenSessionCommand { get; }
    public AsyncCommand SaveTextureCommand { get; }
    public AsyncCommand SaveBundleCommand { get; }
    public AsyncCommand SaveSourceCommand { get; }
    public AsyncCommand TestConnectionCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ResetGridCommand { get; }
    public AsyncCommand AutoGridCommand { get; }
    public RelayCommand ManualGridCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand RestorePromptCommand { get; }

    public string ItemName
    {
        get => itemName;
        set { if (Set(ref itemName, value)) { Raise(nameof(ExpandedPrompt)); Raise(nameof(SourcePrompt)); GenerateCommand.Refresh(); } }
    }
    public int TargetSize
    {
        get => targetSize;
        set
        {
            if (value is not (16 or 32)) return;
            if (Set(ref targetSize, value))
            {
                ResultZoom = value == 16 ? 16 : 8;
                Raise(nameof(ExpandedPrompt)); Raise(nameof(SourcePrompt)); Raise(nameof(GridSummary)); Raise(nameof(FitSummary));
                ScheduleSampling();
            }
        }
    }
    public double RegionX { get => regionX; set { if (double.IsFinite(value) && Set(ref regionX, Math.Clamp(value, -8192, 8192))) SamplingChanged(); } }
    public double RegionY { get => regionY; set { if (double.IsFinite(value) && Set(ref regionY, Math.Clamp(value, -8192, 8192))) SamplingChanged(); } }
    public double RegionSide { get => regionSide; set { if (double.IsFinite(value) && Set(ref regionSide, Math.Clamp(value, 1, 16384))) SamplingChanged(); } }
    public GridGeometry? DetectedGrid
    {
        get => detectedGrid;
        private set
        {
            if (!Set(ref detectedGrid, value)) return;
            Raise(nameof(IsAutoGridActive)); Raise(nameof(CanEditGrid)); Raise(nameof(GridSummary)); Raise(nameof(FitSummary));
            ManualGridCommand?.Refresh();
            ScheduleSampling();
        }
    }
    public TextureFitMode FitMode
    {
        get => fitMode;
        set { if (Enum.IsDefined(value) && Set(ref fitMode, value)) { Raise(nameof(FitSummary)); ScheduleSampling(); } }
    }
    public string FitSummary => DetectedGrid is not { } grid ? "" :
        Math.Max(grid.Columns, grid.Rows) > TargetSize ? $"原生 {grid.Columns} × {grid.Rows} 格按面积多数色缩小，细节可能合并。" :
        FitMode == TextureFitMode.PreservePixels ? "保持原生像素大小，空余区域透明补边。" : "等比缩放至目标画布，空余区域透明补边。";
    public double SampleRatio { get => sampleRatio; set { if (double.IsFinite(value) && Set(ref sampleRatio, Math.Clamp(value, .1, 1))) ScheduleSampling(); } }
    public double AlphaThreshold { get => alphaThreshold; set { if (double.IsFinite(value) && Set(ref alphaThreshold, Math.Clamp(value, .01, 1))) ScheduleSampling(); } }
    public int PaletteColors
    {
        get => paletteColors;
        set
        {
            if (value != -1 && value != 0 && value is < 2 or > 256) return;
            if (!PaletteChoices.Any(choice => choice.Value == value)) PaletteChoices.Add(new(value, $"{value} 色"));
            if (Set(ref paletteColors, value)) ScheduleSampling();
        }
    }
    public int EffectivePaletteColors => PaletteColors == -1 ? (TargetSize == 16 ? 16 : 24) : PaletteColors;
    public string PaletteSummary => resultImage is null ? "" : $"原取色 {originalColorCount} 色 → 输出 {reducedColorCount} 色";
    public bool ShowGrid { get => showGrid; set => Set(ref showGrid, value); }
    public bool ShowSampleArea { get => showSampleArea; set => Set(ref showSampleArea, value); }
    public bool ShowPixelGrid { get => showPixelGrid; set => Set(ref showPixelGrid, value); }
    public int ResultZoom { get => resultZoom; set => Set(ref resultZoom, value); }
    public bool IsBusy { get => isBusy; private set { if (Set(ref isBusy, value)) { Raise(nameof(CanEditGrid)); RefreshCommands(); } } }
    public bool CanCancelOperation => generationCancellation is not null || gridDetectionCancellation is not null;
    public bool IsSampling { get => isSampling; private set { if (Set(ref isSampling, value)) RefreshCommands(); } }
    public bool IsGridDetecting { get => isGridDetecting; private set { if (Set(ref isGridDetecting, value)) { Raise(nameof(CanEditGrid)); Raise(nameof(CanCancelOperation)); RefreshCommands(); } } }
    public bool IsAutoGridActive => DetectedGrid is not null;
    public bool CanEditGrid => !IsBusy && !IsGridDetecting && !IsAutoGridActive;
    public double? GridConfidence { get => gridConfidence; private set { if (Set(ref gridConfidence, value)) Raise(nameof(GridSummary)); } }
    public string GridDetectionMessage { get => gridDetectionMessage; private set => Set(ref gridDetectionMessage, value); }
    public bool IsPartialPreview { get => isPartialPreview; private set => Set(ref isPartialPreview, value); }
    public string StatusText { get => statusText; private set => Set(ref statusText, value); }
    public string ErrorText { get => errorText; private set { Set(ref errorText, value); Raise(nameof(HasError)); } }
    public string WarningText { get => warningText; private set { Set(ref warningText, value); Raise(nameof(HasWarning)); } }
    public string PixelStatus { get => pixelStatus; set => Set(ref pixelStatus, value); }
    public string SettingsStatus { get => settingsStatus; private set => Set(ref settingsStatus, value); }
    public bool HasError => ErrorText.Length > 0;
    public bool HasWarning => WarningText.Length > 0;
    public bool HasSource => DisplaySource is not null;
    public bool HasResult => ResultBitmap is not null;
    public bool HasCandidates => Candidates.Count > 1;
    public string GridSummary => DetectedGrid is { } grid
        ? $"自动网格 {grid.Columns} × {grid.Rows} 格 → {TargetSize} × {TargetSize}" +
            (GridConfidence is { } confidence ? $"  ·  边界匹配度 {confidence:P0}" : "  ·  已恢复")
        : $"手动网格 {TargetSize} × {TargetSize}  ·  格距 {RegionSide / TargetSize:0.##} px";
    public string ResultSummary => resultImage is null ? "尚无结果" : DetectedGrid is { } grid
        ? $"{resultImage.Width} × {resultImage.Height} px  ·  原生 {grid.Columns} × {grid.Rows} 格  ·  {Palette.Count} 色"
        : $"{resultImage.Width} × {resultImage.Height} px  ·  {Palette.Count} 色";
    public string SourceSummary => SelectedCandidate is null ? "原图" : $"原图  {SelectedCandidate.Image.Width} × {SelectedCandidate.Image.Height} px";
    public string SourcePrompt => string.IsNullOrEmpty(SelectedCandidate?.Prompt) ? ExpandedPrompt : SelectedCandidate.Prompt;
    public string UsageText => SelectedCandidate?.UsageJson ?? "";
    public string ExpandedPrompt
    {
        get
        {
            try { return PromptService.Expand(Settings.PromptTemplate, string.IsNullOrWhiteSpace(ItemName) ? "钻石剑" : ItemName.Trim(), TargetSize, Settings.Size); }
            catch (Exception error) { return error.Message; }
        }
    }
    public BitmapSource? DisplaySource { get => displaySource; private set { Set(ref displaySource, value); Raise(nameof(HasSource)); } }
    public BitmapSource? ResultBitmap { get => resultBitmap; private set { Set(ref resultBitmap, value); Raise(nameof(HasResult)); } }
    public SourceCandidate? SelectedCandidate
    {
        get => selectedCandidate;
        set
        {
            if (!Set(ref selectedCandidate, value)) return;
            samplingCancellation?.Cancel();
            gridDetectionCancellation?.Cancel();
            detectedGrid = null;
            gridConfidence = null;
            gridDetectionMessage = "自动识别尚未运行";
            Raise(nameof(DetectedGrid)); Raise(nameof(GridConfidence)); Raise(nameof(GridDetectionMessage));
            Raise(nameof(IsAutoGridActive)); Raise(nameof(CanEditGrid)); Raise(nameof(FitSummary)); Raise(nameof(GridSummary));
            resultImage = null;
            rawResultImage = null;
            sampledSource = null;
            sampledOptions = null;
            ResultBitmap = null;
            Palette.Clear();
            Raise(nameof(ResultSummary));
            Raise(nameof(PaletteSummary));
            IsPartialPreview = false;
            DisplaySource = value?.Bitmap;
            Raise(nameof(SourceSummary)); Raise(nameof(SourcePrompt)); Raise(nameof(UsageText));
            var alphaWarning = value is not null && !HasTransparentPixel(value.Image)
                ? "原图没有透明像素，背景会保留在贴图中。" : "";
            WarningText = string.Join(" ", new[] { value?.Warning, alphaWarning }.Where(x => !string.IsNullOrEmpty(x)));
            ResetGrid();
            RefreshCommands();
        }
    }

    private bool CanExport() => !IsBusy && !IsSampling && !IsGridDetecting && resultImage is not null && SelectedCandidate is not null;
    private void SamplingChanged()
    {
        gridDetectionCancellation?.Cancel();
        if (DetectedGrid is not null)
        {
            detectedGrid = null;
            GridConfidence = null;
            GridDetectionMessage = "已切换到手动均匀网格";
            Raise(nameof(DetectedGrid)); Raise(nameof(IsAutoGridActive)); Raise(nameof(CanEditGrid)); Raise(nameof(FitSummary));
            ManualGridCommand.Refresh();
        }
        Raise(nameof(GridSummary));
        ScheduleSampling();
    }
    public GridSamplingOptions SamplingOptions() => new()
    {
        TargetSize = TargetSize, X = RegionX, Y = RegionY, Side = RegionSide,
        SampleRatio = SampleRatio, AlphaThreshold = AlphaThreshold,
        DetectedGrid = DetectedGrid, FitMode = FitMode
    };

    private void ResetGrid()
    {
        if (SelectedCandidate is not { } candidate) return;
        gridDetectionCancellation?.Cancel();
        DetectedGrid = null;
        GridConfidence = null;
        GridDetectionMessage = "已重置为手动均匀网格";
        RegionSide = Math.Min(candidate.Image.Width, candidate.Image.Height);
        RegionX = (candidate.Image.Width - RegionSide) / 2;
        RegionY = (candidate.Image.Height - RegionSide) / 2;
        ScheduleSampling();
    }

    private bool CanDetectGrid() => SelectedCandidate is not null && !IsBusy && !IsGridDetecting;

    private async Task DetectGridAsync()
    {
        if (SelectedCandidate is not { } source) return;
        gridDetectionCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        gridDetectionCancellation = cancellation;
        IsGridDetecting = true;
        GridDetectionMessage = "正在分析原图中的重复边界…";
        StatusText = "正在自动识别网格";
        try
        {
            var result = await Task.Run(() => AutomaticGridDetector.Detect(source.Image, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested || disposed || !ReferenceEquals(SelectedCandidate, source)) return;
            if (result.Grid is null)
            {
                GridDetectionMessage = result.Message;
                StatusText = "未能可靠识别网格，当前取色结果保持不变";
                return;
            }

            GridConfidence = result.Confidence;
            GridDetectionMessage = result.Message;
            DetectedGrid = result.Grid;
            StatusText = $"已识别原图逻辑网格 {result.Grid.Columns} × {result.Grid.Rows}";
        }
        catch (OperationCanceledException)
        {
            if (!disposed && ReferenceEquals(SelectedCandidate, source))
            {
                GridDetectionMessage = "已停止自动识别，当前网格保持不变";
                StatusText = "已停止自动识别";
            }
        }
        catch (Exception error)
        {
            if (cancellation.IsCancellationRequested || disposed || !ReferenceEquals(gridDetectionCancellation, cancellation)) return;
            GridDetectionMessage = "网格识别失败：" + error.Message;
            StatusText = "网格识别失败";
        }
        finally
        {
            if (ReferenceEquals(gridDetectionCancellation, cancellation)) gridDetectionCancellation = null;
            IsGridDetecting = false;
        }
    }

    private void UseManualGrid()
    {
        gridDetectionCancellation?.Cancel();
        DetectedGrid = null;
        GridConfidence = null;
        GridDetectionMessage = "已切换到手动均匀网格";
        StatusText = "已切换到手动均匀网格";
        Raise(nameof(CanEditGrid));
        ManualGridCommand.Refresh();
    }

    private async void ScheduleSampling()
    {
        samplingCancellation?.Cancel();
        if (disposed || SelectedCandidate is null) return;
        var cancellation = new CancellationTokenSource();
        samplingCancellation = cancellation;
        var source = SelectedCandidate.Image;
        var options = SamplingOptions();
        var limit = EffectivePaletteColors;
        var cached = ReferenceEquals(sampledSource, source) && sampledOptions == options ? rawResultImage : null;
        IsSampling = true;
        try
        {
            await Task.Delay(90, cancellation.Token);
            var processed = await Task.Run(() =>
            {
                var raw = cached ?? GridSampler.Sample(source, options, cancellation.Token);
                return (Raw: raw, Result: PaletteReducer.Reduce(raw, limit, cancellation.Token));
            }, cancellation.Token);
            if (cancellation.IsCancellationRequested || disposed) return;
            rawResultImage = processed.Raw;
            sampledSource = source;
            sampledOptions = options;
            var image = processed.Result;
            resultImage = image;
            originalColorCount = PaletteReducer.CountColors(processed.Raw);
            reducedColorCount = PaletteReducer.CountColors(image);
            ResultBitmap = BitmapService.ToBitmap(image);
            UpdatePalette(image);
            Raise(nameof(ResultSummary));
            Raise(nameof(PaletteSummary));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (cancellation.IsCancellationRequested || disposed || !ReferenceEquals(samplingCancellation, cancellation)) return;
            resultImage = null;
            ResultBitmap = null;
            Palette.Clear();
            Raise(nameof(ResultSummary));
            Raise(nameof(PaletteSummary));
            SetError("取色失败", error);
        }
        finally
        {
            if (ReferenceEquals(samplingCancellation, cancellation))
            {
                samplingCancellation = null;
                IsSampling = false;
            }
            cancellation.Dispose();
        }
    }

    private async Task GenerateAsync()
    {
        ErrorText = "";
        var options = Settings.Snapshot();
        string prompt;
        try
        {
            OpenAiImageClient.Validate(options);
            prompt = PromptService.Expand(options.PromptTemplate, ItemName.Trim(), TargetSize, options.Size);
        }
        catch (Exception error) { SetError("请检查生成设置", error); return; }
        IsBusy = true;
        StatusText = "正在生成…";
        var cancellation = new CancellationTokenSource();
        generationCancellation = cancellation;
        Raise(nameof(CanCancelOperation)); CancelCommand.Refresh();
        try
        {
            var progress = new Progress<GenerationProgress>(update =>
            {
                if (disposed || !IsBusy || !ReferenceEquals(generationCancellation, cancellation) || cancellation.IsCancellationRequested) return;
                StatusText = update.Message;
                if (update.PreviewImage is not null)
                {
                    try { DisplaySource = BitmapService.ToBitmap(BitmapService.Decode(update.PreviewImage)); IsPartialPreview = true; }
                    catch { /* A partial preview must not discard the eventual final image. */ }
                }
            });
            var generated = await client.GenerateAsync(options, prompt, progress, cancellation.Token);
            var candidates = new List<SourceCandidate>();
            foreach (var bytes in generated.Images)
            {
                var decoded = await Task.Run(() => BitmapService.Decode(bytes), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                var recordedSettings = options.Clone();
                recordedSettings.ApiKey = "";
                candidates.Add(new SourceCandidate($"候选 {candidates.Count + 1}", bytes, decoded, BitmapService.ToBitmap(decoded), prompt, recordedSettings, generated.UsageJson, generated.Warning));
            }
            cancellation.Token.ThrowIfCancellationRequested();
            Candidates.Clear();
            foreach (var candidate in candidates) Candidates.Add(candidate);
            SelectedCandidate = Candidates[0];
            generationCancellation = null;
            Raise(nameof(CanCancelOperation));
            CancelCommand.Refresh();
            await DetectGridAsync();
            Raise(nameof(HasCandidates));
            StatusText = DetectedGrid is { } grid
                ? $"已生成 {candidates.Count} 张；识别到原生 {grid.Columns} × {grid.Rows} 格，已适配 {TargetSize} × {TargetSize} 输出"
                : GridDetectionMessage.StartsWith("已停止", StringComparison.Ordinal)
                    ? "图片已生成；自动识别已停止，手动取色结果仍可导出"
                : $"已生成 {candidates.Count} 张；未识别到可靠网格，当前按手动网格取色";
        }
        catch (OperationCanceledException) { StatusText = "已停止等待；服务端已开始的请求可能继续计费。"; }
        catch (Exception error) { SetError("生成失败", error); StatusText = "生成失败"; }
        finally
        {
            IsPartialPreview = false;
            DisplaySource = SelectedCandidate?.Bitmap;
            cancellation.Dispose();
            if (ReferenceEquals(generationCancellation, cancellation)) generationCancellation = null;
            Raise(nameof(CanCancelOperation));
            IsBusy = false;
        }
    }

    private async Task ImportAsync()
    {
        var dialog = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp|所有文件|*.*" };
        if (dialog.ShowDialog() == true) await LoadSourceFileAsync(dialog.FileName);
    }

    public async Task LoadSourceFileAsync(string path)
    {
        if (IsBusy || disposed) return;
        IsBusy = true;
        ErrorText = "";
        try
        {
            if (new FileInfo(path).Length > BitmapService.MaximumEncodedByteCount) throw new InvalidDataException("图片文件过大。");
            var bytes = await File.ReadAllBytesAsync(path);
            var image = await Task.Run(() => BitmapService.Decode(bytes));
            if (disposed) return;
            var candidate = new SourceCandidate(Path.GetFileName(path), bytes, image, BitmapService.ToBitmap(image), "", null, null);
            Candidates.Clear(); Candidates.Add(candidate);
            SelectedCandidate = candidate;
            Raise(nameof(HasCandidates));
            if (string.IsNullOrWhiteSpace(ItemName)) ItemName = Path.GetFileNameWithoutExtension(path);
            StatusText = "已导入原图";
        }
        catch (Exception error) { SetError("导入失败", error); }
        finally { IsBusy = false; }
    }

    private async Task OpenSessionAsync()
    {
        var dialog = new OpenFileDialog { Filter = "贴图参数|*.texture.json" };
        if (dialog.ShowDialog() != true) return;
        await LoadSessionFileAsync(dialog.FileName);
    }

    public async Task LoadSessionFileAsync(string path)
    {
        if (IsBusy || IsGridDetecting || disposed) return;
        IsBusy = true;
        ErrorText = "";
        try
        {
            var (session, bytes) = await TextureExportService.LoadBundleAsync(path);
            var image = await Task.Run(() => BitmapService.Decode(bytes));
            // Validate the saved sampling options before changing the active document.
            await Task.Run(() => PaletteReducer.Reduce(GridSampler.Sample(image, session.Grid), session.PaletteColors));
            if (disposed) return;
            var candidate = new SourceCandidate(session.ItemName, bytes, image, BitmapService.ToBitmap(image), session.Prompt, session.Generation, session.UsageJson);
            Candidates.Clear(); Candidates.Add(candidate); SelectedCandidate = candidate;
            ItemName = session.ItemName;
            TargetSize = session.Grid.TargetSize;
            RegionX = session.Grid.X; RegionY = session.Grid.Y; RegionSide = session.Grid.Side;
            SampleRatio = session.Grid.SampleRatio; AlphaThreshold = session.Grid.AlphaThreshold;
            FitMode = session.Grid.FitMode;
            if (session.Grid.DetectedGrid is { } restoredGrid)
            {
                GridConfidence = null;
                GridDetectionMessage = $"已从参数恢复 {restoredGrid.Columns} × {restoredGrid.Rows} 格网格";
                DetectedGrid = restoredGrid;
            }
            PaletteColors = session.AutomaticPalette ? -1 : session.PaletteColors;
            Raise(nameof(HasCandidates));
            StatusText = "已恢复原图和取色参数";
        }
        catch (Exception error) { SetError("打开参数失败", error); }
        finally { IsBusy = false; }
    }

    private async Task ExportAsync(bool bundle)
    {
        if (resultImage is null || SelectedCandidate is null) return;
        var dialog = new SaveFileDialog { Filter = "PNG 贴图|*.png", FileName = SafeName() + $"_{TargetSize}x{TargetSize}.png", AddExtension = true };
        if (dialog.ShowDialog() != true) return;
        var image = resultImage;
        var source = SelectedCandidate;
        var session = new TextureSession
        {
            ItemName = ItemName, Prompt = source.Prompt, Generation = source.Settings,
            UsageJson = source.UsageJson, Grid = SamplingOptions(), PaletteColors = EffectivePaletteColors,
            AutomaticPalette = PaletteColors == -1
        };
        try
        {
            if (bundle) await TextureExportService.SaveBundleAsync(dialog.FileName, source.Bytes, image, session);
            else await TextureExportService.WriteAtomicAsync(dialog.FileName, BitmapService.EncodePng(image));
            StatusText = bundle ? "已保存贴图、原图和参数" : "已导出 PNG 贴图";
        }
        catch (Exception error) { SetError("导出失败", error); }
    }

    private async Task SaveSourceAsync()
    {
        if (SelectedCandidate is not { } source) return;
        var ext = TextureExportService.SourceExtension(source.Bytes);
        var dialog = new SaveFileDialog { Filter = $"原始图片|*{ext}", FileName = SafeName() + ".source" + ext };
        if (dialog.ShowDialog() != true) return;
        try { await TextureExportService.WriteAtomicAsync(dialog.FileName, source.Bytes); StatusText = "已保存原图"; }
        catch (Exception error) { SetError("保存原图失败", error); }
    }

    private void SaveSettings()
    {
        try
        {
            var data = Settings.Snapshot();
            // Saving an empty key is useful for local-only image processing.
            var validation = data.Clone();
            if (string.IsNullOrWhiteSpace(validation.ApiKey)) validation.ApiKey = "local-validation";
            OpenAiImageClient.Validate(validation);
            PromptService.Expand(data.PromptTemplate, "钻石剑", TargetSize, data.Size);
            settingsStore.Save(data);
            SettingsStatus = "设置已保存";
            ErrorText = "";
        }
        catch (Exception error) { SettingsStatus = "设置未保存"; SetError("保存设置失败", error); }
    }

    private async Task TestConnectionAsync()
    {
        IsBusy = true;
        ErrorText = "";
        generationCancellation = new CancellationTokenSource();
        Raise(nameof(CanCancelOperation)); CancelCommand.Refresh();
        SettingsStatus = "正在验证连接…";
        try
        {
            await client.TestConnectionAsync(Settings.Snapshot(), generationCancellation.Token);
            SettingsStatus = "连接与认证通过；生图权限以生成请求为准。";
        }
        catch (OperationCanceledException) { SettingsStatus = "连接测试已取消"; }
        catch (Exception error) { SettingsStatus = "连接测试失败"; SetError("连接测试失败", error); }
        finally { generationCancellation.Dispose(); generationCancellation = null; Raise(nameof(CanCancelOperation)); IsBusy = false; }
    }

    private void UpdatePalette(RgbaImage image)
    {
        var counts = new Dictionary<uint, int>();
        for (var i = 0; i < image.Pixels.Length; i += 4)
        {
            var p = image.Pixels;
            var color = ((uint)p[i] << 24) | ((uint)p[i + 1] << 16) | ((uint)p[i + 2] << 8) | p[i + 3];
            counts[color] = counts.GetValueOrDefault(color) + 1;
        }
        Palette.Clear();
        foreach (var (color, count) in counts.OrderByDescending(x => x.Value).ThenBy(x => x.Key))
        {
            var r = (byte)(color >> 24); var g = (byte)(color >> 16); var b = (byte)(color >> 8); var a = (byte)color;
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze();
            Palette.Add(new PaletteEntry(a == 0 ? "透明" : $"#{r:X2}{g:X2}{b:X2}", $"RGBA {r}, {g}, {b}, {a}", count, brush));
        }
    }

    private static bool HasTransparentPixel(RgbaImage image)
    {
        for (var i = 3; i < image.Pixels.Length; i += 4) if (image.Pixels[i] < 255) return true;
        return false;
    }

    private string SafeName()
    {
        var name = string.IsNullOrWhiteSpace(ItemName) ? "texture" : ItemName.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        name = name.TrimEnd('.', ' ');
        return name.Length == 0 ? "texture" : name[..Math.Min(name.Length, 80)];
    }

    private void SetError(string prefix, Exception error)
    {
        var message = error.Message;
        if (!string.IsNullOrEmpty(Settings.ApiKey)) message = message.Replace(Settings.ApiKey, "[redacted]", StringComparison.Ordinal);
        ErrorText = prefix + "：" + message;
    }

    private void RefreshCommands()
    {
        GenerateCommand?.Refresh(); ImportCommand?.Refresh(); OpenSessionCommand?.Refresh();
        SaveTextureCommand?.Refresh(); SaveBundleCommand?.Refresh(); SaveSourceCommand?.Refresh();
        CancelCommand?.Refresh(); ResetGridCommand?.Refresh(); AutoGridCommand?.Refresh(); ManualGridCommand?.Refresh();
        SaveSettingsCommand?.Refresh();
        RestorePromptCommand?.Refresh(); TestConnectionCommand?.Refresh();
    }

    public void Dispose()
    {
        disposed = true;
        generationCancellation?.Cancel();
        samplingCancellation?.Cancel();
        gridDetectionCancellation?.Cancel();
        if (client is IDisposable disposable) disposable.Dispose();
    }
}
