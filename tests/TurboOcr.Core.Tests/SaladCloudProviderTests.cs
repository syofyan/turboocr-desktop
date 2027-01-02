using System.Net;
using System.Text;
using System.Text.Json;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.Salad;
using Xunit;

namespace TurboOcr.Core.Tests;

public class SaladCloudProviderTests
{
    const string Base = "https://api.salad.com/api/public";
    const string Org = "my-org";
    const string Project = "default";

    static ProviderCredential Cred() => new()
    {
        ApiKey = "salad-secret",
        Organization = Org,
        Project = Project,
        CountryCodes = new[] { "US", "JP" },
        Priority = "low",
    };

    static WorkspaceSpec Spec() => new()
    {
        Name = "turboocr-test",
        Image = "kapteng/dtractor-turboocr:v1.0.4",
        ComputeOptionKey = "sm120-5090",
        Environment = new Dictionary<string, string> { ["TURBOOCR_API_KEY"] = "box-key-123" },
        DiskGb = 50,
        ExposedPort = 8090,
    };

    static string CatalogJson => """
    {"items":[
      {"id":"gpu-5090","name":"RTX 5090 (32 GB)","prices":[{"priority":"low","price":"0.37"}]},
      {"id":"gpu-4090","name":"RTX 4090 (24 GB)","prices":[{"priority":"low","price":"0.25"}]}
    ]}
    """;

    static string ContainerJson(string name, string status = "running", string dns = "abc.salad.cloud", string image = "kapteng/dtractor-turboocr:v1.0.4") => $$$"""
    {
      "name":"{{{name}}}",
      "display_name":"{{{name}}}",
      "current_state":{"status":"{{{status}}}"},
      "restart_policy":"never",
      "networking":{"dns":"{{{dns}}}"},
      "container":{"image":"{{{image}}}","environment_variables":{"TURBOOCR_API_KEY":"box-key-123"}}
    }
    """;

    [Fact]
    public async Task CreateWorkspace_PostsContainerGroupWithProbesEnvAndStartsIt()
    {
        string? createBody = null;
        var started = false;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path.EndsWith("/gpu-classes"))
                return FakeHttp.Json(CatalogJson);
            if (req.Method == HttpMethod.Post && path.EndsWith("/containers"))
            {
                createBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(ContainerJson("turboocr-test", "pending", "abc.salad.cloud"), HttpStatusCode.Created);
            }
            if (req.Method == HttpMethod.Get && path.EndsWith("/containers/turboocr-test"))
                return FakeHttp.Json(ContainerJson("turboocr-test", "stopped"));
            if (req.Method == HttpMethod.Post && path.EndsWith("/containers/turboocr-test/start"))
            {
                started = true;
                return FakeHttp.Text("{}", HttpStatusCode.OK, "application/json");
            }
            return FakeHttp.Text("unexpected " + req.Method + " " + path, HttpStatusCode.NotFound);
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.True(started);
        Assert.Equal("turboocr-test", ws.Id);
        Assert.Equal("salad", ws.ProviderKey);
        Assert.Equal(WorkspaceStatus.Running, ws.Status);
        Assert.Equal("https://abc.salad.cloud", ws.ProxyBaseUrl);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.4", ws.Image);
        Assert.Equal("sm120-5090", ws.ComputeOptionKey);

        using var doc = JsonDocument.Parse(createBody!);
        var root = doc.RootElement;
        Assert.Equal("turboocr-test", root.GetProperty("name").GetString());
        Assert.False(root.GetProperty("autostart_policy").GetBoolean());
        Assert.Equal(1, root.GetProperty("replicas").GetInt32());
        Assert.Equal("never", root.GetProperty("restart_policy").GetString());
        var container = root.GetProperty("container");
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.4", container.GetProperty("image").GetString());
        Assert.Equal("box-key-123", container.GetProperty("environment_variables").GetProperty("TURBOOCR_API_KEY").GetString());
        Assert.Equal("gpu-5090", container.GetProperty("resources").GetProperty("gpu_classes")[0].GetString());

        var networking = root.GetProperty("networking");
        Assert.Equal(8090, networking.GetProperty("port").GetInt32());
        Assert.False(networking.GetProperty("auth").GetBoolean());

