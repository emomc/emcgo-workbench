using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Emcgo.Generation;
using Emcgo.Persistence;

namespace Emcgo.Tests;

internal static class GenerationTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jc1cAAAAASUVORK5CYII=";

    public static async Task RunAsync()
    {
        TestTemplates();
        TestRequestParameters();
        TestSettingsStorage();
        TestDefaultTemplateMigration();
        await TestJsonResponseAsync();
        await TestUrlResponseAsync();
        await TestEventStreamAsync();
        await TestCompletedStreamDoesNotWaitAsync();
        await TestIncompleteResultsAsync();
        await TestInterruptedResultsAsync();
        await TestErrorsAsync();
        await TestCancellationAsync();
        await TestConnectionAsync();
    }

    private static ApiSettings Settings() => new() { ApiKey = "test-key-not-a-real-secret" };

    private static void TestTemplates()
    {
        Check.Equal("iron sword|16|64", PromptService.Expand("{item_name}|{grid_size}|{cell_size}", " iron sword ", 16, "1024x1024"), "Expand 16px template.");
        Check.Equal("32", PromptService.Expand("{cell_size}", "sword", 32, "1536x1024"), "Rectangular source uses centered square.");
        Check.Equal("1/16 of the square sprite area's side length", PromptService.Expand("{cell_size}", "sword", 16, "auto"), "Auto size has a relative cell side length.");
        Check.Equal("{literal}", PromptService.Expand("{item_name}", "{literal}", 16, "1024x1024"), "Item names are not evaluated as templates.");
        Check.Equal("16", PromptService.Expand("{palette_size}", "sword", 16, "1024x1024"), "16px prompts use at most 16 opaque colors.");
        Check.Equal("24", PromptService.Expand("{palette_size}", "sword", 32, "1024x1024"), "32px prompts use at most 24 opaque colors.");
        var smallStyle = PromptService.Expand("{style_rules}", "sword", 16, "1024x1024");
        var largeStyle = PromptService.Expand("{style_rules}", "sword", 32, "1024x1024");
        Check.True(smallStyle.Contains("2-3 discrete shades", StringComparison.Ordinal)
            && smallStyle.Contains("prioritize the silhouette", StringComparison.Ordinal), "16px prompts prioritize readable silhouettes and simple shading.");
        Check.True(largeStyle.Contains("3-4 discrete shades", StringComparison.Ordinal), "32px prompts permit a distinct shading budget.");
        Check.True(smallStyle.Contains("at least one whole logical pixel wide", StringComparison.Ordinal)
            && largeStyle.Contains("at least one whole logical pixel wide", StringComparison.Ordinal), "Both sizes preserve identifying thin features.");
        Check.Equal("{palette_size}|24", PromptService.Expand("{item_name}|{palette_size}", "{palette_size}", 32, "1024x1024"), "New placeholders inside an item name remain literal.");
        var expandedDefault = PromptService.Expand(ApiSettings.DefaultPromptTemplate, "diamond sword", 16, "1024x1024");
        Check.True(expandedDefault.Contains("at most 16 opaque colors", StringComparison.Ordinal)
            && expandedDefault.Contains("Do not draw on a finer grid and shrink it afterward", StringComparison.Ordinal)
            && expandedDefault.Contains("exactly 64 source pixels", StringComparison.Ordinal)
            && expandedDefault.IndexOfAny(['{', '}']) < 0, "The new default expands its palette and style placeholders completely.");
        Check.Throws<ArgumentException>(() => PromptService.Expand("{unknown}", "sword", 16, "1024x1024"), "Unknown placeholders rejected.");
        Check.Throws<ArgumentException>(() => PromptService.Expand("{item_name", "sword", 16, "1024x1024"), "Incomplete placeholders rejected.");
        Check.Throws<ArgumentException>(() => PromptService.Expand("{item_name}", " ", 16, "1024x1024"), "Blank name rejected.");
        Check.Throws<ArgumentException>(() => PromptService.Expand("{item_name}", "sword", 16, "large"), "Unknown source size rejected.");
        Check.Throws<ArgumentOutOfRangeException>(() => PromptService.Expand("{item_name}", "sword", 24, "1024x1024"), "Unsupported target size rejected.");
        Check.True(PromptService.Expand(ApiSettings.DefaultPromptTemplate, "diamond sword", 32, "1024x1024").Contains("32"), "Default template expands.");
    }

    private static void TestRequestParameters()
    {
        var settings = Settings();
        var body = OpenAiImageClient.BuildRequestBody(settings, "A sword");
        Check.Equal("gpt-image-2.5-sunburst", (string)body["model"], "Explicit model ID.");
        Check.Equal("transparent", (string)body["background"], "Transparent output requested.");
        Check.True(!body.ContainsKey("response_format") && !body.ContainsKey("output_compression")
            && !body.ContainsKey("partial_images") && !body.ContainsKey("safety_identifier"), "Irrelevant fields omitted.");
        settings.OutputCompression = -1;
        settings.PartialImages = -1;
        body = OpenAiImageClient.BuildRequestBody(settings, "A sword");
        Check.True(!body.ContainsKey("output_compression") && !body.ContainsKey("partial_images"), "Unused parameter values cannot block an otherwise valid request.");
        settings.Stream = true;
        settings.PartialImages = 3;
        settings.OutputFormat = "webp";
        settings.OutputCompression = 83;
        settings.SafetyIdentifier = "local-user";
        settings.Quality = "max";
        settings.Moderation = "low";
        settings.Count = 2;
        settings.Size = "2048x2048";
        body = OpenAiImageClient.BuildRequestBody(settings, "A sword");
        Check.Equal(83, (int)body["output_compression"], "WebP compression retained.");
        Check.Equal(3, (int)body["partial_images"], "Streaming partial count retained.");
        Check.Equal("local-user", (string)body["safety_identifier"], "Safety identifier retained.");
        Check.Equal("2048x2048", (string)body["size"], "Custom dimensions retained.");
        Check.Equal(2, (int)body["n"], "Requested count retained.");
        Check.Equal("max", (string)body["quality"], "Advanced quality retained.");
        var clone = settings.Clone();
        clone.Model = "another-model";
        Check.True(settings.Model != clone.Model, "Clone does not change original settings.");
        settings.OutputFormat = "jpeg";
        Check.Throws<ArgumentException>(() => OpenAiImageClient.Validate(settings), "JPEG cannot preserve transparent background.");
        settings.OutputFormat = "png";
        settings.Size = "256x256";
        Check.Throws<ArgumentException>(() => OpenAiImageClient.Validate(settings), "Flexible model rejects dimensions below its pixel limit.");
        settings.Size = "1024x1000";
        Check.Throws<ArgumentException>(() => OpenAiImageClient.Validate(settings), "Flexible model rejects dimensions that are not divisible by 16.");
        settings.Size = "1024x768";
        OpenAiImageClient.Validate(settings);
        settings.Size = "2048x2048";
        settings.Model = "gpt-image-2";
        settings.Quality = "max";
        Check.Throws<ArgumentException>(() => OpenAiImageClient.Validate(settings), "Quality tiers are checked against known model capabilities.");
        settings.Model = "gpt-image-1.5";
        settings.Quality = "high";
        Check.Throws<ArgumentException>(() => OpenAiImageClient.Validate(settings), "Known models reject unsupported custom dimensions.");
        settings.Model = "gpt-image-2.5-sunburst";
        settings.Size = "1024x1024";
        settings.BaseUrl = "https://example.com/v1?key=secret";
        var urlError = Check.Throws<ArgumentException>(() => OpenAiImageClient.Validate(settings), "Credentials in query URL are rejected.");
        Check.True(!urlError.Message.Contains("key=secret", StringComparison.Ordinal), "URL validation does not echo query credentials.");
    }

    private static void TestSettingsStorage()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Emcgo.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(directory);
            Check.Equal("", store.Load().ApiKey, "Missing settings use defaults.");
            var settings = Settings();
            store.Save(settings);
            var saved = File.ReadAllText(Path.Combine(directory, "settings.json"));
            Check.True(!saved.Contains(settings.ApiKey, StringComparison.Ordinal), "API key is never saved as plain text.");
            var loaded = store.Load();
            Check.Equal(settings.ApiKey, loaded.ApiKey, "DPAPI key round trip.");
            Check.Equal(settings.PromptTemplate, loaded.PromptTemplate, "Prompt template persists.");
            settings.Model = "second-model";
            settings.ApiKey = "replacement-test-key";
            store.Save(settings);
            loaded = store.Load();
            Check.Equal("second-model", loaded.Model, "Atomic replacement saves settings.");
            Check.Equal("replacement-test-key", loaded.ApiKey, "Atomic replacement saves matching key.");
            Check.Equal(1, Directory.GetFiles(directory).Length, "No temporary settings files remain.");
            settings.ApiKey = "";
            store.Save(settings);
            Check.Equal("", store.Load().ApiKey, "Cleared API key does not persist old credentials.");
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void TestDefaultTemplateMigration()
    {
        const string previousCurrentDefault = """
            Create one hand-crafted Minecraft inventory item sprite of {item_name} on a transparent background.
            Design the artwork at exactly {grid_size} by {grid_size} logical pixels, then enlarge it with nearest-neighbor scaling.
            Use the largest centered square inside the image as the sprite area.
            Logical cell side length: {cell_size}. Numeric lengths are measured in source pixels.
            Each logical pixel is one solid, uniform-color square. Align every color and alpha boundary to this grid.
            Use at most {palette_size} opaque colors across the entire sprite; transparency does not count toward this limit.
            Reuse exactly the same colors throughout the sprite. Do not introduce near-duplicate shades or color variation inside a cell.
            {style_rules}
            Center one complete, recognizable item with a small transparent margin and fully opaque or fully transparent cells.
            Use clear stepped edges and a consistent one-logical-pixel dark outline where it improves readability.
            No visible grid lines, text, labels, checkerboard, antialiasing, gradients, dithering, surface texture, speckles, blur, cast shadows, scenery, or extra objects.
            """;
        const string previousDefault = """
            Create one Minecraft inventory item sprite of {item_name} on a transparent background.
            The artwork must use exactly a {grid_size} by {grid_size} pixel grid.
            Use the largest centered square inside the image as the sprite area.
            Logical cell side length: {cell_size}. Numeric lengths are measured in source pixels.
            Each logical pixel is one solid, uniform-color square.
            Align every color and alpha boundary to this grid. Use only fully opaque or fully transparent cells.
            Center one complete item with a clear silhouette and a small transparent margin.
            Use a compact Minecraft-style palette, crisp stepped edges, and simple readable shading.
            Render the grid-aligned sprite as a large nearest-neighbor enlargement.
            No visible grid lines, text, labels, checkerboard, antialiasing, gradients, blur, shadows, scenery, or extra objects.
            """;
        var directory = Path.Combine(Path.GetTempPath(), "Emcgo.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(directory);
            var settings = Settings();
            var path = Path.Combine(directory, "settings.json");
            foreach (var template in new[] { previousCurrentDefault, previousDefault })
            {
                foreach (var newline in new[] { "\n", "\r\n" })
                {
                    settings.PromptTemplate = template.ReplaceLineEndings(newline);
                    store.Save(settings);
                    var before = File.ReadAllBytes(path);
                    var loaded = store.Load();
                    Check.Equal(ApiSettings.DefaultPromptTemplate, loaded.PromptTemplate, "An exact previous default migrates regardless of version or line endings.");
                    Check.Equal(settings.ApiKey, loaded.ApiKey, "Template migration preserves the encrypted API key.");
                    Check.True(before.SequenceEqual(File.ReadAllBytes(path)), "Reading a migrated template never rewrites saved settings.");
                }
            }

            foreach (var custom in new[] { previousCurrentDefault + " ", previousCurrentDefault + "\nUse a blue outline.", previousDefault + " ", "Custom prompt\r\n{item_name}\r\n" })
            {
                settings.PromptTemplate = custom;
                store.Save(settings);
                Check.Equal(custom, store.Load().PromptTemplate, "Custom templates retain their exact content and line endings.");
            }
            Check.True(!PromptService.IsPreviousDefaultTemplate(null), "A missing template is not mistaken for a previous default.");
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task TestJsonResponseAsync()
    {
        var settings = Settings();
        settings.BaseUrl = "https://example.test/custom/v1/";
        using var handler = new StubHandler(async (request, token) =>
        {
            Check.Equal("https://example.test/custom/v1/images/generations", request.RequestUri!.AbsoluteUri, "Generation URL composed once.");
            Check.Equal("Bearer", request.Headers.Authorization!.Scheme, "Bearer authentication used.");
            Check.Equal(settings.ApiKey, request.Headers.Authorization.Parameter!, "API key scoped to request.");
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Check.Equal("A sword", document.RootElement.GetProperty("prompt").GetString()!, "Prompt sent in JSON.");
            return JsonResponse(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Png } }, usage = new { total_tokens = 42 } }));
        });
        using var http = new HttpClient(handler);
        using var client = new OpenAiImageClient(http);
        var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
        Check.Equal(1, result.Images.Count, "JSON image decoded.");
        Check.True(result.Images[0].SequenceEqual(Convert.FromBase64String(Png)), "Image bytes preserved.");
        Check.True(result.UsageJson!.Contains("42", StringComparison.Ordinal), "Usage preserved.");
        Check.True(result.Warning is null, "Complete result has no warning.");
        Check.True(http.DefaultRequestHeaders.Authorization is null, "Shared HttpClient has no global API key header.");
        Check.Equal(1, handler.Calls, "Generation POST is not retried.");
    }

    private static async Task TestUrlResponseAsync()
    {
        var settings = Settings();
        settings.BaseUrl = "https://api.example.test/v1";
        using var apiHandler = new StubHandler((request, _) =>
        {
            Check.Equal(HttpMethod.Post, request.Method, "Generation request uses POST.");
                return Task.FromResult(JsonResponse("{\"data\":[{\"url\":\"https://cdn.example.test:8443/image.png\"}]}"));
        });
        using var imageHandler = new StubHandler((request, _) =>
        {
            Check.Equal(HttpMethod.Get, request.Method, "URL image fallback uses a GET.");
            Check.True(request.Headers.Authorization is null, "URL image fallback never sends the API key.");
            Check.Equal("https://cdn.example.test:8443/image.png", request.RequestUri!.AbsoluteUri, "URL image is fetched exactly once.");
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Convert.FromBase64String(Png))
            };
            response.Content.Headers.ContentType = new("image/png");
            return Task.FromResult(response);
        });
        using var http = new HttpClient(apiHandler);
        using var imageHttp = new HttpClient(imageHandler);
        using var client = new OpenAiImageClient(http, imageHttp);
        var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
        Check.Equal(1, result.Images.Count, "URL image response is downloaded.");
        Check.True(result.Images[0].SequenceEqual(Convert.FromBase64String(Png)), "Downloaded URL image bytes are preserved.");
        Check.Equal(1, apiHandler.Calls, "Generation endpoint receives only the POST.");
        Check.Equal(1, imageHandler.Calls, "URL image fallback performs one GET.");

        foreach (var url in new[]
        {
            "http://127.0.0.1/image.png",
            "https://cdn.example.test:1023/image.png",
            "https://user:pass@cdn.example.test/image.png",
            "https://cdn.example.test/image.png#fragment",
            "https://10.0.0.1/image.png",
            "https://169.254.169.254/latest/meta-data",
            "https://images.example.local/image.png"
        })
        {
            using var unsafeHandler = new StubHandler((_, _) =>
                Task.FromResult(JsonResponse(JsonSerializer.Serialize(new { data = new[] { new { url } } }))));
            using var unsafeHttp = new HttpClient(unsafeHandler);
            using var unsafeClient = new OpenAiImageClient(unsafeHttp);
            await Check.ThrowsAsync<GenerationException>(
                () => unsafeClient.GenerateAsync(settings, "A sword", null, CancellationToken.None),
                "Unsafe URL image responses are rejected.");
            Check.Equal(1, unsafeHandler.Calls, "Unsafe URL is rejected before a download request.");
        }

        using (var insecureHandler = new StubHandler((_, _) =>
            Task.FromResult(JsonResponse("{\"data\":[{\"url\":\"http://cdn.example.test/image.png\"}]}"))))
        using (var insecureHttp = new HttpClient(insecureHandler))
        using (var insecureClient = new OpenAiImageClient(insecureHttp))
        {
            var error = await Check.ThrowsAsync<GenerationException>(
                () => insecureClient.GenerateAsync(settings, "A sword", null, CancellationToken.None),
                "Insecure image URLs are rejected.");
            Check.True(error.Message.Contains("only HTTPS", StringComparison.Ordinal),
                "Insecure image URL rejection explains how to fix the provider response.");
        }

        using var oversizedHandler = new StubHandler((request, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new OversizedStream(OpenAiImageClient.MaxImageBytes + 1L))
            };
            return Task.FromResult(response);
        });
        using var oversizedApiHandler = new StubHandler((_, _) =>
            Task.FromResult(JsonResponse("{\"data\":[{\"url\":\"https://cdn.example.test/large.png\"}]}")));
        using var oversizedHttp = new HttpClient(oversizedApiHandler);
        using var oversizedImageHttp = new HttpClient(oversizedHandler);
        using var oversizedClient = new OpenAiImageClient(oversizedHttp, oversizedImageHttp);
        await Check.ThrowsAsync<GenerationException>(
            () => oversizedClient.GenerateAsync(settings, "A sword", null, CancellationToken.None),
            "Oversized URL image responses are rejected.");

        using var redirectHandler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://10.0.0.1/private.png") }
        }));
        using var redirectApiHandler = new StubHandler((_, _) =>
            Task.FromResult(JsonResponse("{\"data\":[{\"url\":\"https://cdn.example.test/redirect.png\"}]}")));
        using var redirectHttp = new HttpClient(redirectApiHandler);
        using var redirectImageHttp = new HttpClient(redirectHandler);
        using var redirectClient = new OpenAiImageClient(redirectHttp, redirectImageHttp);
        await Check.ThrowsAsync<GenerationException>(
            () => redirectClient.GenerateAsync(settings, "A sword", null, CancellationToken.None),
            "Redirected URL image responses are rejected.");
    }

    private static async Task TestEventStreamAsync()
    {
        var partial = JsonSerializer.Serialize(new { type = "image_generation.partial_image", b64_json = Png, partial_image_index = 0 });
        var completed = JsonSerializer.Serialize(new { type = "image_generation.completed", b64_json = Png, usage = new { total_tokens = 17 } });
        var sse = $": keep-alive\r\nevent: image_generation.partial_image\r\ndata: {partial}\r\n\r\ndata: {completed}\r\n\r\ndata: [DONE]\r\n\r\n";
        using var handler = new StubHandler((_, _) => Task.FromResult(StreamResponse(sse)));
        using var http = new HttpClient(handler);
        using var client = new OpenAiImageClient(http);
        var settings = Settings();
        settings.Stream = true;
        var updates = new List<GenerationProgress>();
        var result = await client.GenerateAsync(settings, "A sword", new InlineProgress(updates.Add), CancellationToken.None);
        Check.Equal(1, result.Images.Count, "SSE final image decoded.");
        Check.Equal(1, updates.Count(update => update.PreviewImage is not null), "SSE partial image reported once.");
        Check.True(result.UsageJson!.Contains("17", StringComparison.Ordinal), "SSE usage retained.");
    }

    private static async Task TestCompletedStreamDoesNotWaitAsync()
    {
        var completed = JsonSerializer.Serialize(new { type = "image_generation.completed", b64_json = Png });
        var partial = JsonSerializer.Serialize(new { type = "image_generation.partial_image", b64_json = Png });
        var payload = $"data: {{\"type\":\"unknown_future_event\"}}\n\ndata: {completed}\n\ndata: {partial}\n\ndata: {completed}\n\n";
        using var stream = new HoldOpenStream(Encoding.UTF8.GetBytes(payload));
        using var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        using var client = new OpenAiImageClient(http);
        var settings = Settings();
        settings.Count = 2;
        settings.Stream = true;
        settings.TimeoutSeconds = 1;
        var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
        Check.Equal(2, result.Images.Count, "Consecutive completed events preserve both requested images.");
        Check.True(!stream.WaitedForClose, "A complete batch returns without waiting for EOF or DONE.");
        Check.True(result.Warning is null, "Complete streamed batch has no warning.");
        Check.Equal(1, handler.Calls, "Held-open connection does not cause a second POST.");
    }

    private static async Task TestIncompleteResultsAsync()
    {
        var settings = Settings();
        settings.Count = 2;
        using (var handler = new StubHandler((_, _) => Task.FromResult(JsonResponse(
            JsonSerializer.Serialize(new { data = new[] { new { b64_json = Png } } })))))
        using (var http = new HttpClient(handler))
        using (var client = new OpenAiImageClient(http))
        {
            var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
            Check.Equal(1, result.Images.Count, "Short JSON result preserves its available image.");
            Check.True(result.Warning?.Contains("1 of 2", StringComparison.Ordinal) == true, "Short JSON result carries a count warning.");
        }

        settings.Stream = true;
        var completed = JsonSerializer.Serialize(new { type = "image_generation.completed", b64_json = Png });
        foreach (var ending in new[] { "", "data: [DONE]\n\n" })
        {
            using var handler = new StubHandler((_, _) => Task.FromResult(StreamResponse($"data: {completed}\n\n{ending}")));
            using var http = new HttpClient(handler);
            using var client = new OpenAiImageClient(http);
            var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
            Check.Equal(1, result.Images.Count, "Short stream preserves its completed image.");
            Check.True(result.Warning?.Contains("1 of 2", StringComparison.Ordinal) == true, "Short stream carries a count warning.");
        }
    }

    private static async Task TestInterruptedResultsAsync()
    {
        var settings = Settings();
        settings.Count = 2;
        settings.Stream = true;
        var completed = JsonSerializer.Serialize(new { type = "image_generation.completed", b64_json = Png });
        var sse = $"data: {completed}\n\n";

        using (var handler = new StubHandler((_, _) => Task.FromResult(StreamResponse(sse + "data: not-json\n\n"))))
        using (var http = new HttpClient(handler))
        using (var client = new OpenAiImageClient(http))
        {
            var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
            Check.Equal(1, result.Images.Count, "Malformed later event preserves the completed image.");
            Check.True(result.Warning?.Contains("invalid event", StringComparison.Ordinal) == true, "Malformed later event is reported as a warning.");
        }

        using (var stream = new FailingStream(Encoding.UTF8.GetBytes(sse)))
        using (var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(response);
        }))
        using (var http = new HttpClient(handler))
        using (var client = new OpenAiImageClient(http))
        {
            var result = await client.GenerateAsync(settings, "A sword", null, CancellationToken.None);
            Check.Equal(1, result.Images.Count, "Connection interruption preserves the completed image.");
            Check.True(result.Warning?.Contains("interrupted", StringComparison.Ordinal) == true, "Connection interruption is reported as a warning.");
        }

        using (var stream = new HoldOpenStream(Encoding.UTF8.GetBytes(sse)))
        using (var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(response);
        }))
        using (var http = new HttpClient(handler))
        using (var client = new OpenAiImageClient(http))
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            var result = await client.GenerateAsync(settings, "A sword", null, cancellation.Token);
            Check.Equal(1, result.Images.Count, "Cancellation after a completed image keeps the image.");
            Check.True(result.Warning?.Contains("cancelled or timed out", StringComparison.Ordinal) == true, "Cancellation after a completed image is reported as a warning.");
        }
    }

    private static async Task TestErrorsAsync()
    {
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests })
        {
            var settings = Settings();
            using var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = "Invalid key: " + settings.ApiKey } }))
            }));
            using var http = new HttpClient(handler);
            using var client = new OpenAiImageClient(http);
            var error = await Check.ThrowsAsync<GenerationException>(() => client.GenerateAsync(settings, "A sword", null, CancellationToken.None), "HTTP errors surfaced safely.");
            Check.True(!error.Message.Contains(settings.ApiKey, StringComparison.Ordinal), "Server error bodies cannot echo the API key.");
            Check.Equal(1, handler.Calls, "HTTP error does not trigger a retry.");
        }

        var invalidResponses = new[]
        {
            "{}", "{\"data\":[]}", "{\"data\":[{\"url\":\"javascript:alert(1)\"}]}",
            "{\"data\":[{\"b64_json\":\"not base64\"}]}", "not JSON"
        };
        foreach (var json in invalidResponses)
        {
            using var handler = new StubHandler((_, _) => Task.FromResult(JsonResponse(json)));
            using var http = new HttpClient(handler);
            using var client = new OpenAiImageClient(http);
            await Check.ThrowsAsync<GenerationException>(() => client.GenerateAsync(Settings(), "A sword", null, CancellationToken.None), "Invalid or unknown image results rejected.");
            Check.Equal(1, handler.Calls, "Invalid image response does not trigger a retry or URL fetch.");
        }

        using (var handler = new StubHandler((_, _) => Task.FromResult(StreamResponse("data: {\"type\":\"unknown\"}\n\ndata: [DONE]\n\n"))))
        using (var http = new HttpClient(handler))
        using (var client = new OpenAiImageClient(http))
            await Check.ThrowsAsync<GenerationException>(() => client.GenerateAsync(Settings(), "A sword", null, CancellationToken.None), "Unknown SSE without a completed image is rejected.");

        using (var handler = new StubHandler((_, _) =>
        {
            var response = JsonResponse("{}");
            response.Content.Headers.ContentLength = (long)OpenAiImageClient.MaxResponseBytes + 1;
            return Task.FromResult(response);
        }))
        using (var http = new HttpClient(handler))
        using (var client = new OpenAiImageClient(http))
            await Check.ThrowsAsync<GenerationException>(() => client.GenerateAsync(Settings(), "A sword", null, CancellationToken.None), "Oversized response rejected before reading.");
    }

    private static async Task TestCancellationAsync()
    {
        using var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return JsonResponse("{}");
        });
        using var http = new HttpClient(handler);
        using var client = new OpenAiImageClient(http);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => client.GenerateAsync(Settings(), "A sword", null, cancellation.Token), "Pre-cancelled request remains cancelled.");
        Check.Equal(0, handler.Calls, "Pre-cancelled generation never sends a request.");
        using var duringRequest = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Check.ThrowsAsync<OperationCanceledException>(() => client.GenerateAsync(Settings(), "A sword", null, duringRequest.Token), "In-flight cancellation remains cancellation.");
        var settings = Settings();
        settings.TimeoutSeconds = 1;
        await Check.ThrowsAsync<TimeoutException>(() => client.GenerateAsync(settings, "A sword", null, CancellationToken.None), "Timeout is distinct from user cancellation.");
        Check.Equal(2, handler.Calls, "Cancelled or timed-out calls are not retried.");
    }

    private static async Task TestConnectionAsync()
    {
        using var handler = new StubHandler((request, _) =>
        {
            Check.Equal(HttpMethod.Get, request.Method, "Connection check is a read-only GET.");
            Check.Equal("https://api.openai.com/v1/models", request.RequestUri!.AbsoluteUri, "Connection check uses model listing.");
            Check.True(request.Content is null, "Connection check has no generation payload.");
            return Task.FromResult(JsonResponse("{\"data\":[]}"));
        });
        using var http = new HttpClient(handler);
        using var client = new OpenAiImageClient(http);
        await client.TestConnectionAsync(Settings(), CancellationToken.None);
        Check.Equal(1, handler.Calls, "Connection check makes one read-only request.");
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage StreamResponse(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "text/event-stream")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return responder(request, cancellationToken);
        }
    }

    private sealed class InlineProgress(Action<GenerationProgress> report) : IProgress<GenerationProgress>
    {
        public void Report(GenerationProgress value) => report(value);
    }

    private sealed class HoldOpenStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream payload = new(bytes, writable: false);
        public bool WaitedForClose { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => payload.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (payload.Position < payload.Length)
                return await payload.ReadAsync(buffer, cancellationToken);
            WaitedForClose = true;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) payload.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class FailingStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream payload = new(bytes, writable: false);
        private bool sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => payload.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (sent)
                throw new IOException("Simulated connection interruption.");
            sent = true;
            return await payload.ReadAsync(buffer, cancellationToken);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) payload.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class OversizedStream(long length) : Stream
    {
        private long position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (position >= length) return 0;
            int count = (int)Math.Min(buffer.Length, length - position);
            buffer[..count].Clear();
            position += count;
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(Read(buffer.Span));
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
