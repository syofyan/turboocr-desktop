using System.Net;
using System.Text.Json;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.GpuTw;
using Xunit;

namespace TurboOcr.Core.Tests;

public class GpuTwProviderTests
{
    const string Base = "https://gputw.ai/api";

    const string CatalogJson = """
    {
      "success": true,
      "data": [
        {
          "id": "cat-4090", "name": "RTX 4090 24GB", "architecture": "Ada Lovelace", "vramGb": 24,
          "hourlyPrice": 0.28, "liveRentablePrice": 0.6978, "publicPriceMin": 0.6978, "publicPriceMax": 0.6978,
          "availability": "AVAILABLE", "availableGpus": 1, "totalGpus": 1, "productKind": "GPU"
        },
        {
          "id": "cat-5090", "name": "RTX 5090 32GB", "architecture": "Blackwell", "vramGb": 32,
          "hourlyPrice": 0.32, "liveRentablePrice": 0.9375, "publicPriceMin": 0.875, "publicPriceMax": 1,
          "availability": "AVAILABLE", "availableGpus": 3, "totalGpus": 15, "productKind": "GPU"
        },
        {
          "id": "cat-pro6000", "name": "RTX PRO 6000 96GB · Workstation", "architecture": "Blackwell", "vramGb": 96,
          "hourlyPrice": 0.83, "liveRentablePrice": 2.5234, "publicPriceMin": 2.375, "publicPriceMax": 2.694375,
          "availability": "AVAILABLE", "availableGpus": 1, "totalGpus": 11, "productKind": "GPU"
        },
        {
          "id": "cat-dgx", "name": "DGX Spark 128GB", "architecture": "GB10 Blackwell", "vramGb": 128,
          "hourlyPrice": 0.64, "liveRentablePrice": 0.675, "availability": "BUSY", "availableGpus": 0, "totalGpus": 4,
          "productKind": "GPU"
        }
      ]
    }
    """;

    static string Node(
        string id, string catalogId, string gpuModel, int availableGpus, int totalGpus,
        string arch, double hourlyRate, string offersJson, string cudaVersion = "13.2") => $$"""
    {
      "id": "{{id}}", "hostname": "#{{id}}", "arch": "{{arch}}", "gpuModel": "{{gpuModel}}",
      "catalogId": "{{catalogId}}", "hourlyRate": {{hourlyRate.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
      "availableGpus": {{availableGpus}}, "totalGpus": {{totalGpus}}, "splittable": true,
      "nvidiaDriverVersion": "595.112.07", "cudaVersion": "{{cudaVersion}}", "fastVault": true, "queueDepth": 0,
      "offers": {{offersJson}}
    }
    """;

    static string NodesJson(params string[] nodes) =>
        $$"""{ "success": true, "data": [{{string.Join(",", nodes)}}] }""";

    static string InstanceJson(string id = "inst-123", string status = "DEPLOYING", string name = "turboocr-test") => $$"""
    {
      "success": true,
      "data": {
        "id": "{{id}}", "name": "{{name}}", "status": "{{status}}",
        "createdAt": "2027-01-01T01:02:03Z", "currentRunStartedAt": null,
        "template": "kapteng/dtractor-turboocr:v1.0.5", "bandwidthMbps": 100,
        "allowedPorts": [8090], "portAccess": {},
        "node": {
          "gpuModel": "RTX PRO 6000 96GB · Workstation",
          "catalogId": "cat-pro6000", "arch": "amd64", "dataCenterCity": "台南"
        }
      }
    }
    """;

    static ProviderCredential Cred() => new() { ApiKey = "gt-secret-key" };

    static WorkspaceSpec Spec(string option = "sm120-pro6000") => new()
    {
        Name = "turboocr-test",
        Image = "kapteng/dtractor-turboocr:v1.0.5",
        ComputeOptionKey = option,
        Environment = new Dictionary<string, string>
        {
            ["TURBOOCR_API_KEY"] = "box-key",
            ["PIPELINE_POOL_SIZE"] = "4",
        },
        DiskGb = 50,
        ExposedPort = 8090,
    };