        var startup = root.GetProperty("startup_probe");
        Assert.Equal("/health/ready", startup.GetProperty("http").GetProperty("path").GetString());
        Assert.Equal(8090, startup.GetProperty("http").GetProperty("port").GetInt32());
        Assert.Equal(30, startup.GetProperty("initial_delay_seconds").GetInt32());
        Assert.Equal(5, startup.GetProperty("period_seconds").GetInt32());
        Assert.Equal(20, startup.GetProperty("failure_threshold").GetInt32());
        Assert.Equal(10, startup.GetProperty("timeout_seconds").GetInt32());

        var readiness = root.GetProperty("readiness_probe");
        Assert.Equal("/health/live", readiness.GetProperty("http").GetProperty("path").GetString());
        Assert.Equal(5, readiness.GetProperty("initial_delay_seconds").GetInt32());
        Assert.Equal(5, readiness.GetProperty("period_seconds").GetInt32());
        Assert.Equal(3, readiness.GetProperty("failure_threshold").GetInt32());
        Assert.Equal(5, readiness.GetProperty("timeout_seconds").GetInt32());

        Assert.Equal(new[] { "us", "jp" }, root.GetProperty("country_codes").EnumerateArray().Select(e => e.GetString()).ToArray());

        var createReq = http.Requests.Single(r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/containers"));
        Assert.Equal("salad-secret", createReq.Headers.GetValues("Salad-Api-Key").Single());
        Assert.Contains($"/organizations/{Org}/projects/{Project}/containers", createReq.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task CreateWorkspace_RetriesNameConflictWithNewName()
    {
        var postNames = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path.EndsWith("/gpu-classes"))
                return FakeHttp.Json(CatalogJson);
            if (req.Method == HttpMethod.Post && path.EndsWith("/containers"))
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                var name = JsonDocument.Parse(body).RootElement.GetProperty("name").GetString()!;
                postNames.Add(name);
                if (postNames.Count == 1)
                    return FakeHttp.Json("{\"type\":\"name_conflict\",\"title\":\"name_conflict\"}", HttpStatusCode.BadRequest);
                return FakeHttp.Json(ContainerJson(name, "pending"), HttpStatusCode.Created);
            }
            if (req.Method == HttpMethod.Get && path.Contains("/containers/"))
                return FakeHttp.Json(ContainerJson("ignored", "stopped"));
            if (req.Method == HttpMethod.Post && path.EndsWith("/start"))
                return FakeHttp.Text("{}", HttpStatusCode.OK, "application/json");
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.Equal(2, postNames.Count);
        Assert.NotEqual(postNames[0], postNames[1]);
        Assert.StartsWith("turboocr-test-", postNames[1]);
        Assert.Equal(postNames[1], ws.Id);
    }

    [Fact]
    public async Task CreateWorkspace_StartFailure_TerminatesCreatedContainerGroup()
    {
        string? deleted = null;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path.EndsWith("/gpu-classes"))
                return FakeHttp.Json(CatalogJson);
            if (req.Method == HttpMethod.Post && path.EndsWith("/containers"))
                return FakeHttp.Json(ContainerJson("turboocr-test", "pending"), HttpStatusCode.Created);
            if (req.Method == HttpMethod.Get && path.EndsWith("/containers/turboocr-test"))
                return FakeHttp.Json(ContainerJson("turboocr-test", "stopped"));
            if (req.Method == HttpMethod.Post && path.EndsWith("/start"))
                return FakeHttp.Text("start failed", HttpStatusCode.InternalServerError);
            if (req.Method == HttpMethod.Delete)
            {
                deleted = req.RequestUri!.AbsolutePath;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Equal(500, ex.StatusCode);
        Assert.NotNull(deleted);
        Assert.EndsWith("/containers/turboocr-test", deleted);
    }

