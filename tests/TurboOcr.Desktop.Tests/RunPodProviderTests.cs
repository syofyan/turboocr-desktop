using System.Net;
using System.Text.Json;
using TurboOcr.Desktop.Domain;
using TurboOcr.Desktop.Infrastructure.RunPod;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class RunPodProviderTests
{
    const string Base = "https://api.runpod.io";
    const string PodJson = """
    {
      "id":"pod-123","name":"turboocr-test","status":"RUNNING",
      "image":"kapteng/dtractor-turboocr:v1.0.4","createdAt":"2026-12-31T01:02:03Z",
      "gpu":{"id":"NVIDIA GeForce RTX 5090"},
      "runtime":{"uptime":42}
    }
    """;

    static ProviderCredential Cred() => new() { ApiKey = "rp-secret" };

    static WorkspaceSpec Spec() => new()
    {
        Name = "turboocr-test",
        Image = "kapteng/dtractor-turboocr:v1.0.4",
        ComputeOptionKey = "sm120-5090",
        Environment = new Dictionary<string, string> { ["TURBOOCR_API_KEY"] = "box-key" },
        DiskGb = 50,
        ExposedPort = 8090,
    };

    [Fact]
    public async Task CreateWorkspace_PostsPodWithExposedPort8090AndBuildsProxyUrlOn8090()
    {
        string? body = null;
        var http = new FakeHttp((req, _) =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/v2/pods")
            {
                body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(PodJson, HttpStatusCode.Created);
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.Equal("pod-123", ws.Id);
        Assert.Equal("runpod", ws.ProviderKey);
        Assert.Equal("https://pod-123-8090.proxy.runpod.net", ws.ProxyBaseUrl);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.4", ws.Image);
        Assert.Equal("sm120-5090", ws.ComputeOptionKey);
        Assert.Equal(WorkspaceStatus.Running, ws.Status);
        Assert.Equal(DateTimeOffset.Parse("2026-12-31T01:02:03Z"), ws.CreatedAtUtc);

        using var doc = JsonDocument.Parse(body!);
        var root = doc.RootElement;
        Assert.Equal("turboocr-test", root.GetProperty("name").GetString());
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.4", root.GetProperty("image").GetString());
        Assert.Equal("SECURE", root.GetProperty("cloud").GetString());
        Assert.Equal(50, root.GetProperty("disk").GetInt32());
        Assert.Equal("NVIDIA GeForce RTX 5090", root.GetProperty("gpu").GetProperty("id").GetString());
        Assert.Equal(1, root.GetProperty("gpu").GetProperty("count").GetInt32());
        Assert.Equal("8090/http", root.GetProperty("ports")[0].GetString());
        Assert.Equal("box-key", root.GetProperty("env").GetProperty("TURBOOCR_API_KEY").GetString());

        var req = http.Requests[0];
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal("rp-secret", req.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task CreateWorkspace_CustomProxyPort_IsParameterized()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(PodJson));
        var provider = new RunPodProvider(new HttpClient(http), Base, proxyPort: 9090);

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.Equal("https://pod-123-9090.proxy.runpod.net", ws.ProxyBaseUrl);
    }

    [Fact]
    public async Task CreateWorkspace_UnknownComputeOption_Throws()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(PodJson));
        var provider = new RunPodProvider(new HttpClient(http), Base);
        var spec = new WorkspaceSpec { Name = "x", Image = "img", ComputeOptionKey = "nope", Environment = new() };

        await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), spec));
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task CreateWorkspace_ErrorResponse_ParsesMessageWithoutLeakingKey()
    {
        var http = new FakeHttp((_, _) =>
            FakeHttp.Json("{\"title\":\"Bad Request\",\"detail\":\"insufficient balance\"}", HttpStatusCode.BadRequest));
        var provider = new RunPodProvider(new HttpClient(http), Base);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("RunPod HTTP 400", ex.Message);
        Assert.Contains("insufficient balance", ex.Message);
        Assert.DoesNotContain("rp-secret", ex.Message);
        // Respons HTTP error eksplisit berarti pod tidak dibuat: jangan panggil list/delete cleanup.
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task CreateWorkspace_NetworkFailureAfterPost_CleansUpOrphanPodByName()
    {
        var deleted = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/v2/pods")
                throw new HttpRequestException("connection reset");
            if (req.Method == HttpMethod.Get && path == "/v2/pods")
                return FakeHttp.Json("{\"pods\":[{\"id\":\"other\",\"name\":\"other\"},{\"id\":\"pod-orphan\",\"name\":\"turboocr-test\"}]}");
            if (req.Method == HttpMethod.Delete && path == "/v2/pods/pod-orphan")
            {
                deleted.Add("pod-orphan");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Equal(new[] { "pod-orphan" }, deleted);
        var listReq = http.Requests.Single(r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath == "/v2/pods");
        Assert.Equal("rp-secret", listReq.Headers.Authorization!.Parameter);
        var deleteReq = http.Requests.Single(r => r.Method == HttpMethod.Delete);
        Assert.Equal("rp-secret", deleteReq.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task CreateWorkspace_CancelAfterPost_CleansUpOrphanAndRethrowsCancellation()
    {
        using var cts = new CancellationTokenSource();
        var deleted = false;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/v2/pods")
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
            if (req.Method == HttpMethod.Get && path == "/v2/pods")
                return FakeHttp.Json("{\"pods\":[{\"id\":\"pod-orphan\",\"name\":\"turboocr-test\"}]}");
            if (req.Method == HttpMethod.Delete && path == "/v2/pods/pod-orphan")
            {
                deleted = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.CreateWorkspaceAsync(Cred(), Spec(), cts.Token));

        Assert.True(deleted);
    }

    [Fact]
    public async Task CreateWorkspace_CleanupFails_SurfacesCleanupFailureWithoutLeakingKey()
    {
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/v2/pods")
                throw new HttpRequestException("connection reset");
            if (req.Method == HttpMethod.Get && path == "/v2/pods")
                return FakeHttp.Text("list failed", HttpStatusCode.InternalServerError);
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Contains("pembersihan", ex.Message);
        Assert.Contains("dashboard RunPod", ex.Message);
        Assert.DoesNotContain("rp-secret", ex.Message);
    }

    [Fact]
    public async Task ValidateCredentials_RequiresKeyAndCallsPodsEndpoint()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json("{\"pods\":[]}"));
        var provider = new RunPodProvider(new HttpClient(http), Base);

        await provider.ValidateCredentialsAsync(Cred());

        Assert.Equal($"{Base}/v2/pods", http.Requests[0].RequestUri!.ToString());
        Assert.Equal("rp-secret", http.Requests[0].Headers.Authorization!.Parameter);
        await Assert.ThrowsAsync<CloudProviderException>(() => provider.ValidateCredentialsAsync(new ProviderCredential { ApiKey = "" }));
    }

    [Fact]
    public async Task GetWorkspace_404ReturnsNull_AndParsesStoppedStatus()
    {
        var http = new FakeHttp((req, _) =>
            req.RequestUri!.AbsolutePath.EndsWith("/missing")
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : FakeHttp.Json(PodJson.Replace("RUNNING", "EXITED")));
        var provider = new RunPodProvider(new HttpClient(http), Base);

        Assert.Null(await provider.GetWorkspaceAsync(Cred(), "missing"));
        var ws = await provider.GetWorkspaceAsync(Cred(), "pod-123");
        Assert.NotNull(ws);
        Assert.Equal(WorkspaceStatus.Stopped, ws!.Status);
        Assert.Equal("https://pod-123-8090.proxy.runpod.net", ws.ProxyBaseUrl);
    }

    [Fact]
    public async Task Lifecycle_StartStopTerminate_CallExpectedEndpointsAndTolerate404()
    {
        var calls = new List<string>();
        var bodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Content != null) bodies.Add(req.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (req.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);

        await provider.StartWorkspaceAsync(Cred(), "pod-123");
        await provider.StopWorkspaceAsync(Cred(), "pod-123");
        await provider.TerminateWorkspaceAsync(Cred(), "pod-123");

        Assert.Equal(new[]
        {
            "POST /v2/pods/pod-123/action",
            "POST /v2/pods/pod-123/action",
            "DELETE /v2/pods/pod-123",
        }, calls);
        Assert.Equal("{\"action\":\"start\"}", bodies[0]);
        Assert.Equal("{\"action\":\"stop\"}", bodies[1]);
    }

    [Fact]
    public void ComputeOptions_IncludeAllRequestedBlackwellAndAdaOptions()
    {
        var provider = new RunPodProvider(new HttpClient(new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.OK))), Base);

        Assert.Equal(
            new[]
            {
                ("sm120-pro4000", "sm_120", "24 GB VRAM", 0.57),
                ("sm120-pro4500", "sm_120", "32 GB VRAM", 0.72),
                ("sm120-5090", "sm_120", "32 GB VRAM", 1.39),
                ("sm89-ada5000", "sm_89", "32 GB VRAM", 0.83),
                ("sm89-4090", "sm_89", "24 GB VRAM", 0.89),
                ("sm89-ada6000", "sm_89", "48 GB VRAM", 1.09),
            },
            provider.ComputeOptions.Select(o => (o.Key, o.FamilyKey, o.Subtitle, o.PricePerHour)));
        Assert.Equal(3, provider.ComputeOptions.Count(o => o.FamilyTitle == "Blackwell · sm_120"));
        Assert.Equal(3, provider.ComputeOptions.Count(o => o.FamilyTitle == "Ada · sm_89"));
        Assert.Single(provider.ComputeOptions, o => o.IsRecommended && o.Key == "sm120-5090");
    }

    [Theory]
    [InlineData("sm120-pro4000", "NVIDIA RTX PRO 4000 Blackwell")]
    [InlineData("sm120-pro4500", "NVIDIA RTX PRO 4500 Blackwell")]
    [InlineData("sm120-5090", "NVIDIA GeForce RTX 5090")]
    [InlineData("sm89-ada5000", "NVIDIA RTX 5000 Ada Generation")]
    [InlineData("sm89-4090", "NVIDIA GeForce RTX 4090")]
    [InlineData("sm89-ada6000", "NVIDIA RTX 6000 Ada Generation")]
    public async Task CreateWorkspace_MapsEachOptionToRunPodGpuId(string optionKey, string expectedGpuId)
    {
        string? body = null;
        var http = new FakeHttp((req, _) =>
        {
            if (req.Method == HttpMethod.Post)
            {
                body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(PodJson);
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);
        var spec = new WorkspaceSpec
        {
            Name = "turboocr-test",
            Image = "kapteng/dtractor-turboocr:v1.0.4",
            ComputeOptionKey = optionKey,
            Environment = new Dictionary<string, string> { ["TURBOOCR_API_KEY"] = "box-key" },
            DiskGb = 50,
            ExposedPort = 8090,
        };

        await provider.CreateWorkspaceAsync(Cred(), spec);

        using var doc = JsonDocument.Parse(body!);
        Assert.Equal(expectedGpuId, doc.RootElement.GetProperty("gpu").GetProperty("id").GetString());
    }

    [Fact]
    public async Task GetLivePricing_ParsesCatalogPriceAvailabilityAndSecureFlag()
    {
        var http = new FakeHttp((req, _) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/v2/catalog/gpus")
            {
                return FakeHttp.Json("""
                {"gpus":[
                  {"id":"NVIDIA GeForce RTX 5090","secure":true,"availability":"HIGH","price":{"secure":1.55}},
                  {"id":"NVIDIA GeForce RTX 4090","secure":true,"availability":"NONE","price":{"secure":0.95}},
                  {"id":"NVIDIA RTX PRO 4000 Blackwell","secure":false,"availability":"HIGH","price":{"secure":0.60}}
                ]}
                """);
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new RunPodProvider(new HttpClient(http), Base);

        var quotes = await provider.GetLivePricingAsync(Cred());

        var q5090 = quotes.Single(q => q.ComputeOptionKey == "sm120-5090");
        Assert.Equal(1.55, q5090.PricePerHour, 3);
        Assert.Equal("HIGH", q5090.Availability);
        Assert.True(q5090.Available);
        var q4090 = quotes.Single(q => q.ComputeOptionKey == "sm89-4090");
        Assert.Equal(0.95, q4090.PricePerHour, 3);
        Assert.Equal("NONE", q4090.Availability);
        Assert.False(q4090.Available);
        var qPro = quotes.Single(q => q.ComputeOptionKey == "sm120-pro4000");
        Assert.Equal("NONE", qPro.Availability);
        Assert.False(qPro.Available);
        Assert.Equal("Bearer", http.Requests[0].Headers.Authorization!.Scheme);
        Assert.Contains("include=AVAILABILITY", http.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public void Metadata_ReflectsRunPodBillingAndGpuOptions()
    {
        var provider = new RunPodProvider(new HttpClient(new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.OK))), Base);

        Assert.True(provider.BillsFromRequestStart);
        Assert.Contains(provider.ComputeOptions, o => o.Key == "sm120-5090");
        Assert.Equal("box-key", provider.BuildEnvironment("box-key")["TURBOOCR_API_KEY"]);
        Assert.Empty(provider.BuildProxyHeaders(Cred()));
    }
}
