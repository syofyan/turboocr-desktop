using System.Text.Json;
using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.Storage;
using TurboOcr.Mcp;
using TurboOcr.TestSupport;
using Xunit;

namespace TurboOcr.Mcp.Tests;

public class OcrMcpServiceTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-mcp-{Guid.NewGuid():N}");
    readonly string _input;
    readonly string _userData;

    public OcrMcpServiceTests()
    {
        _input = Path.Combine(_root, "in");
        _userData = Path.Combine(_root, "appdata");
        Directory.CreateDirectory(_input);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    void AddFile(string relative, string content = "x")
    {
        var path = Path.Combine(_input, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    sealed class FakeSettingsStore : ISettingsStore
    {
        public AppSettings Settings { get; set; } = new()
        {
            ProviderKey = "salad",
            SaladApiKey = "salad-secret-key-1234567890",
            SaladOrganization = "org",
            SaladProject = "default",
            ComputeOptionKey = "sm120-5090",
        };
        public AppSettings Load() => Settings;
        public void Save(AppSettings settings) => Settings = settings;
    }

    sealed class FakeTagService : IImageTagService
    {
        public Task<ImageTagCatalog> GetTagsAsync(CancellationToken ct = default) =>
            Task.FromResult(new ImageTagCatalog
            {
                Tags = new[]
                {
                    new ImageTagInfo { Name = "v1.0.6" },
                    new ImageTagInfo { Name = "v1.0.5" },
                },
            });
    }

    sealed class FakeProvider : ICloudProvider
    {
        public FakeProvider(
            string key = "salad",
            string displayName = "SaladCloud",
            bool billsFromRequestStart = false,
            IReadOnlyList<ComputeOption>? options = null)
        {
            Key = key;
            DisplayName = displayName;
            BillsFromRequestStart = billsFromRequestStart;
            ComputeOptions = options ?? DefaultOptions;
        }

        static readonly IReadOnlyList<ComputeOption> DefaultOptions = new[]
        {
            new ComputeOption
            {
                Key = "sm120-5080", Title = "RTX 5080", Subtitle = "16 GB VRAM", VramGb = 16,
                PricePerHour = 0.21, FamilyKey = "sm_120", FamilyTitle = "Blackwell", DefaultConcurrency = 12,
            },
            new ComputeOption
            {
                Key = "sm120-5090", Title = "RTX 5090", Subtitle = "32 GB VRAM", VramGb = 32,
                PricePerHour = 0.37, FamilyKey = "sm_120", FamilyTitle = "Blackwell", DefaultConcurrency = 12,
            },
        };

        public string Key { get; }
        public string DisplayName { get; }
        public bool BillsFromRequestStart { get; }
        public IReadOnlyList<ComputeOption> ComputeOptions { get; }
        public List<WorkspaceSpec> Specs { get; } = new();
        public List<string> Terminated { get; } = new();
        public TaskCompletionSource CreateCalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool GpuAvailable { get; set; } = true;
        public double LivePrice { get; set; } = 0.37;
        public ProviderCredential? LastCredential { get; private set; }
        public WorkspaceBilling? ActualBilling { get; set; }
        public Task<WorkspaceBilling?> GetBillingAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult(ActualBilling);

        public Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default)
        {
            LastCredential = credential;
            IReadOnlyList<ComputePriceQuote> quotes = ComputeOptions.Select(o => new ComputePriceQuote
            {
                ComputeOptionKey = o.Key,
                PricePerHour = o.PricePerHour,
                Availability = GpuAvailable ? "HIGH" : "NONE",
                Available = GpuAvailable,
            }).ToList();
            return Task.FromResult(quotes);
        }
        public Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
        {
            Specs.Add(spec);
            CreateCalled.TrySetResult();
            return Task.FromResult(new CloudWorkspace
            {
                Id = "box-1",
                Name = spec.Name,
                ProviderKey = Key,
                Status = WorkspaceStatus.Running,
                ProxyBaseUrl = "https://box.example",
                Image = spec.Image,
                ComputeOptionKey = spec.ComputeOptionKey,
            });
        }
        public Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<CloudWorkspace?>(null);
        public Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            Terminated.Add(workspaceId);
            return Task.CompletedTask;
        }
        public Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(DateTimeOffset.UtcNow.AddSeconds(-5));
        public Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<bool?>(true);
        public Dictionary<string, string> BuildEnvironment(string boxApiKey) => new() { ["TURBOOCR_API_KEY"] = boxApiKey };
        public Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential) => new();
    }

    sealed class FakeOcrClient : ITurboOcrClient
    {
        public TaskCompletionSource<bool>? JsonGate { get; set; }
        public Task<bool> CheckLiveAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CheckReadyAsync(CancellationToken ct = default) => Task.FromResult(true);
        public async Task<OcrJsonResult> RecognizeJsonAsync(string pdfPath, int dpi, CancellationToken ct = default)
        {
            if (JsonGate != null)
                await JsonGate.Task.WaitAsync(ct);
            return new OcrJsonResult("{\"pages\":[{\"page\":1,\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1);
        }
        public Task<OcrMarkdownResult> RecognizeMarkdownAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
            Task.FromResult(new OcrMarkdownResult("<table></table>\n", new[] { "<table></table>" }, 1, 1));
        public Task<OcrJsonResult> RecognizeImageJsonAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(new OcrJsonResult("{\"pages\":[{\"page\":1}]}", 1, 0, 0));
        public Task<OcrMarkdownResult> RecognizeImageMarkdownAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(new OcrMarkdownResult("markdown\n", new[] { "markdown" }, 1, 0));
    }

    sealed class FakeClientFactory : ITurboOcrClientFactory
    {
        public FakeOcrClient Client { get; } = new();
        public ITurboOcrClient Create(string baseUrl, string apiKey, IReadOnlyDictionary<string, string>? extraHeaders = null) => Client;
    }

    (OcrMcpService Service, FakeProvider Provider, FakeClientFactory Factory, FakeSettingsStore Store) CreateService(
        Action<AppSettings>? configure = null, TimeProvider? timeProvider = null)
    {
        var store = new FakeSettingsStore();
        configure?.Invoke(store.Settings);
        var provider = new FakeProvider();
        var factory = new FakeClientFactory();
        var service = new OcrMcpService(
            store,
            new ICloudProvider[] { provider },
            new FakeTagService(),
            new OcrJobService(factory, timeProvider: timeProvider),
            _userData,
            TimeSpan.FromSeconds(5),
            timeProvider);
        return (service, provider, factory, store);
    }

    static JsonElement Parse(object result) => JsonDocument.Parse(McpJson.Serialize(result)).RootElement.Clone();
    static JsonElement ParseString(string json) => JsonDocument.Parse(json).RootElement.Clone();

    static async Task<JsonElement> WaitForTerminalAsync(OcrMcpService service, string jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var status = Parse(await service.GetJobStatusAsync(jobId));
            if (status.GetProperty("status").GetString() != "running") return status;
            await Task.Delay(10);
        }
        throw new Xunit.Sdk.XunitException("Job tidak selesai dalam batas waktu test.");
    }

    [Fact]
    public async Task ScanInput_CountsPdfImagesPagesAndOversized()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n<< /Type /Page >>\n");
        AddFile("img.png");
        AddFile("sub/b.jpg");
        var oversized = Path.Combine(_input, "big.pdf");
        File.WriteAllText(oversized, "%PDF-1.4\n");
        using (var fs = File.OpenWrite(oversized)) fs.SetLength(InputFileDiscovery.MaxFileBytes + 1);
        var (service, _, _, _) = CreateService();

        var result = Parse(await OcrMcpService.ScanInputAsync(_input, includeSubfolders: true));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(4, result.GetProperty("total_files").GetInt32());
        Assert.Equal(2, result.GetProperty("pdf_files").GetInt32());
        Assert.Equal(2, result.GetProperty("image_files").GetInt32());
        Assert.Equal(5, result.GetProperty("total_pages_estimate").GetInt32());
        Assert.Equal(1, result.GetProperty("oversized_files").GetInt32());
    }

    [Fact]
    public async Task StartOcr_WithoutConfirm_ReturnsConfirmationRequired()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, _, _, _) = CreateService();

        var ex = await Assert.ThrowsAsync<McpToolException>(() => service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Confirm = false,
        }));
        Assert.Equal("confirmation_required", ex.Code);
    }

    [Fact]
    public async Task StartOcr_InvalidFormatAndDpi_AreRejected()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, _, _, _) = CreateService();

        var fmt = await Assert.ThrowsAsync<McpToolException>(() => service.StartOcrAsync(new StartOcrArgs
        { InputDirectory = _input, Confirm = true, Format = "xml" }));
        Assert.Equal("invalid_format", fmt.Code);

        var dpi = await Assert.ThrowsAsync<McpToolException>(() => service.StartOcrAsync(new StartOcrArgs
        { InputDirectory = _input, Confirm = true, Dpi = 10 }));
        Assert.Equal("invalid_dpi", dpi.Code);
    }

    [Fact]
    public async Task StartOcr_CompletesJob_ReturnsSummaryAndResults_AndReleasesLock()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, provider, _, _) = CreateService();
        var start = Parse(await service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Format = "json",
            Confirm = true,
        }));
        var jobId = start.GetProperty("job_id").GetString()!;
        Assert.Equal("running", start.GetProperty("status").GetString());

        var status = await WaitForTerminalAsync(service, jobId);
        Assert.Equal("succeeded", status.GetProperty("status").GetString());

        var summary = Parse(await service.GetJobSummaryAsync(jobId));
        Assert.True(summary.GetProperty("completed").GetBoolean());
        Assert.Equal(1, summary.GetProperty("succeeded_files").GetInt32());
        Assert.Equal(0, summary.GetProperty("failed_files").GetInt32());
        Assert.Equal(1, summary.GetProperty("total_pages").GetInt32());
        Assert.Equal("sm120-5080", provider.Specs[0].ComputeOptionKey);
        Assert.Equal("v1.0.6", Path.GetFileName(provider.Specs[0].Image).Split(':').Last());
        Assert.Equal("2", provider.Specs[0].Environment["PIPELINE_POOL_SIZE"]);
        Assert.Equal("medium", provider.LastCredential?.Priority);
        Assert.True(summary.GetProperty("estimated_cost_usd").GetDouble() > 0);
        Assert.Equal("calculated", summary.GetProperty("billing_source").GetString());

        var results = Parse(await service.ListResultsAsync(jobId));
        var file = results.GetProperty("files")[0];
        Assert.Equal("json/a.json", file.GetProperty("json_output").GetString());
        var read = Parse(await service.ReadResultAsync(jobId, "json/a.json"));
        Assert.Contains("pages", read.GetProperty("content").GetString());

        await Assert.ThrowsAsync<McpToolException>(() => service.ReadResultAsync(jobId, "../escape.json"));

        var lockPath = AppDataPaths.JobLockFilePath(_userData);
        using var reacquired = JobLock.TryAcquire(lockPath);
        Assert.NotNull(reacquired);

        var statePath = AppDataPaths.McpJobStateFilePath(_userData);
        Assert.False(File.Exists(statePath));
    }

    [Fact]
    public async Task StartOcr_NoFormat_DefaultsToMarkdownOnly()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, _, _, _) = CreateService();
        var start = Parse(await service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Confirm = true,
        }));
        var jobId = start.GetProperty("job_id").GetString()!;
        var status = await WaitForTerminalAsync(service, jobId);
        Assert.Equal("succeeded", status.GetProperty("status").GetString());
        var results = Parse(await service.ListResultsAsync(jobId));
        var file = results.GetProperty("files")[0];
        Assert.Equal("", file.GetProperty("json_output").GetString());
        Assert.Equal("markdown/a.md", file.GetProperty("markdown_output").GetString());
        Assert.True(File.Exists(Path.Combine(_input, "ocr-output", "markdown", "a.md")));
        Assert.False(Directory.Exists(Path.Combine(_input, "ocr-output", "json")));
    }

    [Fact]
    public async Task StartOcr_WithProviderBilling_ReportsProviderBillingSource()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, provider, _, _) = CreateService();
        provider.ActualBilling = new WorkspaceBilling
        {
            Runs = new[]
            {
                new WorkspaceBillingRun { Id = "run-1", DurationSeconds = 14, HourlyRate = 0.5, EndStatus = "TERMINATED" },
            },
        };

        var start = Parse(await service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Format = "json",
            Confirm = true,
        }));
        var jobId = start.GetProperty("job_id").GetString()!;
        var status = await WaitForTerminalAsync(service, jobId);
        Assert.Equal("succeeded", status.GetProperty("status").GetString());

        var summary = Parse(await service.GetJobSummaryAsync(jobId));
        Assert.Equal("provider", summary.GetProperty("billing_source").GetString());
        Assert.Equal(14, summary.GetProperty("billing_duration_seconds").GetDouble(), 3);
        Assert.Equal(0.5, summary.GetProperty("price_per_hour_usd").GetDouble(), 3);
        Assert.Equal(14 * 0.5 / 3600.0, summary.GetProperty("estimated_cost_usd").GetDouble(), 6);
    }

    [Fact]
    public async Task StartOcr_WhenJobActive_SecondStartIsBusy_AndCancelCleansUp()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, provider, factory, _) = CreateService();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Client.JsonGate = gate;

        var start = Parse(await service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Format = "json",
            Confirm = true,
        }));
        var jobId = start.GetProperty("job_id").GetString()!;
        await provider.CreateCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var runningSummary = Parse(await service.GetJobSummaryAsync(jobId));
        Assert.False(runningSummary.GetProperty("completed").GetBoolean());
        Assert.Equal("running", runningSummary.GetProperty("status").GetString());

        var busy = await Assert.ThrowsAsync<McpToolException>(() => service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Format = "json",
            Confirm = true,
        }));
        Assert.Equal("job_busy", busy.Code);

        var cancel = Parse(await service.CancelJobAsync(jobId));
        Assert.True(cancel.GetProperty("cancellation_requested").GetBoolean());
        Assert.Equal("cancelled", cancel.GetProperty("status").GetString());
        Assert.Contains("box-1", provider.Terminated);

        gate.TrySetResult(true);
        var lockPath = AppDataPaths.JobLockFilePath(_userData);
        using var reacquired = JobLock.TryAcquire(lockPath);
        Assert.NotNull(reacquired);
    }

    [Fact]
    public async Task GetJobStatus_ElapsedUsesInjectedTimeProvider()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var startedAt = new DateTimeOffset(2027, 1, 2, 1, 2, 3, TimeSpan.Zero);
        var time = new ManualTimeProvider(startedAt);
        var (service, _, factory, _) = CreateService(timeProvider: time);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Client.JsonGate = gate;

        var start = Parse(await service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = _input,
            Format = "json",
            Confirm = true,
        }));
        var jobId = start.GetProperty("job_id").GetString()!;

        time.Advance(TimeSpan.FromSeconds(5));
        var status = Parse(await service.GetJobStatusAsync(jobId));
        var cancel = Parse(await service.CancelJobAsync(jobId));
        gate.TrySetResult(true);

        Assert.Equal("running", status.GetProperty("status").GetString());
        Assert.Equal(5.0, status.GetProperty("elapsed_seconds").GetDouble(), 3);
        Assert.Equal(startedAt, status.GetProperty("started_at_utc").GetDateTimeOffset().ToUniversalTime());
        Assert.True(cancel.GetProperty("cancellation_requested").GetBoolean());
        Assert.Equal("cancelled", cancel.GetProperty("status").GetString());
    }

    [Fact]
    public async Task StartOcr_PrunesCompletedAndFailedJobsBeyondRetentionLimit()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var time = new ManualTimeProvider();
        var (service, _, _, _) = CreateService(timeProvider: time);
        var ids = new List<string>();
        var failingOutput = Path.Combine(_input, "a.pdf", "out");

        for (var i = 0; i < 21; i++)
        {
            var start = Parse(await service.StartOcrAsync(new StartOcrArgs
            {
                InputDirectory = _input,
                OutputDirectory = failingOutput,
                Format = "json",
                Confirm = true,
            }));
            var jobId = start.GetProperty("job_id").GetString()!;
            ids.Add(jobId);

            var status = await WaitForTerminalAsync(service, jobId);
            Assert.Equal("failed", status.GetProperty("status").GetString());
            time.Advance(TimeSpan.FromSeconds(1));
        }

        await Assert.ThrowsAsync<McpToolException>(() => service.GetJobStatusAsync(ids[0]));
        var oldestKept = Parse(await service.GetJobStatusAsync(ids[1]));
        Assert.Equal("failed", oldestKept.GetProperty("status").GetString());
        var latest = Parse(await service.GetJobStatusAsync(ids[^1]));
        Assert.Equal("failed", latest.GetProperty("status").GetString());
    }

    [Fact]
    public async Task EstimateCost_NoGpu_UsesStandarPresetAndMediumPriority()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, provider, _, store) = CreateService();
        store.Settings.SaladPriority = "batch";

        var result = Parse(await service.EstimateCostAsync(_input, "salad", null, "json", false));

        Assert.Equal("sm120-5080", result.GetProperty("gpu_key").GetString());
        Assert.Equal(0.21, result.GetProperty("price_per_hour_usd").GetDouble(), 3);
        Assert.Equal("medium", provider.LastCredential?.Priority);
    }

    [Fact]
    public async Task EstimateCost_ExplicitGpu_UsesSettingsPriority()
    {
        AddFile("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n");
        var (service, provider, _, store) = CreateService();
        store.Settings.SaladPriority = "batch";

        var result = Parse(await service.EstimateCostAsync(_input, "salad", "sm120-5090", "json", false));

        Assert.Equal("sm120-5090", result.GetProperty("gpu_key").GetString());
        Assert.Equal("batch", provider.LastCredential?.Priority);
    }

    [Fact]
    public async Task ListProvidersGpus_DoesNotLeakCredentials_AndShowsLivePrice()
    {
        var (service, _, _, _) = CreateService();
        var result = Parse(await service.ListProvidersGpusAsync());
        var json = McpJson.Serialize(result);
        Assert.DoesNotContain("salad-secret-key-1234567890", json);
        var providerNode = result.GetProperty("providers")[0];
        Assert.Equal("sm120-5080", providerNode.GetProperty("default_gpu_key").GetString());
        Assert.Equal("sm120-5080", providerNode.GetProperty("presets").GetProperty("standar").GetString());
        Assert.Equal("sm120-5090", providerNode.GetProperty("presets").GetProperty("cepat").GetString());
        var gpu = providerNode.GetProperty("gpus").EnumerateArray().Single(g => g.GetProperty("key").GetString() == "sm120-5090");
        Assert.Equal("live", gpu.GetProperty("price_source").GetString());
        Assert.Equal(0.37, gpu.GetProperty("price_per_hour_usd").GetDouble(), 3);
        Assert.Equal("cepat", gpu.GetProperty("preset").GetString());
        Assert.Equal("v1.0.6", result.GetProperty("latest_image_tag").GetString());
    }

    [Fact]
    public async Task ListProvidersGpus_GpuTw_ShowsPresetDefaultsAndConfiguredKey()
    {
        var store = new FakeSettingsStore();
        store.Settings.ProviderKey = "gputw";
        store.Settings.GpuTwApiKey = "gt-secret-123";
        var options = new[]
        {
            new ComputeOption { Key = "sm89-4090", Title = "RTX 4090", Subtitle = "24 GB VRAM", VramGb = 24, PricePerHour = 0.70, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
            new ComputeOption { Key = "sm120-5090", Title = "RTX 5090", Subtitle = "32 GB VRAM", VramGb = 32, PricePerHour = 0.875, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
            new ComputeOption { Key = "sm120-pro6000", Title = "RTX PRO 6000", Subtitle = "96 GB VRAM", VramGb = 96, PricePerHour = 2.52, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
        };
        var gputw = new FakeProvider("gputw", "GPUtw", false, options);
        var service = new OcrMcpService(
            store,
            new ICloudProvider[] { gputw },
            new FakeTagService(),
            new OcrJobService(new FakeClientFactory()),
            _userData,
            TimeSpan.FromSeconds(5));

        var result = Parse(await service.ListProvidersGpusAsync());

        var providerNode = result.GetProperty("providers")[0];
        Assert.Equal("gputw", providerNode.GetProperty("key").GetString());
        Assert.Equal("sm89-4090", providerNode.GetProperty("default_gpu_key").GetString());
        Assert.Equal("sm89-4090", providerNode.GetProperty("presets").GetProperty("standar").GetString());
        Assert.Equal("sm120-5090", providerNode.GetProperty("presets").GetProperty("cepat").GetString());
        Assert.True(providerNode.GetProperty("credentials_configured").GetBoolean());
        Assert.False(providerNode.GetProperty("bills_from_request_start").GetBoolean());
        Assert.Equal("gt-secret-123", gputw.LastCredential?.ApiKey);
        var gpus = providerNode.GetProperty("gpus").EnumerateArray().ToList();
        Assert.Equal(3, gpus.Count);
        Assert.Equal("standar", gpus.Single(g => g.GetProperty("key").GetString() == "sm89-4090").GetProperty("preset").GetString());
        Assert.Equal("cepat", gpus.Single(g => g.GetProperty("key").GetString() == "sm120-5090").GetProperty("preset").GetString());
        Assert.Equal("sm120-pro6000", gpus.Single(g => g.GetProperty("key").GetString() == "sm120-pro6000").GetProperty("key").GetString());
    }

    [Fact]
    public async Task ListProvidersGpus_GpuTwEnvKey_EnablesCredentialsWithoutSettingsKey()
    {
        var previous = Environment.GetEnvironmentVariable("TURBOOCR_GPUTW_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("TURBOOCR_GPUTW_API_KEY", "env-gt-key");
            var store = new FakeSettingsStore();
            store.Settings.ProviderKey = "gputw";
            store.Settings.GpuTwApiKey = "";
            var options = new[]
            {
                new ComputeOption { Key = "sm89-4090", Title = "RTX 4090", Subtitle = "24 GB VRAM", VramGb = 24, PricePerHour = 0.70, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
            };
            var gputw = new FakeProvider("gputw", "GPUtw", false, options);
            var service = new OcrMcpService(
                store,
                new ICloudProvider[] { gputw },
                new FakeTagService(),
                new OcrJobService(new FakeClientFactory()),
                _userData,
                TimeSpan.FromSeconds(5));

            var result = Parse(await service.ListProvidersGpusAsync());

            var providerNode = result.GetProperty("providers")[0];
            Assert.True(providerNode.GetProperty("credentials_configured").GetBoolean());
            Assert.Equal("env-gt-key", gputw.LastCredential?.ApiKey);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TURBOOCR_GPUTW_API_KEY", previous);
        }
    }

    [Fact]
    public async Task EstimateCost_WithoutCredentials_ReturnsCredentialsMissing()
    {
        var (service, _, _, store) = CreateService(s => s.SaladApiKey = "");
        var ex = await Assert.ThrowsAsync<McpToolException>(() => service.EstimateCostAsync(_input, null, null, "json", false));
        Assert.Equal("credentials_missing", ex.Code);
    }

    [Fact]
    public async Task CleanupOrphan_TerminatesWorkspaceAndClearsState()
    {
        var (service, provider, _, _) = CreateService();
        var stateStore = new JobStateStore(AppDataPaths.McpJobStateFilePath(_userData));
        stateStore.Save(new JobStateRecord { JobId = "old", ProviderKey = "salad", WorkspaceId = "orphan-1" });

        var warning = await service.CleanupOrphanAsync();

        Assert.Null(warning);
        Assert.Contains("orphan-1", provider.Terminated);
        Assert.Null(stateStore.Load());
    }

    [Fact]
    public async Task OcrTools_ReturnsStructuredErrorJson()
    {
        var (service, _, _, _) = CreateService();
        var tools = new OcrTools(service);
        var result = ParseString(await tools.StartOcr(_input));
        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal("confirmation_required", result.GetProperty("error").GetProperty("code").GetString());
    }
}
