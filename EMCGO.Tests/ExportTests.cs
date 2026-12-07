using System.IO;
using System.Text.Json;
using Emcgo.Generation;
using Emcgo.Imaging;
using Emcgo.Services;

namespace Emcgo.Tests;

internal static class ExportTests
{
    public static async Task RunAsync()
    {
        string testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Emcgo.Tests"));
        string directory = Path.Combine(testRoot, "exports-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await RoundTripsBundleAsync(directory, 16);
            await RoundTripsBundleAsync(directory, 32);
            await ReplacesBundleWithoutChangingPreviousSourceAsync(directory);
            await RejectsInvalidSessionsAsync(directory);
            await RejectsOversizedFilesAsync(directory);
            await ReplacesFilesAtomicallyAsync(directory);
            await RoundTripsPaletteAsync(directory);
        }
        finally
        {
            string fullDirectory = Path.GetFullPath(directory);
            if (!fullDirectory.StartsWith(testRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The test directory is outside its temporary root.");
            if (Directory.Exists(fullDirectory)) Directory.Delete(fullDirectory, recursive: true);
        }
    }

    private static async Task RoundTripsBundleAsync(string directory, int size)
    {
        const string apiKey = "export-test-key-must-never-appear";
        RgbaImage sourceImage = CreateImage(64, 80);
        byte[] sourceBytes = BitmapService.EncodePng(sourceImage);
        RgbaImage texture = CreateImage(size, size);
        var settings = new ApiSettings
        {
            ApiKey = apiKey,
            BaseUrl = "https://images.example.test/v1",
            Model = "saved-generation-model",
            Size = "1024x1024",
            Quality = "high",
            Count = 2,
            Background = "transparent",
            OutputFormat = "png",
            Stream = true,
            PartialImages = 2,
            TimeoutSeconds = 240,
            PromptTemplate = "item={item_name}; grid={grid_size}; cell={cell_size}"
        };
        var session = new TextureSession
        {
            CreatedAt = new DateTimeOffset(2026, 11, 1, 12, 34, 56, TimeSpan.FromHours(8)),
            ItemName = "iron sword",
            Prompt = $"one iron sword on a {size} by {size} grid",
            Generation = settings,
            UsageJson = "{\"input_tokens\":42,\"output_tokens\":100}",
            Grid = new GridSamplingOptions
            {
                TargetSize = size,
                X = 2.25,
                Y = 7.75,
                Side = 48.5,
                SampleRatio = 0.65,
                AlphaThreshold = 0.42
            }
        };
        string texturePath = Path.Combine(directory, $"iron_sword_{size}.png");
        string metadataPath = Path.Combine(directory, $"iron_sword_{size}.texture.json");

        await TextureExportService.SaveBundleAsync(texturePath, sourceBytes, texture, session);
        Check.True(File.Exists(texturePath), $"The {size}px texture PNG is saved");
        Check.True(File.Exists(metadataPath), "The bundle metadata is saved next to the texture");

        byte[] encodedTexture = await File.ReadAllBytesAsync(texturePath);
        Check.Equal(".png", TextureExportService.SourceExtension(encodedTexture), "The texture is an actual PNG");
        RgbaImage decodedTexture = BitmapService.Decode(encodedTexture);
        Check.Equal(size, decodedTexture.Width, "Export width is the logical texture size");
        Check.Equal(size, decodedTexture.Height, "Export height is the logical texture size");
        Check.True(texture.Pixels.SequenceEqual(decodedTexture.Pixels), "Export retains every RGBA pixel");
        Check.Equal((byte)0, decodedTexture.Pixels[3], "Export keeps fully transparent pixels");
        Check.Equal((byte)128, decodedTexture.Pixels[7], "Export keeps straight partial alpha");

        string metadata = await File.ReadAllTextAsync(metadataPath);
        Check.True(!metadata.Contains(apiKey, StringComparison.Ordinal), "The API key value is absent from metadata");
        using (JsonDocument json = JsonDocument.Parse(metadata))
        {
            Check.True(!json.RootElement.GetProperty("Generation").TryGetProperty("ApiKey", out _),
                "The API key property is absent from metadata");
        }

        var loaded = await TextureExportService.LoadBundleAsync(metadataPath);
        Check.Equal(session.Version, loaded.Session.Version, "Session version round trip");
        Check.Equal(session.CreatedAt, loaded.Session.CreatedAt, "Creation time round trip");
        Check.Equal(session.ItemName, loaded.Session.ItemName, "Item name round trip");
        Check.Equal(session.Prompt, loaded.Session.Prompt, "Expanded prompt round trip");
        Check.Equal(session.Grid, loaded.Session.Grid, "Fractional ROI and sampling settings round trip");
        Check.Equal(session.UsageJson, loaded.Session.UsageJson, "Usage metadata round trip");
        Check.Equal(Path.GetFileName(texturePath), loaded.Session.TextureFile, "Texture path is relative to the bundle");
        Check.Equal(Path.GetFileName(loaded.Session.SourceFile), loaded.Session.SourceFile,
            "Source path is a filename within the bundle");
        Check.Equal(".png", Path.GetExtension(loaded.Session.SourceFile), "Source keeps its encoded file format");
        Check.True(sourceBytes.SequenceEqual(loaded.Source), "Source bytes round trip without re-encoding");
        Check.True(sourceImage.Pixels.SequenceEqual(BitmapService.Decode(loaded.Source).Pixels),
            "The saved source remains independently decodable");
        Check.True(loaded.Session.Generation is not null, "Generation settings are included in the bundle");
        Check.Equal(settings.Model, loaded.Session.Generation!.Model, "The original generation model is retained");
        Check.Equal(settings.BaseUrl, loaded.Session.Generation.BaseUrl, "The original API base URL is retained");
        Check.Equal(settings.PromptTemplate, loaded.Session.Generation.PromptTemplate, "The generation template is retained");
        Check.Equal(settings.TimeoutSeconds, loaded.Session.Generation.TimeoutSeconds, "The generation timeout is retained");
        Check.Equal(settings.Count, loaded.Session.Generation.Count, "The generation count is retained");
        Check.Equal(settings.Stream, loaded.Session.Generation.Stream, "The streaming setting is retained");
        Check.Equal(settings.PartialImages, loaded.Session.Generation.PartialImages, "The partial preview setting is retained");
        Check.Equal("", loaded.Session.Generation.ApiKey, "Loading metadata cannot restore a secret");
        Check.Equal(apiKey, settings.ApiKey, "Saving a bundle does not clear the caller's API key");
        Check.Equal("", session.SourceFile, "Saving does not mutate the caller's session paths");
        Check.True(!Directory.EnumerateFiles(directory, "*.tmp").Any(), "Successful export leaves no temporary files");
    }

    private static async Task ReplacesBundleWithoutChangingPreviousSourceAsync(string directory)
    {
        string texturePath = Path.Combine(directory, "replacement.png");
        string metadataPath = Path.Combine(directory, "replacement.texture.json");
        byte[] firstSource = BitmapService.EncodePng(CreateImage(48, 48));
        byte[] secondSource = BitmapService.EncodePng(CreateImage(64, 64));
        RgbaImage firstTexture = CreateImage(16, 16);
        RgbaImage secondTexture = CreateImage(32, 32);

        await TextureExportService.SaveBundleAsync(texturePath, firstSource, firstTexture,
            new TextureSession { ItemName = "first", Grid = new GridSamplingOptions { TargetSize = 16 } });
        var first = await TextureExportService.LoadBundleAsync(metadataPath);
        await TextureExportService.SaveBundleAsync(texturePath, secondSource, secondTexture,
            new TextureSession { ItemName = "second", Grid = new GridSamplingOptions { TargetSize = 32 } });
        var second = await TextureExportService.LoadBundleAsync(metadataPath);

        Check.Equal("second", second.Session.ItemName, "Replacing a bundle publishes the new metadata");
        Check.Equal(32, BitmapService.Decode(await File.ReadAllBytesAsync(texturePath)).Width,
            "Replacing a bundle updates the exported texture");
        Check.True(secondSource.SequenceEqual(second.Source), "Replacing a bundle points to the new source");
        Check.True(first.Session.SourceFile != second.Session.SourceFile, "Each bundle write uses a new source filename");
        byte[] retainedSource = await File.ReadAllBytesAsync(Path.Combine(directory, first.Session.SourceFile));
        Check.True(firstSource.SequenceEqual(retainedSource),
            "Replacing a bundle does not overwrite a source referenced by previous metadata");
    }

    private static async Task RejectsInvalidSessionsAsync(string directory)
    {
        string metadataPath = Path.Combine(directory, "invalid.texture.json");
        string sourcePath = Path.Combine(directory, "valid-source.png");
        await File.WriteAllBytesAsync(sourcePath, BitmapService.EncodePng(CreateImage(16, 16)));
        var valid = new TextureSession { SourceFile = Path.GetFileName(sourcePath) };

        foreach (int version in new[] { 0, 3, int.MaxValue })
        {
            await WriteSessionAsync(metadataPath, valid with { Version = version });
            await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(metadataPath),
                "An unsupported session version is rejected before opening its source");
        }

        foreach (string source in new[]
        {
            "", " ", "../outside.png", "..\\outside.png", "nested/source.png", "nested\\source.png", sourcePath,
            "C:outside.png", "\\\\server\\share\\outside.png"
        })
        {
            await WriteSessionAsync(metadataPath, valid with { SourceFile = source });
            await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(metadataPath),
                "Session sources must be local filenames without traversal or rooted paths");
        }

        await File.WriteAllTextAsync(metadataPath, "null");
        await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(metadataPath),
            "A null session document is rejected");
        await File.WriteAllTextAsync(metadataPath, "{ invalid-json }");
        await Check.ThrowsAsync<JsonException>(() => TextureExportService.LoadBundleAsync(metadataPath),
            "A malformed session document cannot be loaded");
    }

    private static async Task RejectsOversizedFilesAsync(string directory)
    {
        string metadataPath = Path.Combine(directory, "oversized.texture.json");
        await using (var file = new FileStream(metadataPath, FileMode.Create, FileAccess.Write))
        {
            file.SetLength(1024 * 1024 + 1);
        }

        await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(metadataPath),
            "Oversized metadata is rejected before JSON parsing");

        string sourcePath = Path.Combine(directory, "oversized-source.png");
        await using (var file = new FileStream(sourcePath, FileMode.Create, FileAccess.Write))
        {
            file.SetLength(BitmapService.MaximumEncodedByteCount + 1);
        }

        await WriteSessionAsync(metadataPath, new TextureSession { SourceFile = Path.GetFileName(sourcePath) });
        await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(metadataPath),
            "An oversized source is rejected before reading its bytes");
    }

    private static async Task ReplacesFilesAtomicallyAsync(string directory)
    {
        string path = Path.Combine(directory, "atomic.bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3, 4, 5]);
        await TextureExportService.WriteAtomicAsync(path, [8, 9]);
        Check.True((await File.ReadAllBytesAsync(path)).SequenceEqual(new byte[] { 8, 9 }),
            "Atomic replacement does not retain bytes from the previous file");
        Check.True(!Directory.EnumerateFiles(directory, "*.tmp").Any(), "Atomic replacement cleans temporary files");
    }

    private static async Task RoundTripsPaletteAsync(string directory)
    {
        var source = CreateImage(64, 64);
        var grid = new GridSamplingOptions { Side = 64, TargetSize = 32 };
        var texture = PaletteReducer.Reduce(GridSampler.Sample(source, grid), 24);
        var path = Path.Combine(directory, "palette.png");
        await TextureExportService.SaveBundleAsync(path, BitmapService.EncodePng(source), texture,
            new TextureSession { Grid = grid, PaletteColors = 24, AutomaticPalette = true });
        var loaded = await TextureExportService.LoadBundleAsync(Path.Combine(directory, "palette.texture.json"));
        Check.Equal(24, loaded.Session.PaletteColors, "Palette budget survives bundle export.");
        Check.True(loaded.Session.AutomaticPalette, "Automatic mode survives bundle export along with its effective budget.");
        var restored = PaletteReducer.Reduce(GridSampler.Sample(BitmapService.Decode(loaded.Source), loaded.Session.Grid),
            loaded.Session.PaletteColors);
        Check.True(texture.Pixels.SequenceEqual(restored.Pixels), "Restored palette settings reproduce the actual exported texture.");

        var oldSession = JsonSerializer.Deserialize<TextureSession>("{\"Version\":1,\"Grid\":{\"TargetSize\":16}}")!;
        Check.Equal(0, oldSession.PaletteColors, "Old metadata without palette settings keeps original sampling.");
        var invalidPath = Path.Combine(directory, "invalid-palette.texture.json");
        await WriteSessionAsync(invalidPath, loaded.Session with { PaletteColors = 1 });
        await Check.ThrowsAsync<InvalidDataException>(() => TextureExportService.LoadBundleAsync(invalidPath),
            "Invalid palette settings are rejected before opening the source.");
    }

    private static Task WriteSessionAsync(string path, TextureSession session)
    {
        return File.WriteAllTextAsync(path, JsonSerializer.Serialize(session));
    }

    private static RgbaImage CreateImage(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                pixels[offset] = (byte)(32 + x % 192);
                pixels[offset + 1] = (byte)(48 + y % 176);
                pixels[offset + 2] = (byte)(64 + (x + y) % 160);
                pixels[offset + 3] = 255;
            }
        }

        Array.Clear(pixels, 0, 4);
        pixels[7] = 128;
        return new RgbaImage(width, height, pixels);
    }
}
