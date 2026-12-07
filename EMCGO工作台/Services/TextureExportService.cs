using System.IO;
using System.Text.Json;
using Emcgo.Generation;
using Emcgo.Imaging;

namespace Emcgo.Services;

public sealed record TextureSession
{
    public int Version { get; init; } = 2;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public string ItemName { get; init; } = "";
    public string Prompt { get; init; } = "";
    public string SourceFile { get; init; } = "";
    public string TextureFile { get; init; } = "";
    public ApiSettings? Generation { get; init; }
    public string? UsageJson { get; init; }
    public GridSamplingOptions Grid { get; init; } = new();
    public int PaletteColors { get; init; }
    public bool AutomaticPalette { get; init; }
}

public static class TextureExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string SourceExtension(byte[] bytes)
    {
        if (bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
        if (bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216) return ".jpg";
        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return ".png";
        return ".bmp";
    }

    public static async Task SaveBundleAsync(string pngPath, byte[] source, RgbaImage texture, TextureSession session)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(pngPath))!;
        var stem = Path.GetFileNameWithoutExtension(pngPath);
        // Unique source names keep a previous session readable if a later save fails.
        var sourceName = $"{stem}.source-{Guid.NewGuid():N}{SourceExtension(source)}";
        var sourcePath = Path.Combine(directory, sourceName);
        var metadataPath = Path.Combine(directory, stem + ".texture.json");
        var cleanSettings = session.Generation?.Clone();
        if (cleanSettings is not null) cleanSettings.ApiKey = "";
        var document = session with
        {
            Version = 2,
            SourceFile = sourceName,
            TextureFile = Path.GetFileName(pngPath),
            Generation = cleanSettings
        };
        await WriteAtomicAsync(sourcePath, source);
        await WriteAtomicAsync(pngPath, BitmapService.EncodePng(texture));
        await WriteAtomicAsync(metadataPath, JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions));
    }

    public static async Task<(TextureSession Session, byte[] Source)> LoadBundleAsync(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("参数文件过大。");
        var session = JsonSerializer.Deserialize<TextureSession>(await File.ReadAllTextAsync(path), JsonOptions)
            ?? throw new InvalidDataException("参数文件为空。");
        if (session.Version is not (1 or 2) || string.IsNullOrWhiteSpace(session.SourceFile) ||
            session.SourceFile != Path.GetFileName(session.SourceFile))
            throw new InvalidDataException("参数文件版本或原图路径无效。");
        if (session.Grid is null || (session.Version == 1 && session.Grid.DetectedGrid is not null))
            throw new InvalidDataException("参数文件的网格数据与版本不匹配。");
        try { GridSampler.ValidateOptions(session.Grid); }
        catch (ArgumentException error) { throw new InvalidDataException("参数文件的取色设置无效。", error); }
        if (session.PaletteColors != 0 && session.PaletteColors is < 2 or > 256)
            throw new InvalidDataException("参数文件的调色板色数无效。");
        var sourcePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, session.SourceFile);
        if (new FileInfo(sourcePath).Length > BitmapService.MaximumEncodedByteCount)
            throw new InvalidDataException("原图文件过大。");
        return (session, await File.ReadAllBytesAsync(sourcePath));
    }

    public static async Task WriteAtomicAsync(string path, byte[] bytes)
    {
        var temp = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
