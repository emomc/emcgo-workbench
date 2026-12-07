using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Emcgo.Generation;

public sealed class OpenAiImageClient : IDisposable
{
    public const int MaxImageBytes = 20 * 1024 * 1024;
    public const int MaxResponseBytes = 160 * 1024 * 1024;
    private const int MaxEventCharacters = 30 * 1024 * 1024;
    private readonly HttpClient client;
    private readonly HttpClient imageDownloadClient;
    private readonly bool ownsClient;
    private readonly bool ownsImageDownloadClient;

    public OpenAiImageClient(HttpClient? client = null, HttpClient? imageDownloadClient = null)
    {
        ownsClient = client is null;
        this.client = client ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        ownsImageDownloadClient = imageDownloadClient is null;
        this.imageDownloadClient = imageDownloadClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public static void Validate(ApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateConnection(settings);
        if (string.IsNullOrWhiteSpace(settings.Model) || settings.Model.Any(char.IsControl))
            throw new ArgumentException("Enter a valid image model ID.");
        var model = settings.Model.Trim();
        if (settings.Count is < 1 or > 10)
            throw new ArgumentException("The image count must be between 1 and 10.");
        ValidateSize(model, settings.Size);
        RequireChoice(settings.Quality, "quality", "auto", "low", "medium", "high", "xhigh", "max");
        if ((settings.Quality is "xhigh" or "max") && !IsHighQualityModel(model))
            throw new ArgumentException("The selected quality is supported only by GPT Image 2.5 Sunburst and Flare models.");
        RequireChoice(settings.Background, "background", "auto", "opaque", "transparent");
        RequireChoice(settings.OutputFormat, "output format", "png", "jpeg", "webp");
        RequireChoice(settings.Moderation, "moderation", "auto", "low");
        if (settings.Background == "transparent" && settings.OutputFormat == "jpeg")
            throw new ArgumentException("Transparent backgrounds require PNG or WebP output.");
        if ((settings.OutputFormat is "jpeg" or "webp") && (settings.OutputCompression is < 0 or > 100))
            throw new ArgumentException("Output compression must be between 0 and 100.");
        if (settings.Stream && (settings.PartialImages is < 0 or > 3))
            throw new ArgumentException("Partial image count must be between 0 and 3.");
        if ((settings.SafetyIdentifier?.Length ?? 0) > 128)
            throw new ArgumentException("The safety identifier must contain at most 128 characters.");
    }

    private static void ValidateConnection(ApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Uri.TryCreate(settings.BaseUrl?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("The API base URL must be HTTPS, without credentials, query parameters, or a fragment. HTTP is allowed only for localhost.");
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || settings.ApiKey.Length > 4096
            || settings.ApiKey.Any(char.IsControl))
            throw new ArgumentException("Enter a valid API key.");
        if (settings.TimeoutSeconds is < 1 or > 3600)
            throw new ArgumentException("The timeout must be between 1 and 3600 seconds.");
    }

    public static IReadOnlyDictionary<string, object> BuildRequestBody(ApiSettings settings, string prompt)
    {
        Validate(settings);
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > 32_000)
            throw new ArgumentException("The prompt must contain between 1 and 32000 characters.", nameof(prompt));

        var body = new Dictionary<string, object>
        {
            ["model"] = settings.Model.Trim(),
            ["prompt"] = prompt,
            ["n"] = settings.Count,
            ["size"] = settings.Size,
            ["quality"] = settings.Quality,
            ["background"] = settings.Background,
            ["output_format"] = settings.OutputFormat,
            ["moderation"] = settings.Moderation,
            ["stream"] = settings.Stream
        };
        if (settings.OutputFormat is "jpeg" or "webp")
            body["output_compression"] = settings.OutputCompression;
        if (settings.Stream)
            body["partial_images"] = settings.PartialImages;
        if (!string.IsNullOrWhiteSpace(settings.SafetyIdentifier))
            body["safety_identifier"] = settings.SafetyIdentifier;
        return body;
    }

