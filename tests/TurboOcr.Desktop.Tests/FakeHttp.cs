using System.Net;
using System.Text;

namespace TurboOcr.Desktop.Tests;

/// <summary>Handler HTTP stub untuk test tanpa jaringan.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    readonly Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> _handler;
    public List<HttpRequestMessage> Requests { get; } = new();
    public List<byte[]> RequestBodies { get; } = new();

    public FakeHttp(Func<HttpRequestMessage, int, HttpResponseMessage> handler)
        : this((req, i, _) => Task.FromResult(handler(req, i)))
    {
    }

    public FakeHttp(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestBodies.Add(request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken));
        Requests.Add(request);
        return await _handler(request, Requests.Count, cancellationToken);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(string text, HttpStatusCode status, string mediaType = "text/plain")
        => new(status) { Content = new StringContent(text, Encoding.UTF8, mediaType) };
}