    [Fact]
    public async Task WaitSettled_PollsPendingUntilRunningOrStopped()
    {
        var getCalls = 0;
        var delays = 0;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path.EndsWith("/gpu-classes"))
                return FakeHttp.Json(CatalogJson);
            if (req.Method == HttpMethod.Post && path.EndsWith("/containers"))
                return FakeHttp.Json(ContainerJson("turboocr-test", "pending"), HttpStatusCode.Created);
            if (req.Method == HttpMethod.Get && path.EndsWith("/containers/turboocr-test"))
            {
                getCalls++;
                return FakeHttp.Json(ContainerJson("turboocr-test", getCalls < 3 ? "pending" : "stopped"));
            }
            if (req.Method == HttpMethod.Post && path.EndsWith("/start"))
                return FakeHttp.Text("{}", HttpStatusCode.OK, "application/json");
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => { delays++; return Task.CompletedTask; });

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.Equal(3, getCalls);
        Assert.Equal(2, delays);
        Assert.Equal(WorkspaceStatus.Running, ws.Status);
    }

    [Fact]
    public async Task ValidateCredentials_UsesContainersEndpointAndRequiresOrgAndKey()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json("{\"items\":[]}"));
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        await provider.ValidateCredentialsAsync(Cred());

        Assert.Equal($"{Base}/organizations/{Org}/projects/{Project}/containers?pageSize=1", http.Requests[0].RequestUri!.ToString());
        Assert.Equal("salad-secret", http.Requests[0].Headers.GetValues("Salad-Api-Key").Single());
        await Assert.ThrowsAsync<CloudProviderException>(() => provider.ValidateCredentialsAsync(new ProviderCredential { ApiKey = "" }));
        await Assert.ThrowsAsync<CloudProviderException>(() => provider.ValidateCredentialsAsync(new ProviderCredential { ApiKey = "k", Organization = "o", Project = "" }));
    }

    [Fact]
    public async Task ValidateCredentials_HttpError_ThrowsCloudProviderExceptionWithStatus()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json("{\"title\":\"Unauthorized\",\"detail\":\"bad key\"}", HttpStatusCode.Unauthorized));
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.ValidateCredentialsAsync(Cred()));

        Assert.Equal(401, ex.StatusCode);
        Assert.Contains("401", ex.Message);
        Assert.Contains("bad key", ex.Message);
        Assert.DoesNotContain("salad-secret", ex.Message);
    }

    [Fact]
    public async Task Lifecycle_StartStopTerminate_CallExpectedEndpointsAndTolerate404OnTerminate()
    {
        var calls = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            calls.Add($"{req.Method} {req.RequestUri}");
            if (req.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NotFound);
            return FakeHttp.Text("{}", HttpStatusCode.OK, "application/json");
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        await provider.StartWorkspaceAsync(Cred(), "cg-1");
        await provider.StopWorkspaceAsync(Cred(), "cg-1");
        await provider.TerminateWorkspaceAsync(Cred(), "cg-1");

        Assert.Equal(new[]
        {
            $"POST {Base}/organizations/{Org}/projects/{Project}/containers/cg-1/start",
            $"POST {Base}/organizations/{Org}/projects/{Project}/containers/cg-1/stop",
            $"DELETE {Base}/organizations/{Org}/projects/{Project}/containers/cg-1",
        }, calls);
    }

    [Fact]
    public async Task GetWorkspace_404ReturnsNull_ParsesDnsAndStatus()
    {
        var http = new FakeHttp((req, _) =>
            req.RequestUri!.AbsolutePath.EndsWith("/containers/missing")
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : FakeHttp.Json(ContainerJson("cg-1", "deploying", "dns.example")));
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        Assert.Null(await provider.GetWorkspaceAsync(Cred(), "missing"));
        var ws = await provider.GetWorkspaceAsync(Cred(), "cg-1");
        Assert.NotNull(ws);
        Assert.Equal(WorkspaceStatus.Starting, ws!.Status);
        Assert.Equal("https://dns.example", ws.ProxyBaseUrl);
    }

    [Fact]
    public void BuildEnvironmentAndProxyHeaders_ContainOnlyBoxApiKey()
    {
        var provider = new SaladCloudProvider(new HttpClient(new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.OK))), Base);
        var env = provider.BuildEnvironment("box-key");
        Assert.Equal("box-key", env["TURBOOCR_API_KEY"]);
        Assert.Single(env);
        Assert.Empty(provider.BuildProxyHeaders(Cred()));
        Assert.Contains(provider.ComputeOptions, o => o.Key == "sm120-5090");
        Assert.False(provider.BillsFromRequestStart);
    }

    [Fact]
    public void ComputeOptions_IncludeAllRequestedBlackwellAndAdaClasses()
    {
        var provider = new SaladCloudProvider(new HttpClient(new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.OK))), Base);

        Assert.Equal(
            new[]
            {
                ("sm120-5060ti", "sm_120", "16 GB VRAM", 0.10),
                ("sm120-5070ti", "sm_120", "16 GB VRAM", 0.16),
                ("sm120-5080", "sm_120", "16 GB VRAM", 0.21),
                ("sm120-5090", "sm_120", "32 GB VRAM", 0.37),
                ("sm89-4060ti", "sm_89", "16 GB VRAM", 0.10),
                ("sm89-4070ti-super", "sm_89", "16 GB VRAM", 0.14),
                ("sm89-4080", "sm_89", "16 GB VRAM", 0.16),
                ("sm89-4090", "sm_89", "24 GB VRAM", 0.25),
            },
            provider.ComputeOptions.Select(o => (o.Key, o.FamilyKey, o.Subtitle, o.PricePerHour)));
        Assert.Contains(provider.ComputeOptions, o => o.FamilyTitle == "Blackwell");
        Assert.Contains(provider.ComputeOptions, o => o.FamilyTitle == "Ada");
        Assert.All(provider.ComputeOptions, o => Assert.False(string.IsNullOrWhiteSpace(o.FamilyTitle)));
    }

    [Fact]
    public async Task CreateWorkspace_NewGpuOption_MapsToExactSaladCatalogClass()
    {
        const string catalog = """
        {"items":[
          {"id":"cls-5060ti","name":"RTX 5060 Ti (16 GB)","prices":[{"priority":"low","price":"0.10"}]},
          {"id":"cls-4070tis","name":"RTX 4070 Ti Super (16 GB)","prices":[{"priority":"low","price":"0.14"}]}
        ]}
        """;
        string? createBody = null;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path.EndsWith("/gpu-classes"))
                return FakeHttp.Json(catalog);
            if (req.Method == HttpMethod.Post && path.EndsWith("/containers"))
            {
                createBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(ContainerJson("turboocr-test", "pending"), HttpStatusCode.Created);
            }
            if (req.Method == HttpMethod.Get && path.EndsWith("/containers/turboocr-test"))
                return FakeHttp.Json(ContainerJson("turboocr-test", "stopped"));
            if (req.Method == HttpMethod.Post && path.EndsWith("/start"))
                return FakeHttp.Text("{}", HttpStatusCode.OK, "application/json");
            return FakeHttp.Text("unexpected " + req.Method + " " + path, HttpStatusCode.NotFound);
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);
        var spec = new WorkspaceSpec
        {
            Name = "turboocr-test",
            Image = "kapteng/dtractor-turboocr:v1.0.4",
            ComputeOptionKey = "sm120-5060ti",
            Environment = new Dictionary<string, string> { ["TURBOOCR_API_KEY"] = "box-key-123" },
            DiskGb = 50,
            ExposedPort = 8090,
        };

        var ws = await provider.CreateWorkspaceAsync(Cred(), spec);

        Assert.Equal("sm120-5060ti", ws.ComputeOptionKey);
        using var doc = JsonDocument.Parse(createBody!);
        Assert.Equal("cls-5060ti",
            doc.RootElement.GetProperty("container").GetProperty("resources").GetProperty("gpu_classes")[0].GetString());
    }

    [Fact]
    public async Task GetLivePricing_UsesCatalogPricesAndAvailabilityCounts()
    {
        var availabilityBodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path.EndsWith("/gpu-classes"))
            {
                return FakeHttp.Json("""
                {"items":[
                  {"id":"cls-5090","name":"RTX 5090 (32 GB)","prices":[{"priority":"low","price":"0.41"}]},
                  {"id":"cls-4090","name":"RTX 4090 (24 GB)","prices":[{"priority":"low","price":"0.27"}]}
                ]}
                """);
            }
            if (req.Method == HttpMethod.Post && path.EndsWith("/availability/sce-gpu-availability"))
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                availabilityBodies.Add(body);
                return body.Contains("cls-5090")
                    ? FakeHttp.Json("{\"available_gpu_low\":25}")
                    : FakeHttp.Json("{\"available_gpu_low\":0}");
            }
            return FakeHttp.Text("unexpected " + req.Method + " " + path, HttpStatusCode.NotFound);
        });
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        var quotes = await provider.GetLivePricingAsync(Cred());

        var q5090 = quotes.Single(q => q.ComputeOptionKey == "sm120-5090");
        Assert.Equal(0.41, q5090.PricePerHour, 3);
        Assert.Equal("HIGH", q5090.Availability);
        Assert.True(q5090.Available);
        var q4090 = quotes.Single(q => q.ComputeOptionKey == "sm89-4090");
        Assert.Equal(0.27, q4090.PricePerHour, 3);
        Assert.Equal("NONE", q4090.Availability);
        Assert.False(q4090.Available);
        Assert.Equal(2, availabilityBodies.Count);
        Assert.Contains(availabilityBodies, b => b.Contains("cls-5090") && b.Contains("country_codes") && b.Contains("\"us\""));
        Assert.All(http.Requests.Where(r => r.Method == HttpMethod.Post),
            r => Assert.Equal("salad-secret", r.Headers.GetValues("Salad-Api-Key").Single()));
    }

    [Fact]
    public async Task GetContainerStartedAtUtcAsync_UsesRunningInstanceUpdateTime()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json("""
        {"instances":[{"id":"i1","state":"running","started":false,"ready":false,"update_time":"2026-12-22T18:31:31.4607985+00:00"}]}
        """));
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);

        var started = await provider.GetContainerStartedAtUtcAsync(Cred(), "g1");

        Assert.Equal(new DateTimeOffset(2026, 12, 22, 18, 31, 31, 460, TimeSpan.Zero).AddTicks(7985), started);
        var req = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.EndsWith("/containers/g1/instances", req.RequestUri!.AbsolutePath);
        Assert.Equal("salad-secret", req.Headers.GetValues("Salad-Api-Key").Single());
    }

    [Fact]
    public async Task GetContainerStartedAtUtcAsync_ReturnsNullWhileStillDownloadingOrCreatingOrNotFound()
    {
        var downloading = new FakeHttp((_, _) => FakeHttp.Json("""
        {"instances":[{"id":"i1","state":"downloading","update_time":"2026-12-22T18:31:19.7766231+00:00"}]}
        """));
        Assert.Null(await new SaladCloudProvider(new HttpClient(downloading), Base, (_, _) => Task.CompletedTask)
            .GetContainerStartedAtUtcAsync(Cred(), "g1"));

        var empty = new FakeHttp((_, _) => FakeHttp.Json("""{"instances":[]}"""));
        Assert.Null(await new SaladCloudProvider(new HttpClient(empty), Base, (_, _) => Task.CompletedTask)
            .GetContainerStartedAtUtcAsync(Cred(), "g1"));

        var missing = new FakeHttp((_, _) => FakeHttp.Text("{}", HttpStatusCode.NotFound));
        Assert.Null(await new SaladCloudProvider(new HttpClient(missing), Base, (_, _) => Task.CompletedTask)
            .GetContainerStartedAtUtcAsync(Cred(), "g1"));
    }

    [Fact]
    public async Task HasActiveInstanceAsync_DetectsActiveStatesAndStoppedOrMissing()
    {
        foreach (var state in new[] { "allocating", "downloading", "creating", "running", "starting" })
        {
            var http = new FakeHttp((_, _) => FakeHttp.Json($$"""{"instances":[{"id":"i1","state":"{{state}}"}]}"""));
            var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);
            Assert.True(await provider.HasActiveInstanceAsync(Cred(), "g1"), $"state {state} harus aktif");
        }

        foreach (var body in new[]
        {
            """{"instances":[{"id":"i1","state":"stopping"}]}""",
            """{"instances":[]}""",
            """{"instances":[{"id":"i1","state":"stopped"}]}""",
        })
        {
            var http = new FakeHttp((_, _) => FakeHttp.Json(body));
            var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);
            Assert.False(await provider.HasActiveInstanceAsync(Cred(), "g1"));
        }

        var missing = new FakeHttp((_, _) => FakeHttp.Text("{}", HttpStatusCode.NotFound));
        Assert.False(await new SaladCloudProvider(new HttpClient(missing), Base, (_, _) => Task.CompletedTask)
            .HasActiveInstanceAsync(Cred(), "g1"));
    }

    [Fact]
    public async Task CreateWorkspace_UnknownGpuClass_Throws()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(CatalogJson));
        var provider = new SaladCloudProvider(new HttpClient(http), Base, (_, _) => Task.CompletedTask);
        var spec = new WorkspaceSpec
        {
            Name = "x",
            Image = "img",
            ComputeOptionKey = "unknown-gpu",
            Environment = new(),
            ExposedPort = 8090,
        };

        await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), spec));
    }
}