    public async Task<GenerationResult> GenerateAsync(ApiSettings settings, string prompt,
        IProgress<GenerationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.Clone();
        var body = BuildRequestBody(snapshot, prompt);
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(snapshot.TimeoutSeconds));
        var token = timeout.Token;
        var endpoint = new Uri(snapshot.BaseUrl.Trim().TrimEnd('/') + "/images/generations");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", snapshot.ApiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(snapshot.Stream ? "text/event-stream" : "application/json"));
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        try
        {
            progress?.Report(new GenerationProgress("Generating image..."));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw StatusError(response.StatusCode);
            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
                throw new GenerationException("The image API response exceeds the download limit.");

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var limited = new LimitedReadStream(stream, MaxResponseBytes);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            var result = string.Equals(contentType, "text/event-stream", StringComparison.OrdinalIgnoreCase)
                ? await ReadEventStreamAsync(limited, snapshot.Count, progress, token).ConfigureAwait(false)
                : await ReadJsonAsync(limited, snapshot.Count, imageDownloadClient, token).ConfigureAwait(false);
            progress?.Report(new GenerationProgress($"Received {result.Images.Count} image(s)."));
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Image generation timed out. The server may still be processing it; a new attempt may create another billed request.");
        }
        catch (HttpRequestException)
        {
            throw new GenerationException("Could not reach the image API or download its image. Check the API URL and network connection.");
        }
        catch (JsonException)
        {
            throw new GenerationException("The image API returned invalid JSON.");
        }
        catch (IOException)
        {
            throw new GenerationException("The image response was interrupted before it was fully received.");
        }
    }

    public async Task TestConnectionAsync(ApiSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.Clone();
        ValidateConnection(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(snapshot.TimeoutSeconds));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            snapshot.BaseUrl.Trim().TrimEnd('/') + "/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", snapshot.ApiKey.Trim());
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw StatusError(response.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The API connection test timed out.");
        }
        catch (HttpRequestException)
        {
            throw new GenerationException("Could not reach the API. Check the base URL and network connection.");
        }
    }

    private static async Task<GenerationResult> ReadJsonAsync(Stream stream, int requestedCount,
        HttpClient imageDownloadClient, CancellationToken token)
    {
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
            throw new GenerationException("The image API returned an error instead of generated images.");
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new GenerationException("The image API response does not contain an image data array.");

        var images = new List<byte[]>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new GenerationException("The image API returned an invalid image entry.");
            if (item.TryGetProperty("b64_json", out var encoded))
            {
                AddImage(images, DecodeImage(encoded), requestedCount);
                continue;
            }
            if (!item.TryGetProperty("url", out var urlValue) ||
                urlValue.ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(urlValue.GetString(), UriKind.Absolute, out var imageUrl))
                throw new GenerationException("The image API returned an invalid image URL.");
            string? rejectionReason = GetImageUrlRejectionReason(imageUrl);
            if (rejectionReason is not null)
                throw new GenerationException($"The image API returned an image URL that cannot be downloaded safely: {rejectionReason}");

            AddImage(images, await DownloadImageAsync(imageDownloadClient, imageUrl, token).ConfigureAwait(false), requestedCount);
        }
        if (images.Count == 0)
            throw new GenerationException("The image API returned no images.");
        return new GenerationResult(images.AsReadOnly(), ReadUsage(root), CountWarning(images.Count, requestedCount));
    }

    private static string? GetImageUrlRejectionReason(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
            return "the URL contains credentials or a fragment. Ask the API provider for a clean image URL.";

        string host = uri.IdnHost.TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return "the URL points to a local host. Ask the API provider for a public image URL or base64 data.";

        if (uri.Scheme != Uri.UriSchemeHttps)
            return "only HTTPS image URLs are accepted. Ask the API provider to return base64 data or an HTTPS URL.";
        if (uri.Port != 443 && uri.Port < 1024)
            return "custom HTTPS ports must be 1024 or higher.";

        if (IPAddress.TryParse(host, out var address) && !IsPublicAddress(address))
            return "the URL points to a private or reserved IP address. Ask the API provider to return a public image URL or base64 data.";
        return null;
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal ||
            address.IsIPv6SiteLocal || address.IsIPv6Multicast ||
            (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
             (address.GetAddressBytes()[0] & 0xfe) == 0xfc))
            return false;

        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return true;

        byte[] bytes = address.GetAddressBytes();
        int a = bytes[0], b = bytes[1], c = bytes[2];
        return a != 0 && a != 10 && a != 127 && a < 224 &&
            !(a == 100 && b is >= 64 and <= 127) &&
            !(a == 169 && b == 254) &&
            !(a == 172 && b is >= 16 and <= 31) &&
            !(a == 192 && (b == 168 || (b == 0 && c == 0) || (b == 0 && c == 2))) &&
            !(a == 198 && (b == 18 || b == 19 || b == 51 && c == 100)) &&
            !(a == 203 && b == 0 && c == 113);
    }

    private static async Task<byte[]> DownloadImageAsync(HttpClient client, Uri imageUrl, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, imageUrl);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new GenerationException("The image API image URL redirected. Redirected image downloads are not allowed.");
        if (response.RequestMessage?.RequestUri is { } finalUrl && finalUrl != imageUrl)
            throw new GenerationException("The image API image URL redirected. Redirected image downloads are not allowed.");
        if (!response.IsSuccessStatusCode)
            throw new GenerationException("The image API image URL could not be downloaded.");
        if (response.Content.Headers.ContentLength is > MaxImageBytes)
            throw new GenerationException("The downloaded image exceeds the image size limit.");

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var limited = new LimitedReadStream(stream, MaxImageBytes);
        using var buffer = new MemoryStream();
        await limited.CopyToAsync(buffer, 81920, token).ConfigureAwait(false);
        if (buffer.Length == 0)
            throw new GenerationException("The image API image URL returned an empty image.");
        return buffer.ToArray();
    }

    private static async Task<GenerationResult> ReadEventStreamAsync(Stream stream, int requestedCount,
        IProgress<GenerationProgress>? progress, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
            bufferSize: 8192, leaveOpen: true);
        var images = new List<byte[]>();
        var payload = new StringBuilder();
        var eventName = "";
        string? usage = null;
        var done = false;

        void ProcessEvent()
        {
            if (payload.Length == 0)
            {
                eventName = "";
                return;
            }
            var json = payload.ToString();
            payload.Clear();
            if (json.Trim() == "[DONE]")
            {
                done = true;
                eventName = "";
                return;
            }
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new GenerationException("The image stream returned an invalid event.");
            var type = root.TryGetProperty("type", out var typeValue) && typeValue.ValueKind == JsonValueKind.String
                ? typeValue.GetString() : eventName;
            if (root.TryGetProperty("error", out _) || type is "error" or "image_generation.error")
                throw new GenerationException("The image API reported an error while generating the image.");
            if (type is "image_generation.partial_image" or "image_generation.completed")
            {
                if (!root.TryGetProperty("b64_json", out var encoded))
                    throw new GenerationException("The image stream event is missing its base64 image.");
                var image = DecodeImage(encoded);
                if (type == "image_generation.completed")
                {
                    AddImage(images, image, requestedCount);
                    usage = ReadUsage(root) ?? usage;
                    progress?.Report(new GenerationProgress($"Received final image {images.Count}."));
                    done = images.Count == requestedCount;
                }
                else
                {
                    progress?.Report(new GenerationProgress("Receiving image preview...", image));
                }
            }
            eventName = "";
        }

        try
        {
            while (!done)
            {
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null)
                {
                    ProcessEvent();
                    break;
                }
                if (line.Length == 0)
                {
                    ProcessEvent();
                    continue;
                }
                if (line.StartsWith("event:", StringComparison.Ordinal))
                    eventName = line[6..].TrimStart();
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var value = line.AsSpan(5);
                    if (value.Length > 0 && value[0] == ' ')
                        value = value[1..];
                    if (payload.Length + value.Length + 1 > MaxEventCharacters)
                        throw new GenerationException("An image stream event exceeds the size limit.");
                    if (payload.Length > 0)
                        payload.Append('\n');
                    payload.Append(value);
                }
            }
        }
        catch (Exception ex) when (images.Count > 0 && ex is OperationCanceledException or IOException or HttpRequestException or JsonException or GenerationException)
        {
            var reason = ex switch
            {
                OperationCanceledException => "The image stream was cancelled or timed out. Completed images have been kept.",
                JsonException => "The image stream contained an invalid event. Completed images have been kept.",
                IOException or HttpRequestException => "The image stream was interrupted. Completed images have been kept.",
                GenerationException => $"The image stream stopped: {ex.Message} Completed images have been kept.",
                _ => "The image stream stopped early. Completed images have been kept."
            };
            return new GenerationResult(images.AsReadOnly(), usage, CombineWarnings(CountWarning(images.Count, requestedCount), reason));
        }
        if (images.Count == 0)
            throw new GenerationException("The image stream ended without a completed image.");
        return new GenerationResult(images.AsReadOnly(), usage, CountWarning(images.Count, requestedCount));
    }

    private static byte[] DecodeImage(JsonElement encoded)
    {
        if (encoded.ValueKind != JsonValueKind.String)
            throw new GenerationException("The image API returned an invalid base64 image.");
        var text = encoded.GetString();
        if (string.IsNullOrEmpty(text) || text.Length > ((MaxImageBytes + 2L) / 3L) * 4L)
            throw new GenerationException("The generated image is empty or exceeds the image size limit.");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new GenerationException("The image API returned an invalid base64 image.");
        }
        if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
            throw new GenerationException("The generated image is empty or exceeds the image size limit.");
        return bytes;
    }

    private static void AddImage(List<byte[]> images, byte[] image, int requestedCount)
    {
        if (images.Count >= requestedCount || images.Sum(value => (long)value.Length) + image.Length > 128L * 1024 * 1024)
            throw new GenerationException("The image API returned more image data than requested or allowed.");
        images.Add(image);
    }

    private static string? ReadUsage(JsonElement root) => root.TryGetProperty("usage", out var usage)
        && usage.ValueKind == JsonValueKind.Object ? usage.GetRawText() : null;

    private static string? CountWarning(int received, int requested) => received < requested
        ? $"Received only {received} of {requested} requested images. The available images have been kept; a new generation may be billed separately."
        : null;

    private static string CombineWarnings(string? first, string second) => first is null ? second : $"{first} {second}";

    private static void RequireChoice(string value, string name, params string[] choices)
    {
        if (!choices.Contains(value, StringComparer.Ordinal))
            throw new ArgumentException($"Choose a supported {name} value.");
    }

    private static void ValidateSize(string model, string size)
    {
        if (size == "auto")
            return;
        if (!PromptService.TryParseSize(size, out var width, out var height))
            throw new ArgumentException("Use auto or a size written as WIDTHxHEIGHT.");

        if (IsFlexibleSizeModel(model))
        {
            var pixels = (long)width * height;
            var ratio = Math.Max(width, height) / (double)Math.Min(width, height);
            if (width % 16 != 0 || height % 16 != 0 || Math.Max(width, height) > 3840
                || ratio > 3 || pixels is < 655_360 or > 8_294_400)
                throw new ArgumentException("This model requires dimensions divisible by 16, a 1:3 to 3:1 aspect ratio, and 655,360 to 8,294,400 total pixels within a 3,840-pixel edge limit.");
            return;
        }

        if (IsKnownGptImageModel(model) && size is not ("1024x1024" or "1536x1024" or "1024x1536"))
            throw new ArgumentException("This model supports auto, 1024x1024, 1536x1024, or 1024x1536.");
    }

    private static bool IsFlexibleSizeModel(string model) => model is "gpt-image-2" or "gpt-image-2.5-sunburst" or "gpt-image-2.5-flare"
        || model.StartsWith("gpt-image-2-", StringComparison.Ordinal)
        || model.StartsWith("gpt-image-2.5-sunburst-", StringComparison.Ordinal)
        || model.StartsWith("gpt-image-2.5-flare-", StringComparison.Ordinal);

    private static bool IsHighQualityModel(string model) => model is "gpt-image-2.5-sunburst" or "gpt-image-2.5-flare"
        || model.StartsWith("gpt-image-2.5-sunburst-", StringComparison.Ordinal)
        || model.StartsWith("gpt-image-2.5-flare-", StringComparison.Ordinal);

    private static bool IsKnownGptImageModel(string model) => IsFlexibleSizeModel(model)
        || model is "gpt-image-1" or "gpt-image-1-mini" or "gpt-image-1.5" or "chatgpt-image-latest";

    private static GenerationException StatusError(HttpStatusCode status) => new(status switch
    {
        HttpStatusCode.Unauthorized => "Authentication failed (401). Check the API key.",
        HttpStatusCode.Forbidden => "Access denied (403). Check model and account access.",
        HttpStatusCode.TooManyRequests => "The API rejected this request because of rate or account limits (429). Check the account before retrying.",
        HttpStatusCode.BadRequest => "The API rejected the request (400). Check model, image size, and generation parameters.",
        HttpStatusCode.NotFound => "The API endpoint or model was not found (404). Check the base URL and model ID.",
        HttpStatusCode.PaymentRequired => "The API reported insufficient account credit (402).",
        _ when (int)status is >= 300 and < 400 => "The API redirected the request. Enter the final HTTPS API base URL directly.",
        _ => $"The image API returned HTTP {((int)status).ToString(CultureInfo.InvariantCulture)}."
    });

    public void Dispose()
    {
        if (ownsClient)
            client.Dispose();
        if (ownsImageDownloadClient)
            imageDownloadClient.Dispose();
    }

    private sealed class LimitedReadStream(Stream inner, long limit) : Stream
    {
        private long bytesRead;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => bytesRead; set => throw new NotSupportedException(); }

        private int Count(int count)
        {
            bytesRead += count;
            if (bytesRead > limit)
                throw new GenerationException("The image API response exceeds the download limit.");
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
