using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using TurboOcr.Desktop.Application.Ports;
using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.Infrastructure.Ocr;

public sealed class TurboOcrClientOptions
{
    public int MaxAttempts { get; init; } = 4;
    public TimeSpan BaseRetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan HealthTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Adapter HTTP untuk box TurboOCR: health publik, OCR JSON (layout+tables),
/// dan Markdown langsung (as_pages). Retry untuk 429/5xx transitif dan timeout.
/// API key tidak pernah ditulis ke log/pesan error.
/// </summary>
public sealed class HttpTurboOcrClient : ITurboOcrClient
{
    static readonly HashSet<HttpStatusCode> TransientStatuses = new()
    {
        HttpStatusCode.TooManyRequests,
        HttpStatusCode.InternalServerError,
        HttpStatusCode.BadGateway,
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.GatewayTimeout,
    };

    readonly HttpClient _http;
    readonly string _baseUrl;
    readonly string _apiKey;
    readonly TurboOcrClientOptions _options;
    readonly Func<TimeSpan, CancellationToken, Task> _delay;
    readonly Dictionary<string, string> _extraHeaders;

    public HttpTurboOcrClient(
        HttpClient http,
        string baseUrl,
        string apiKey,
        TurboOcrClientOptions? options = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        _http = http;
        _baseUrl = (baseUrl ?? "").TrimEnd('/');
        _apiKey = apiKey ?? "";
        _options = options ?? new TurboOcrClientOptions();
        _delay = delay ?? Task.Delay;
        _extraHeaders = extraHeaders is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(extraHeaders, StringComparer.OrdinalIgnoreCase);
    }

    public Task<bool> CheckLiveAsync(CancellationToken ct = default) => CheckHealthAsync("/health/live", ct);

    public Task<bool> CheckReadyAsync(CancellationToken ct = default) => CheckHealthAsync("/health/ready", ct);

    public Task<OcrJsonResult> RecognizeJsonAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
        SendWithRetryAsync(
            pdfPath,
            $"/ocr/pdf?mode=ocr&layout=1&tables=1&dpi={dpi}",
            "application/pdf",
            ParseJsonResponse,
            ct);

    public Task<OcrMarkdownResult> RecognizeMarkdownAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
        SendWithRetryAsync(
            pdfPath,
            $"/ocr/pdf?markdown=1&as_pages=1&dpi={dpi}&mode=ocr",
            "application/pdf",
            ParseMarkdownResponse,
            ct);

    public Task<OcrJsonResult> RecognizeImageJsonAsync(string imagePath, CancellationToken ct = default) =>
        SendWithRetryAsync(
            imagePath,
            "/ocr/raw?layout=1&tables=1",
            ContentTypeForImage(imagePath),
            ParseImageJsonResponse,
            ct);

    public Task<OcrMarkdownResult> RecognizeImageMarkdownAsync(string imagePath, CancellationToken ct = default) =>
        SendWithRetryAsync(
            imagePath,
            "/ocr/markdown?embed=1",
            ContentTypeForImage(imagePath),
            ParseImageMarkdownResponse,
            ct);

    static string ContentTypeForImage(string imagePath) =>
        Path.GetExtension(imagePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".tif" or ".tiff" => "image/tiff",
            _ => "application/octet-stream",
        };

    async Task<bool> CheckHealthAsync(string path, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.HealthTimeout);
            using var req = new HttpRequestMessage(HttpMethod.Get, BuildUri(path));
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    async Task<T> SendWithRetryAsync<T>(string filePath, string relativeUrl, string contentType, Func<string, T> parse, CancellationToken ct)
    {
        var maxAttempts = Math.Max(1, _options.MaxAttempts);
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.RequestTimeout);
            using var req = NewOcrRequest(relativeUrl, filePath, contentType);
            try
            {
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                    return parse(body);

                if (TransientStatuses.Contains(resp.StatusCode) && attempt < maxAttempts)
                {
                    await _delay(DelayFor(resp, attempt), ct).ConfigureAwait(false);
                    continue;
                }
                throw new OcrBoxException((int)resp.StatusCode, body);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Timeout per-attempt: retry bila masih ada kesempatan.
                if (attempt >= maxAttempts)
                    throw new OcrBoxException(0, $"Permintaan OCR melewati batas waktu setelah {_options.RequestTimeout.TotalSeconds:0} detik.");
                await _delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                if (attempt >= maxAttempts)
                    throw new OcrBoxException(0, $"Gagal menghubungi box TurboOCR: {ex.Message}");
                await _delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
        }
    }

