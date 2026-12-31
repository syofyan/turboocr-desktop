using System.Net;
using System.Text;
using System.Text.Json;
using TurboOcr.Desktop.Domain;
using TurboOcr.Desktop.Infrastructure.Ocr;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class TurboOcrClientTests : IDisposable
{
    readonly string _pdf = Path.Combine(Path.GetTempPath(), $"turbo-ocr-test-{Guid.NewGuid():N}.pdf");

    public TurboOcrClientTests() => File.WriteAllBytes(_pdf, Encoding.ASCII.GetBytes("%PDF-1.4\n"));

    public void Dispose()
    {
        if (File.Exists(_pdf)) File.Delete(_pdf);
    }

    static readonly string JsonResponse =
        """{"pages":[{"page":1,"tables":[{"html":"<table></table>"},{"html":"<table></table>"}]},{"page":2,"tables":[]},{"page":3,"tables":[{"html":"<table></table>"}]}]}""";

    static readonly string MarkdownResponse =
        """{"pages":[{"page":1,"markdown":"# A\n<table><tr><td>x</td></tr></table>"},{"page":2,"markdown":"plain text"}]}""";

    [Fact]
    public async Task RecognizeJsonAsync_UsesExactEndpointQueryAndAuthHeader()
    {
        var http = new FakeHttp((req, _) => FakeHttp.Json(JsonResponse));
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example/", "secret-key", delay: (_, _) => Task.CompletedTask);

        var result = await client.RecognizeJsonAsync(_pdf, 120);

        var req = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://box.example/ocr/pdf?mode=ocr&layout=1&tables=1&dpi=120", req.RequestUri!.ToString());
        Assert.Equal("application/pdf", req.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal("secret-key", req.Headers.Authorization!.Parameter);
        Assert.Equal(3, result.PageCount);
        Assert.Equal(2, result.TablePageCount);
        Assert.Equal(3, result.TableCount);
        Assert.Equal(JsonResponse, result.RawJson);
    }

    [Fact]
    public async Task RecognizeMarkdownAsync_UsesExactEndpointQueryAndJoinsPages()
    {
        var http = new FakeHttp((req, _) => FakeHttp.Json(MarkdownResponse));
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "k", delay: (_, _) => Task.CompletedTask);

        var result = await client.RecognizeMarkdownAsync(_pdf, 150);

        var req = Assert.Single(http.Requests);
        Assert.Equal("https://box.example/ocr/pdf?markdown=1&as_pages=1&dpi=150&mode=ocr", req.RequestUri!.ToString());
        Assert.Equal(2, result.PageCount);
        Assert.Equal(1, result.TablePageCount);
        Assert.Equal(2, result.Pages.Count);
        Assert.Contains("<table>", result.Markdown);
        Assert.Contains("plain text", result.Markdown);
        Assert.EndsWith("\n", result.Markdown);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task RecognizeJsonAsync_RetriesTransientStatusesThenSucceeds(HttpStatusCode transient)
    {
        var delays = new List<TimeSpan>();
        var http = new FakeHttp((_, attempt) => attempt < 3
            ? FakeHttp.Text("busy", transient)
            : FakeHttp.Json(JsonResponse));
        var client = new HttpTurboOcrClient(
            new HttpClient(http), "https://box.example", "k",
            new TurboOcrClientOptions { MaxAttempts = 3, BaseRetryDelay = TimeSpan.FromMilliseconds(10) },
            (span, _) => { delays.Add(span); return Task.CompletedTask; });

        var result = await client.RecognizeJsonAsync(_pdf, 120);

        Assert.Equal(3, http.Requests.Count);
        Assert.Equal(3, result.PageCount);
        Assert.Equal(2, delays.Count);
        Assert.True(delays[1] > delays[0]);
    }

    [Fact]
    public async Task RecognizeJsonAsync_DoesNotRetryClientErrors()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Text("unauthorized", HttpStatusCode.Unauthorized));
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "k", delay: (_, _) => Task.CompletedTask);

        var ex = await Assert.ThrowsAsync<OcrBoxException>(() => client.RecognizeJsonAsync(_pdf, 120));

        Assert.Equal(401, ex.StatusCode);
        Assert.Single(http.Requests);
        Assert.DoesNotContain("k", http.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task RecognizeJsonAsync_ThrowsAfterTransientAttemptsExhausted()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Text("unavailable", HttpStatusCode.ServiceUnavailable));
        var client = new HttpTurboOcrClient(
            new HttpClient(http), "https://box.example", "k",
            new TurboOcrClientOptions { MaxAttempts = 3, BaseRetryDelay = TimeSpan.FromMilliseconds(1) },
            (_, _) => Task.CompletedTask);

        var ex = await Assert.ThrowsAsync<OcrBoxException>(() => client.RecognizeJsonAsync(_pdf, 120));

        Assert.Equal(503, ex.StatusCode);
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task RecognizeJsonAsync_RetriesAfterTimeoutThenSucceeds()
    {
        var http = new FakeHttp(async (req, attempt, ct) =>
        {
            if (attempt == 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            return FakeHttp.Json(JsonResponse);
        });
        var client = new HttpTurboOcrClient(
            new HttpClient(http), "https://box.example", "k",
            new TurboOcrClientOptions
            {
                MaxAttempts = 2,
                BaseRetryDelay = TimeSpan.FromMilliseconds(1),
                RequestTimeout = TimeSpan.FromMilliseconds(60),
            },
            (_, _) => Task.CompletedTask);

        var result = await client.RecognizeJsonAsync(_pdf, 120);

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal(3, result.PageCount);
    }

    [Fact]
    public async Task RecognizeJsonAsync_RethrowsCallerCancellationWithoutRetry()
    {
        using var cts = new CancellationTokenSource();
        var http = new FakeHttp((_, _) =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return FakeHttp.Json(JsonResponse);
        });
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "k", delay: (_, _) => Task.CompletedTask);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RecognizeJsonAsync(_pdf, 120, cts.Token));
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task RecognizeJsonAsync_InvalidResponse_ThrowsOcrBoxException()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json("{\"error\":\"nope\"}"));
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "k", delay: (_, _) => Task.CompletedTask);

        var ex = await Assert.ThrowsAsync<OcrBoxException>(() => client.RecognizeJsonAsync(_pdf, 120));

        Assert.Contains("pages", ex.Message);
    }

    [Fact]
    public async Task RecognizeImageJsonAsync_UsesRawEndpointContentTypeAndWrapsIntoPagesEnvelope()
    {
        var png = Path.Combine(Path.GetTempPath(), $"turbo-ocr-test-{Guid.NewGuid():N}.PNG");
        File.WriteAllBytes(png, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        try
        {
            const string raw = """{"results":[{"id":0,"text":"Halo","confidence":0.98,"bounding_box":[[1,1],[2,1],[2,2],[1,2]]}],"layout":[{"id":0,"class":"text"}],"tables":[{"html":"<table></table>"}]}""";
            var http = new FakeHttp((_, _) => FakeHttp.Json(raw));
            var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "secret-key", delay: (_, _) => Task.CompletedTask);

            var result = await client.RecognizeImageJsonAsync(png);

            var req = Assert.Single(http.Requests);
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://box.example/ocr/raw?layout=1&tables=1", req.RequestUri!.ToString());
            Assert.Equal("image/png", req.Content!.Headers.ContentType!.MediaType);
            Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
            Assert.Equal("secret-key", req.Headers.Authorization!.Parameter);
            Assert.Equal(1, result.PageCount);
            Assert.Equal(1, result.TablePageCount);
            Assert.Equal(1, result.TableCount);
            using var doc = JsonDocument.Parse(result.RawJson);
            var page = doc.RootElement.GetProperty("pages")[0];
            Assert.Equal("Halo", page.GetProperty("results")[0].GetProperty("text").GetString());
            Assert.Equal(1, page.GetProperty("tables").GetArrayLength());
        }
        finally
        {
            File.Delete(png);
        }
    }

    [Theory]
    [InlineData(".jpg", "image/jpeg")]
    [InlineData(".jpeg", "image/jpeg")]
    [InlineData(".png", "image/png")]
    [InlineData(".webp", "image/webp")]
    [InlineData(".bmp", "image/bmp")]
    [InlineData(".tiff", "image/tiff")]
    public async Task RecognizeImageMarkdownAsync_UsesMarkdownEndpointAndMatchesImageContentType(string ext, string mediaType)
    {
        var image = Path.Combine(Path.GetTempPath(), $"turbo-ocr-test-{Guid.NewGuid():N}{ext}");
        File.WriteAllBytes(image, new byte[] { 1, 2, 3 });
        try
        {
            var http = new FakeHttp((_, _) => FakeHttp.Text("<table><tr><td>x</td></tr></table>\n", HttpStatusCode.OK, "text/markdown"));
            var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "secret-key", delay: (_, _) => Task.CompletedTask);

            var result = await client.RecognizeImageMarkdownAsync(image);

            var req = Assert.Single(http.Requests);
            Assert.Equal("https://box.example/ocr/markdown?embed=1", req.RequestUri!.ToString());
            Assert.Equal(mediaType, req.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(1, result.PageCount);
            Assert.Equal(1, result.TablePageCount);
            Assert.Contains("<table>", result.Markdown);
        }
        finally
        {
            File.Delete(image);
        }
    }

    [Fact]
    public async Task HealthChecks_ArePublicAndReportStatus()
    {
        var http = new FakeHttp((req, _) => req.RequestUri!.AbsolutePath switch
        {
            "/health/live" => new HttpResponseMessage(HttpStatusCode.OK),
            "/health/ready" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "secret", delay: (_, _) => Task.CompletedTask);

        Assert.True(await client.CheckLiveAsync());
        Assert.False(await client.CheckReadyAsync());
        Assert.Equal("https://box.example/health/live", http.Requests[0].RequestUri!.ToString());
        Assert.Equal("https://box.example/health/ready", http.Requests[1].RequestUri!.ToString());
        Assert.All(http.Requests, r => Assert.Null(r.Headers.Authorization));
    }

    [Fact]
    public async Task HealthChecks_NetworkFailure_ReturnsFalse()
    {
        var http = new FakeHttp((_, _) => throw new HttpRequestException("connection refused"));
        var client = new HttpTurboOcrClient(new HttpClient(http), "https://box.example", "secret", delay: (_, _) => Task.CompletedTask);

        Assert.False(await client.CheckLiveAsync());
        Assert.False(await client.CheckReadyAsync());
    }
}