    [Fact]
    public async Task Metadata_ReflectsGpuTwOptionsAndBilling()
    {
        var provider = new GpuTwProvider(new HttpClient(new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.OK))), Base);

        Assert.Equal("gputw", provider.Key);
        Assert.Equal("GPUtw", provider.DisplayName);
        Assert.False(provider.BillsFromRequestStart);
        Assert.Equal(
            new[]
            {
                ("sm89-4090", "RTX 4090", "24 GB VRAM", "sm_89", 24, 0.70),
                ("sm120-5090", "RTX 5090", "32 GB VRAM", "sm_120", 32, 0.875),
                ("sm120-pro6000", "RTX PRO 6000", "96 GB VRAM", "sm_120", 96, 2.52),
            },
            provider.ComputeOptions.Select(o => (o.Key, o.Title, o.Subtitle, o.FamilyKey, o.VramGb, o.PricePerHour)));
        var env = provider.BuildEnvironment("box-key");
        Assert.Equal("box-key", env["TURBOOCR_API_KEY"]);
        Assert.Equal("5050", env["TURBOOCR_BACKEND_PORT"]);
        Assert.Empty(provider.BuildProxyHeaders(Cred()));
        Assert.Null(await provider.GetContainerStartedAtUtcAsync(Cred(), "inst-123"));
    }

    [Fact]
    public async Task GetBillingAsync_ParsesRunsAndSumsDurationAndCost()
    {
        const string runsJson = """
        {
          "success": true,
          "data": [
            {
              "id": "run-2", "startedAt": "2027-01-02T03:35:21.097Z", "endedAt": "2027-01-02T03:35:35.906Z",
              "endStatus": "TERMINATED", "hourlyRate": 0.875, "extraPortFee": 0, "durationSec": 14, "active": false
            },
            {
              "id": "run-1", "startedAt": "2027-01-02T03:30:00.000Z", "endedAt": "2027-01-02T03:30:06.000Z",
              "endStatus": "STOPPED", "hourlyRate": 0.5, "extraPortFee": 0.01, "durationSec": 6, "active": false
            }
          ]
        }
        """;
        var http = new FakeHttp((req, _) =>
            req.RequestUri!.AbsolutePath == "/api/instances/inst-123/runs"
                ? FakeHttp.Json(runsJson)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var billing = await provider.GetBillingAsync(Cred(), "inst-123");

        Assert.NotNull(billing);
        Assert.Equal($"{Base}/instances/inst-123/runs?limit=200", http.Requests[0].RequestUri!.ToString());
        Assert.Equal(2, billing!.Runs.Count);
        Assert.Equal("run-2", billing.Runs[0].Id);
        Assert.Equal("TERMINATED", billing.Runs[0].EndStatus);
        Assert.False(billing.Runs[0].Active);
        Assert.Equal(0.01, billing.Runs[1].ExtraPortFee, 9);
        Assert.Equal(TimeSpan.FromSeconds(20), billing.TotalDuration);
        var expectedCost = (14 * 0.875 + 6 * 0.5) / 3600.0;
        Assert.Equal(expectedCost, billing.TotalCostUsd, 9);
        Assert.Equal(expectedCost / (20 / 3600.0), billing.EffectiveHourlyRate, 9);
    }

    [Fact]
    public async Task GetBillingAsync_NotFound_ReturnsNull()
    {
        var http = new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        Assert.Null(await provider.GetBillingAsync(Cred(), "missing"));
    }

    [Fact]
    public async Task ValidateCredentials_CallsInstancesWithBearerAndParsesErrorWithoutLeakingKey()
    {
        var http = new FakeHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/instances")
                return FakeHttp.Json("{\"success\":true,\"data\":[]}");
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await provider.ValidateCredentialsAsync(Cred());

        Assert.Equal($"{Base}/instances", http.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer", http.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal("gt-secret-key", http.Requests[0].Headers.Authorization!.Parameter);
        await Assert.ThrowsAsync<CloudProviderException>(() => provider.ValidateCredentialsAsync(new ProviderCredential { ApiKey = "" }));

        var failHttp = new FakeHttp((_, _) => FakeHttp.Json(
            "{\"success\":false,\"data\":null,\"error\":\"Invalid API key\",\"code\":\"UNAUTHORIZED\"}",
            HttpStatusCode.Unauthorized));
        var failProvider = new GpuTwProvider(new HttpClient(failHttp), Base);
        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => failProvider.ValidateCredentialsAsync(Cred()));
        Assert.Equal(401, ex.StatusCode);
        Assert.Contains("GPUtw HTTP 401", ex.Message);
        Assert.Contains("Invalid API key", ex.Message);
        Assert.DoesNotContain("gt-secret-key", ex.Message);
    }

    [Fact]
    public async Task GetLivePricing_UsesCheapestSingleGpuOfferAndAvailabilityPerCatalog()
    {
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
            {
                var catalogId = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query)["catalogId"];
                return catalogId switch
                {
                    "cat-4090" => FakeHttp.Json(NodesJson(
                        Node("n4090", "cat-4090", "RTX 4090 24GB", 0, 1, "amd64", 0.70, "[]"))),
                    "cat-5090" => FakeHttp.Json(NodesJson(
                        Node("n5090a", "cat-5090", "RTX 5090 32GB", 1, 1, "amd64", 0.9844,
                            "[{\"gpuCount\":1,\"cpuCores\":24,\"ramGb\":117,\"diskSizeGb\":1168,\"hourlyRate\":0.9844,\"isSlice\":false}]"),
                        Node("n5090b", "cat-5090", "RTX 5090 32GB", 1, 1, "amd64", 0.9375,
                            "[{\"gpuCount\":1,\"cpuCores\":24,\"ramGb\":53,\"diskSizeGb\":634,\"hourlyRate\":0.9375,\"isSlice\":false}]"),
                        Node("n5090c", "cat-5090", "RTX 5090 32GB", 1, 1, "amd64", 0.9688,
                            "[{\"gpuCount\":1,\"cpuCores\":24,\"ramGb\":54,\"diskSizeGb\":545,\"hourlyRate\":0.9688,\"isSlice\":false}]"),
                        Node("n5090d", "cat-5090", "RTX 5090 32GB", 1, 2, "amd64", 1.90,
                            "[{\"gpuCount\":2,\"cpuCores\":48,\"ramGb\":108,\"diskSizeGb\":1000,\"hourlyRate\":1.90,\"isSlice\":false}]"))),
                    "cat-pro6000" => FakeHttp.Json(NodesJson(
                        Node("npro", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234,
                            "[{\"gpuCount\":1,\"cpuCores\":128,\"ramGb\":242,\"diskSizeGb\":1217,\"hourlyRate\":2.5234,\"isSlice\":false}]"),
                        Node("npro2", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 2, 2, "amd64", 4.403,
                            "[{\"gpuCount\":2,\"cpuCores\":24,\"ramGb\":180,\"diskSizeGb\":2691,\"hourlyRate\":4.403,\"isSlice\":false}]"))),
                    _ => FakeHttp.Json(NodesJson()),
                };
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var quotes = await provider.GetLivePricingAsync(Cred());

        Assert.Equal(3, quotes.Count);
        var q4090 = quotes.Single(q => q.ComputeOptionKey == "sm89-4090");
        Assert.Equal("cat-4090", q4090.GpuId);
        Assert.Equal(0.6978, q4090.PricePerHour, 4);
        Assert.Equal("NONE", q4090.Availability);
        Assert.False(q4090.Available);

        var q5090 = quotes.Single(q => q.ComputeOptionKey == "sm120-5090");
        Assert.Equal("cat-5090", q5090.GpuId);
        Assert.Equal(0.9375, q5090.PricePerHour, 4);
        Assert.Equal("MEDIUM", q5090.Availability);
        Assert.True(q5090.Available);

        var qPro = quotes.Single(q => q.ComputeOptionKey == "sm120-pro6000");
        Assert.Equal("cat-pro6000", qPro.GpuId);
        Assert.Equal(2.5234, qPro.PricePerHour, 4);
        Assert.Equal("LOW", qPro.Availability);
        Assert.True(qPro.Available);

        Assert.All(http.Requests, r => Assert.Equal("gt-secret-key", r.Headers.Authorization!.Parameter));
    }

    [Fact]
    public async Task GetLivePricing_HighAvailabilityWhenTenSlots()
    {
        var nodes = Enumerable.Range(0, 10)
            .Select(i => Node($"n{i}", "cat-5090", "RTX 5090 32GB", 1, 1, "amd64", 0.90 + i / 100.0,
                "[{\"gpuCount\":1,\"cpuCores\":24,\"ramGb\":64,\"diskSizeGb\":600,\"hourlyRate\":0.90,\"isSlice\":false}]"))
            .ToArray();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
            {
                var catalogId = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query)["catalogId"];
                return catalogId == "cat-5090" ? FakeHttp.Json(NodesJson(nodes)) : FakeHttp.Json(NodesJson());
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var quotes = await provider.GetLivePricingAsync(Cred());

        var q5090 = quotes.Single(q => q.ComputeOptionKey == "sm120-5090");
        Assert.Equal("HIGH", q5090.Availability);
        Assert.True(q5090.Available);
    }

    [Fact]
    public async Task CreateWorkspace_SelectsAvailableNodeOfferAndPostsCustomImagePayload()
    {
        string? body = null;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-busy", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 0, 1, "amd64", 2.0625, "[]"),
                    Node("npro-2gpu", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 2, 2, "amd64", 4.403,
                        "[{\"gpuCount\":2,\"cpuCores\":24,\"ramGb\":180,\"diskSizeGb\":2691,\"hourlyRate\":4.403,\"isSlice\":false}]"),
                    Node("npro-ok", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234,
                        "[{\"gpuCount\":1,\"cpuCores\":128,\"ramGb\":242,\"diskSizeGb\":1217,\"hourlyRate\":2.5234,\"isSlice\":false}]")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
            {
                body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(InstanceJson());
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.Equal("inst-123", ws.Id);
        Assert.Equal("gputw", ws.ProviderKey);
        Assert.Equal("https://8090-inst-123.gputw.ai", ws.ProxyBaseUrl);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.5", ws.Image);
        Assert.Equal("sm120-pro6000", ws.ComputeOptionKey);
        Assert.Equal(WorkspaceStatus.Provisioning, ws.Status);
        Assert.Equal(DateTimeOffset.Parse("2027-01-01T01:02:03Z"), ws.CreatedAtUtc);

        using var doc = JsonDocument.Parse(body!);
        var root = doc.RootElement;
        Assert.Equal("npro-ok", root.GetProperty("nodeId").GetString());
        Assert.Equal("cat-pro6000", root.GetProperty("gpuType").GetString());
        Assert.Equal("cat-pro6000", root.GetProperty("listingCatalogId").GetString());
        Assert.Equal(1, root.GetProperty("gpuCount").GetInt32());
        Assert.Equal(128, root.GetProperty("cpuCores").GetInt32());
        Assert.Equal(1217, root.GetProperty("diskSizeGb").GetInt32());
        Assert.Equal(8, root.GetProperty("shmSizeGb").GetInt32());
        Assert.Equal(100, root.GetProperty("bandwidthMbps").GetInt32());
        Assert.Equal("turboocr-test", root.GetProperty("name").GetString());
        Assert.Equal(8090, root.GetProperty("ports")[0].GetInt32());

        var custom = root.GetProperty("customImage");
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.5", custom.GetProperty("dockerImage").GetString());
        Assert.False(custom.GetProperty("sshEnabled").GetBoolean());
        Assert.True(custom.GetProperty("webUiEnabled").GetBoolean());
        Assert.Equal("TurboOCR", custom.GetProperty("webUiLabel").GetString());
        Assert.Equal(8090, custom.GetProperty("webUiPort").GetInt32());
        Assert.False(custom.GetProperty("webUiHttps").GetBoolean());
        var env = custom.GetProperty("env").EnumerateArray()
            .ToDictionary(e => e.GetProperty("name").GetString()!, e => e.GetProperty("value").GetString()!);
        Assert.Equal("box-key", env["TURBOOCR_API_KEY"]);
        Assert.Equal("4", env["PIPELINE_POOL_SIZE"]);

        Assert.All(http.Requests, r =>
        {
            Assert.Equal("Bearer", r.Headers.Authorization!.Scheme);
            Assert.Equal("gt-secret-key", r.Headers.Authorization!.Parameter);
        });
    }

    [Fact]
    public async Task CreateWorkspace_SingleGpuNodeWithoutOffers_FallsBackToNodeSpecs()
    {
        string? body = null;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-nooffer", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234, "[]")));
            if (path == "/api/instances/create")
            {
                body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(InstanceJson());
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await provider.CreateWorkspaceAsync(Cred(), Spec());

        using var doc = JsonDocument.Parse(body!);
        var root = doc.RootElement;
        Assert.Equal("npro-nooffer", root.GetProperty("nodeId").GetString());
        Assert.Equal("cat-pro6000", root.GetProperty("gpuType").GetString());
        Assert.Equal(1, root.GetProperty("gpuCount").GetInt32());
        Assert.Equal(1, root.GetProperty("cpuCores").GetInt32());
        Assert.Equal(50, root.GetProperty("diskSizeGb").GetInt32());
        Assert.Equal(8, root.GetProperty("shmSizeGb").GetInt32());
    }

    [Fact]
    public async Task CreateWorkspace_PrefersNodeMatchingBakedCudaVersion()
    {
        string? body = null;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("n135", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.2015,
                        "[{\"gpuCount\":1,\"cpuCores\":12,\"ramGb\":90,\"diskSizeGb\":1338,\"hourlyRate\":2.2015,\"isSlice\":true}]",
                        "13.5"),
                    Node("n132", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.59,
                        "[{\"gpuCount\":1,\"cpuCores\":12,\"ramGb\":91,\"diskSizeGb\":644,\"hourlyRate\":2.59,\"isSlice\":true}]",
                        "13.2")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
            {
                body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return FakeHttp.Json(InstanceJson());
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await provider.CreateWorkspaceAsync(Cred(), Spec());

        using var doc = JsonDocument.Parse(body!);
        Assert.Equal("n132", doc.RootElement.GetProperty("nodeId").GetString());
    }

    [Fact]
    public async Task CreateWorkspace_RejectsLatestImageTag()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Text("unexpected", HttpStatusCode.NotFound));
        var provider = new GpuTwProvider(new HttpClient(http), Base);
        var spec = new WorkspaceSpec
        {
            Name = "x",
            Image = "kapteng/dtractor-turboocr:latest",
            ComputeOptionKey = "sm120-pro6000",
            Environment = new(),
            ExposedPort = 8090,
        };

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), spec));

        Assert.Contains("latest", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task CreateWorkspace_NoAvailableNode_ThrowsBeforePost()
    {
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-busy", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 0, 1, "amd64", 2.06, "[]")));
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Contains("tidak tersedia", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(http.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task CreateWorkspace_NodeConflict_TriesNextAvailableNode()
    {
        var postedNodes = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("n1", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.52,
                        "[{\"gpuCount\":1,\"cpuCores\":24,\"ramGb\":128,\"diskSizeGb\":800,\"hourlyRate\":2.52,\"isSlice\":false}]"),
                    Node("n2", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.52,
                        "[{\"gpuCount\":1,\"cpuCores\":24,\"ramGb\":128,\"diskSizeGb\":800,\"hourlyRate\":2.52,\"isSlice\":false}]")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
            {
                using var doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var nodeId = doc.RootElement.GetProperty("nodeId").GetString()!;
                postedNodes.Add(nodeId);
                if (postedNodes.Count == 1)
                    return FakeHttp.Json("{\"success\":false,\"data\":null,\"error\":\"Machine is no longer available\",\"code\":\"MACHINE_TAKEN\"}", HttpStatusCode.Conflict);
                return FakeHttp.Json(InstanceJson());
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var ws = await provider.CreateWorkspaceAsync(Cred(), Spec());

        Assert.Equal("inst-123", ws.Id);
        Assert.Equal(new[] { "n1", "n2" }, postedNodes);
    }

    [Fact]
    public async Task CreateWorkspace_AmbiguousPostFailure_CleansUpOrphanByName()
    {
        var deleteBodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-ok", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234,
                        "[{\"gpuCount\":1,\"cpuCores\":128,\"ramGb\":242,\"diskSizeGb\":1217,\"hourlyRate\":2.5234,\"isSlice\":false}]")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
                throw new HttpRequestException("connection reset");
            if (req.Method == HttpMethod.Get && path == "/api/instances")
                return FakeHttp.Json("{\"success\":true,\"data\":[{\"id\":\"other\",\"name\":\"other\"},{\"id\":\"inst-orphan\",\"name\":\"turboocr-test\"}]}");
            if (req.Method == HttpMethod.Post && path == "/api/instances/delete")
            {
                deleteBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return FakeHttp.Json("{\"success\":true,\"data\":{}}");
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Single(deleteBodies);
        using var doc = JsonDocument.Parse(deleteBodies[0]);
        Assert.Equal("inst-orphan", doc.RootElement.GetProperty("instanceId").GetString());
        var listReq = http.Requests.Single(r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath == "/api/instances");
        Assert.Equal("gt-secret-key", listReq.Headers.Authorization!.Parameter);
        var deleteReq = http.Requests.Single(r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/instances/delete");
        Assert.Equal("gt-secret-key", deleteReq.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task CreateWorkspace_CancelAfterPost_CleansUpOrphanAndRethrowsCancellation()
    {
        using var cts = new CancellationTokenSource();
        var deleted = false;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-ok", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234,
                        "[{\"gpuCount\":1,\"cpuCores\":128,\"ramGb\":242,\"diskSizeGb\":1217,\"hourlyRate\":2.5234,\"isSlice\":false}]")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
            if (req.Method == HttpMethod.Get && path == "/api/instances")
                return FakeHttp.Json("{\"success\":true,\"data\":[{\"id\":\"inst-orphan\",\"name\":\"turboocr-test\"}]}");
            if (req.Method == HttpMethod.Post && path == "/api/instances/delete")
            {
                deleted = true;
                return FakeHttp.Json("{\"success\":true,\"data\":{}}");
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.CreateWorkspaceAsync(Cred(), Spec(), cts.Token));

        Assert.True(deleted);
    }

    [Fact]
    public async Task CreateWorkspace_CleanupFails_SurfacesCleanupFailureWithoutLeakingKey()
    {
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-ok", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234,
                        "[{\"gpuCount\":1,\"cpuCores\":128,\"ramGb\":242,\"diskSizeGb\":1217,\"hourlyRate\":2.5234,\"isSlice\":false}]")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
                throw new HttpRequestException("connection reset");
            if (req.Method == HttpMethod.Get && path == "/api/instances")
                return FakeHttp.Text("list failed", HttpStatusCode.InternalServerError);
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Contains("pembersihan", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dashboard GPUtw", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gt-secret-key", ex.Message);
    }

    [Fact]
    public async Task GetWorkspace_404ReturnsNull_AndParsesFailedStatusAndProxy()
    {
        var http = new FakeHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/missing"))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return FakeHttp.Json(InstanceJson("inst-123", "FAILED"));
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        Assert.Null(await provider.GetWorkspaceAsync(Cred(), "missing"));
        var ws = await provider.GetWorkspaceAsync(Cred(), "inst-123");
        Assert.NotNull(ws);
        Assert.Equal(WorkspaceStatus.Error, ws!.Status);
        Assert.Equal("https://8090-inst-123.gputw.ai", ws.ProxyBaseUrl);
        Assert.Equal("sm120-pro6000", ws.ComputeOptionKey);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.5", ws.Image);
    }

    [Fact]
    public async Task HasActiveInstance_RunningMakesPortPublicOnce_AndReturnsTrue()
    {
        var patchBodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path == "/api/instances/inst-123")
                return FakeHttp.Json(InstanceJson("inst-123", "RUNNING"));
            if (req.Method == HttpMethod.Patch && path == "/api/instances/inst-123/ports")
            {
                patchBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return FakeHttp.Json("{\"success\":true,\"data\":{\"id\":\"inst-123\"}}");
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        Assert.True(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));
        Assert.True(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        Assert.Single(patchBodies);
        using var doc = JsonDocument.Parse(patchBodies[0]);
        Assert.Equal(8090, doc.RootElement.GetProperty("ports")[0].GetInt32());
        Assert.Equal("public", doc.RootElement.GetProperty("portAccess").GetProperty("8090").GetProperty("mode").GetString());
    }

    [Fact]
    public async Task HasActiveInstance_PortPatchPermanentError_ThrowsFastWithScopeMessage()
    {
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path == "/api/instances/inst-123")
                return FakeHttp.Json(InstanceJson("inst-123", "RUNNING"));
            if (req.Method == HttpMethod.Patch && path == "/api/instances/inst-123/ports")
                return FakeHttp.Json("{\"success\":false,\"data\":null,\"error\":\"Missing required scope: ports:manage\",\"code\":\"FORBIDDEN\"}", HttpStatusCode.Forbidden);
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        Assert.Equal(403, ex.StatusCode);
        Assert.Contains("port publik", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ports:manage", ex.Message);
        Assert.DoesNotContain("gt-secret-key", ex.Message);
    }

    [Fact]
    public async Task HasActiveInstance_PortPatchTransientError_RetriesOnNextCheck()
    {
        var patchCalls = 0;
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path == "/api/instances/inst-123")
                return FakeHttp.Json(InstanceJson("inst-123", "RUNNING"));
            if (req.Method == HttpMethod.Patch && path == "/api/instances/inst-123/ports")
            {
                patchCalls++;
                if (patchCalls == 1)
                    return FakeHttp.Json("{\"success\":false,\"data\":null,\"error\":\"temporary\",\"code\":\"UNAVAILABLE\"}", HttpStatusCode.ServiceUnavailable);
                return FakeHttp.Json("{\"success\":true,\"data\":{}}");
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        Assert.True(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));
        Assert.True(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));
        Assert.True(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        Assert.Equal(2, patchCalls);
    }

    [Fact]
    public async Task HasActiveInstance_MapsDeployingRunningAndTerminalStatuses()
    {
        var status = "DEPLOYING";
        var http = new FakeHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/instances/inst-123")
            {
                if (status == "404") return new HttpResponseMessage(HttpStatusCode.NotFound);
                return FakeHttp.Json(InstanceJson("inst-123", status));
            }
            if (req.Method == HttpMethod.Patch) return FakeHttp.Json("{\"success\":true,\"data\":{}}");
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        Assert.True(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        status = "FAILED";
        Assert.False(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        status = "STOPPED";
        Assert.False(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        status = "TERMINATED";
        Assert.False(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));

        status = "404";
        Assert.False(await provider.HasActiveInstanceAsync(Cred(), "inst-123"));
    }

    [Fact]
    public async Task Lifecycle_StartStopTerminate_CallExpectedEndpoints()
    {
        var calls = new List<string>();
        var bodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Content != null) bodies.Add(req.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return FakeHttp.Json("{\"success\":true,\"data\":{}}");
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await provider.StartWorkspaceAsync(Cred(), "inst-123");
        await provider.StopWorkspaceAsync(Cred(), "inst-123");
        await provider.TerminateWorkspaceAsync(Cred(), "inst-123");

        Assert.Equal(new[]
        {
            "POST /api/instances/inst-123/restart",
            "POST /api/instances/stop",
            "POST /api/instances/delete",
        }, calls);
        Assert.Equal("{\"mode\":\"same\"}", bodies[0]);
        Assert.Contains("\"instanceId\":\"inst-123\"", bodies[1]);
        Assert.Contains("\"instanceId\":\"inst-123\"", bodies[2]);
    }

    [Fact]
    public async Task Terminate_MaintenanceConflict_RetriesWithAbandonMaintenance()
    {
        var bodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/instances/delete")
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                bodies.Add(body);
                if (bodies.Count == 1)
                    return FakeHttp.Json("{\"success\":false,\"data\":null,\"error\":\"This instance is under maintenance\",\"code\":\"INSTANCE_IN_MAINTENANCE\"}", HttpStatusCode.Conflict);
                return FakeHttp.Json("{\"success\":true,\"data\":{}}");
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await provider.TerminateWorkspaceAsync(Cred(), "inst-123");

        Assert.Equal(2, bodies.Count);
        Assert.Contains("\"skipVaultSave\":true", bodies[0]);
        Assert.Contains("\"abandonMaintenance\":true", bodies[1]);
    }

    [Fact]
    public async Task Terminate_NotFound_Tolerated_OtherErrorThrowsWithoutLeakingKey()
    {
        var http404 = new FakeHttp((_, _) => FakeHttp.Text("not found", HttpStatusCode.NotFound));
        var p404 = new GpuTwProvider(new HttpClient(http404), Base);
        await p404.TerminateWorkspaceAsync(Cred(), "inst-missing");

        var http500 = new FakeHttp((_, _) => FakeHttp.Json(
            "{\"success\":false,\"data\":null,\"error\":\"boom\",\"code\":\"INTERNAL\"}",
            HttpStatusCode.InternalServerError));
        var p500 = new GpuTwProvider(new HttpClient(http500), Base);
        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => p500.TerminateWorkspaceAsync(Cred(), "inst-123"));
        Assert.Contains("GPUtw HTTP 500", ex.Message);
        Assert.Contains("boom", ex.Message);
        Assert.DoesNotContain("gt-secret-key", ex.Message);
    }

    sealed class ThrowingReadContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new IOException("body read failed"));
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task CreateWorkspace_BodyReadFailsAfterCreated_CleansUpOrphanByName()
    {
        var deleteBodies = new List<string>();
        var http = new FakeHttp((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/gpus/active") return FakeHttp.Json(CatalogJson);
            if (path == "/api/nodes/available")
                return FakeHttp.Json(NodesJson(
                    Node("npro-ok", "cat-pro6000", "RTX PRO 6000 96GB · Workstation", 1, 1, "amd64", 2.5234,
                        "[{\"gpuCount\":1,\"cpuCores\":128,\"ramGb\":242,\"diskSizeGb\":1217,\"hourlyRate\":2.5234,\"isSlice\":false}]")));
            if (req.Method == HttpMethod.Post && path == "/api/instances/create")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ThrowingReadContent() };
            if (req.Method == HttpMethod.Get && path == "/api/instances")
                return FakeHttp.Json("{\"success\":true,\"data\":[{\"id\":\"inst-orphan\",\"name\":\"turboocr-test\"}]}");
            if (req.Method == HttpMethod.Post && path == "/api/instances/delete")
            {
                deleteBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return FakeHttp.Json("{\"success\":true,\"data\":{}}");
            }
            return FakeHttp.Text("unexpected", HttpStatusCode.NotFound);
        });
        var provider = new GpuTwProvider(new HttpClient(http), Base);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.CreateWorkspaceAsync(Cred(), Spec()));

        Assert.Single(deleteBodies);
        using var doc = JsonDocument.Parse(deleteBodies[0]);
        Assert.Equal("inst-orphan", doc.RootElement.GetProperty("instanceId").GetString());
    }

    [Fact]
    public async Task CreateWorkspace_UnknownOption_ThrowsBeforeHttp()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Text("unexpected", HttpStatusCode.NotFound));
        var provider = new GpuTwProvider(new HttpClient(http), Base);
        var spec = new WorkspaceSpec { Name = "x", Image = "img:v1", ComputeOptionKey = "nope", Environment = new() };

        await Assert.ThrowsAsync<CloudProviderException>(() => provider.CreateWorkspaceAsync(Cred(), spec));
        Assert.Empty(http.Requests);
    }
}