    HttpRequestMessage NewOcrRequest(string relativeUrl, string filePath, string contentType)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, BuildUri(relativeUrl));
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
        foreach (var h in _extraHeaders)
            req.Headers.TryAddWithoutValidation(h.Key, h.Value);

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        req.Content = content;
        return req;
    }

    Uri BuildUri(string relativePath) => new(_baseUrl + "/" + relativePath.TrimStart('/'));

    TimeSpan DelayFor(HttpResponseMessage resp, int attempt)
    {
        var retryAfter = resp.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta > _options.MaxRetryDelay ? _options.MaxRetryDelay : delta;
        if (retryAfter?.Date is { } date)
        {
            var until = date - DateTimeOffset.UtcNow;
            if (until > TimeSpan.Zero)
                return until > _options.MaxRetryDelay ? _options.MaxRetryDelay : until;
        }
        return Backoff(attempt);
    }

    TimeSpan Backoff(int attempt)
    {
        var ms = _options.BaseRetryDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, attempt - 1));
        if (ms > _options.MaxRetryDelay.TotalMilliseconds) ms = _options.MaxRetryDelay.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(ms);
    }

    static OcrJsonResult ParseJsonResponse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("pages", out var pages) ||
                pages.ValueKind != JsonValueKind.Array)
            {
                throw new OcrBoxException(0, "Respons JSON TurboOCR tidak berisi pages[].");
            }

            var pageCount = 0;
            var tablePages = 0;
            var tables = 0;
            foreach (var page in pages.EnumerateArray())
            {
                pageCount++;
                if (page.ValueKind != JsonValueKind.Object) continue;
                if (!page.TryGetProperty("tables", out var pageTables) || pageTables.ValueKind != JsonValueKind.Array)
                    continue;
                var count = pageTables.GetArrayLength();
                if (count <= 0) continue;
                tablePages++;
                tables += count;
            }
            return new OcrJsonResult(body, pageCount, tablePages, tables);
        }
        catch (JsonException ex)
        {
            throw new OcrBoxException(0, "Respons JSON TurboOCR tidak valid: " + ex.Message);
        }
    }

    static OcrJsonResult ParseImageJsonResponse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new OcrBoxException(0, "Respons JSON gambar TurboOCR tidak valid.");

            if (root.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array)
                return ParseJsonResponse(body);

            var tablesCount = 0;
            if (root.TryGetProperty("tables", out var tables) && tables.ValueKind == JsonValueKind.Array)
                tablesCount = tables.GetArrayLength();

            var pageObject = new JsonObject
            {
                ["page"] = 1,
                ["page_index"] = 0,
            };
            foreach (var prop in root.EnumerateObject())
                pageObject[prop.Name] = JsonNode.Parse(prop.Value.GetRawText());

            var envelope = new JsonObject
            {
                ["pages"] = new JsonArray(pageObject),
            };
            return new OcrJsonResult(envelope.ToJsonString(), 1, tablesCount > 0 ? 1 : 0, tablesCount);
        }
        catch (JsonException ex)
        {
            throw new OcrBoxException(0, "Respons JSON gambar TurboOCR tidak valid: " + ex.Message);
        }
    }

    static OcrMarkdownResult ParseImageMarkdownResponse(string body)
    {
        var markdown = body ?? "";
        var tablePages = markdown.Contains("<table", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        return new OcrMarkdownResult(markdown, new[] { markdown }, 1, tablePages);
    }

    static OcrMarkdownResult ParseMarkdownResponse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("pages", out var pages) ||
                pages.ValueKind != JsonValueKind.Array)
            {
                throw new OcrBoxException(0, "Respons markdown TurboOCR tidak berisi pages[].");
            }

            var pageMarkdowns = new List<string>();
            var tablePages = 0;
            foreach (var page in pages.EnumerateArray())
            {
                var md = "";
                if (page.ValueKind == JsonValueKind.Object &&
                    page.TryGetProperty("markdown", out var mdEl) &&
                    mdEl.ValueKind == JsonValueKind.String)
                {
                    md = mdEl.GetString() ?? "";
                }
                pageMarkdowns.Add(md);
                if (md.Contains("<table", StringComparison.OrdinalIgnoreCase))
                    tablePages++;
            }

            var combined = pageMarkdowns.Count == 0
                ? ""
                : string.Join("\n\n", pageMarkdowns.Select(p => p.TrimEnd())) + "\n";
            return new OcrMarkdownResult(combined, pageMarkdowns, pageMarkdowns.Count, tablePages);
        }
        catch (JsonException ex)
        {
            throw new OcrBoxException(0, "Respons markdown TurboOCR tidak valid: " + ex.Message);
        }
    }
}

public sealed class TurboOcrClientFactory : ITurboOcrClientFactory
{
    readonly HttpClient _http;
    readonly TurboOcrClientOptions? _options;
    readonly Func<TimeSpan, CancellationToken, Task>? _delay;

    public TurboOcrClientFactory(HttpClient http, TurboOcrClientOptions? options = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _options = options;
        _delay = delay;
    }

    public ITurboOcrClient Create(string baseUrl, string apiKey, IReadOnlyDictionary<string, string>? extraHeaders = null) =>
        new HttpTurboOcrClient(_http, baseUrl, apiKey, _options, _delay, extraHeaders);
}
