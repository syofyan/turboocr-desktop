using System.Collections.Concurrent;
using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;
using TurboOcr.TestSupport;
using Xunit;

namespace TurboOcr.Core.Tests;

public class OcrJobServiceTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-job-{Guid.NewGuid():N}");
    readonly string _input;
    readonly string _output;

    public OcrJobServiceTests()
    {
        _input = Path.Combine(_root, "in");
        _output = Path.Combine(_root, "out");
        Directory.CreateDirectory(_input);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    void AddPdf(string relative, string content = "%PDF-1.4\n<< /Type /Page >>\n") => AddFile(relative, content);

    void AddFile(string relative, string content = "file-bytes")
    {
        var path = Path.Combine(_input, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    static OcrJobRequest Request(ICloudProvider provider, OutputFormat format = OutputFormat.Json, int concurrency = 2, IProgress<JobProgress>? progress = null) => new()
    {
        Provider = provider,
        Credential = new ProviderCredential { ApiKey = "key", Organization = "org", Project = "default" },
        ComputeOption = provider.ComputeOptions[0],
        ImageRef = "kapteng/dtractor-turboocr:v1.0.4",
        InputDirectory = "",
        OutputDirectory = "",
        Format = format,
        Dpi = 120,
        Concurrency = concurrency,
        ReadyTimeout = TimeSpan.FromSeconds(2),
        PollInterval = TimeSpan.FromMilliseconds(5),
        Progress = progress,
    };

    OcrJobRequest BaseRequest(ICloudProvider provider, OutputFormat format = OutputFormat.Json, int concurrency = 2, IProgress<JobProgress>? progress = null, bool includeSubfolders = false, Action<string>? onWorkspaceAllocated = null, Action? onWorkspaceReleased = null, int? maxStartupAttempts = null, TimeSpan? startupRetryDelay = null, TimeSpan? startupInstanceGrace = null, TimeSpan? startupInstanceCheckInterval = null)
    {
        var r = Request(provider, format, concurrency, progress);
        return new OcrJobRequest
        {
            OnWorkspaceAllocated = onWorkspaceAllocated,
            OnWorkspaceReleased = onWorkspaceReleased,
            MaxStartupAttempts = maxStartupAttempts ?? 3,
            StartupRetryDelay = startupRetryDelay ?? TimeSpan.FromSeconds(2),
            StartupInstanceGrace = startupInstanceGrace ?? TimeSpan.FromSeconds(15),
            StartupInstanceCheckInterval = startupInstanceCheckInterval ?? TimeSpan.FromSeconds(4),
            Provider = r.Provider,
            Credential = r.Credential,
            ComputeOption = r.ComputeOption,
            ImageRef = r.ImageRef,
            InputDirectory = _input,
            OutputDirectory = _output,
            IncludeSubfolders = includeSubfolders,
            Format = r.Format,
            Dpi = r.Dpi,
            Concurrency = r.Concurrency,
            ReadyTimeout = r.ReadyTimeout,
            PollInterval = r.PollInterval,
            Progress = r.Progress,
        };
    }

    static OcrJobService CreateTimedService(FakeFactory factory, ManualTimeProvider time) =>
        new(
            factory,
            (span, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                time.Advance(span);
                return Task.CompletedTask;
            },
            timeProvider: time);

    sealed class FakeProvider : ICloudProvider
    {
        public string Key => "fake";
        public string DisplayName => "Fake";
        public bool BillsFromRequestStart { get; set; } = true;
        public DateTimeOffset? CreatedAtUtc { get; set; }
        public DateTimeOffset? ContainerStartedAtUtc { get; set; }
        public int ContainerStartCalls { get; private set; }
        public IReadOnlyList<ComputeOption> ComputeOptions { get; } = new[]
        {
            new ComputeOption { Key = "sm120-5090", Title = "RTX 5090", VramGb = 32, PricePerHour = 0.36, DefaultConcurrency = 12 },
        };
        public List<WorkspaceSpec> Specs { get; } = new();
        public List<string> Terminated { get; } = new();
        public List<string> Stopped { get; } = new();
        public int CreateCalls { get; private set; }
        public int TerminateCalls { get; private set; }
        public Exception? CreateException { get; set; }
        public Exception? TerminateException { get; set; }
        public int TerminateFailuresRemaining { get; set; }
        public string ProxyBaseUrl { get; set; } = "https://box.example";
        public CloudWorkspace? CreateResult { get; set; }

        public Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ComputePriceQuote>>(Array.Empty<ComputePriceQuote>());

        public Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
        {
            CreateCalls++;
            Specs.Add(spec);
            if (CreateException != null) throw CreateException;
            return Task.FromResult(CreateResult ?? new CloudWorkspace
            {
                Id = $"box-{CreateCalls}",
                Name = spec.Name,
                ProviderKey = "fake",
                Status = WorkspaceStatus.Running,
                ProxyBaseUrl = ProxyBaseUrl,
                Image = spec.Image,
                ComputeOptionKey = spec.ComputeOptionKey,
                CreatedAtUtc = CreatedAtUtc,
            });
        }

        public Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<CloudWorkspace?>(new CloudWorkspace
            {
                Id = workspaceId,
                ProviderKey = "fake",
                Status = WorkspaceStatus.Running,
                ProxyBaseUrl = ProxyBaseUrl,
            });

        public Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            Stopped.Add(workspaceId);
            return Task.CompletedTask;
        }

        public Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            TerminateCalls++;
            if (TerminateFailuresRemaining > 0)
            {
                TerminateFailuresRemaining--;
                throw TerminateException ?? new InvalidOperationException("terminate failed");
            }
            if (TerminateException != null) throw TerminateException;
            Terminated.Add(workspaceId);
            return Task.CompletedTask;
        }

        public Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            ContainerStartCalls++;
            return Task.FromResult(ContainerStartedAtUtc);
        }

        public WorkspaceBilling? ActualBilling { get; set; }
        public Func<string, WorkspaceBilling?>? BillingHandler { get; set; }
        public List<string> BillingRequested { get; } = new();
        public Task<WorkspaceBilling?> GetBillingAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            BillingRequested.Add(workspaceId);
            return Task.FromResult(BillingHandler?.Invoke(workspaceId) ?? ActualBilling);
        }
        public Func<int, bool?>? ActiveInstanceHandler { get; set; }
        public Exception? ActiveInstanceException { get; set; }
        public bool? ActiveInstanceResult { get; set; } = true;
        public int ActiveInstanceCalls { get; private set; }
        public Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            ActiveInstanceCalls++;
            if (ActiveInstanceException != null) throw ActiveInstanceException;
            return Task.FromResult(ActiveInstanceHandler?.Invoke(CreateCalls) ?? ActiveInstanceResult);
        }

        public Dictionary<string, string> BuildEnvironment(string boxApiKey) => new() { ["TURBOOCR_API_KEY"] = boxApiKey };
        public Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential) => new();
    }

    sealed class FakeOcrClient : ITurboOcrClient
    {
        public int ReadyCalls { get; private set; }
        public bool ReadyResult { get; set; } = true;
        public Func<CancellationToken, Task<bool>>? ReadyHandler { get; set; }
        public List<string> Calls { get; } = new();
        public Func<string, int, CancellationToken, Task<OcrJsonResult>>? JsonHandler { get; set; }
        public Func<string, int, CancellationToken, Task<OcrMarkdownResult>>? MarkdownHandler { get; set; }
        public Func<string, CancellationToken, Task<OcrJsonResult>>? ImageJsonHandler { get; set; }
        public Func<string, CancellationToken, Task<OcrMarkdownResult>>? ImageMarkdownHandler { get; set; }
        public int MaxConcurrent { get; private set; }
        int _current;

        public async Task<bool> CheckLiveAsync(CancellationToken ct = default) => true;

        public async Task<bool> CheckReadyAsync(CancellationToken ct = default)
        {
            ReadyCalls++;
            if (ReadyHandler != null) return await ReadyHandler(ct);
            return ReadyResult;
        }

        async Task<T> Track<T>(string kind, string pdf, int dpi, CancellationToken ct, Func<string, int, CancellationToken, Task<T>>? handler, T fallback)
        {
            lock (Calls) Calls.Add($"{kind}:{Path.GetFileName(pdf)}");
            var current = Interlocked.Increment(ref _current);
            lock (Calls) MaxConcurrent = Math.Max(MaxConcurrent, current);
            try
            {
                await Task.Delay(15, ct);
                return handler != null ? await handler(pdf, dpi, ct) : fallback;
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }

        public Task<OcrJsonResult> RecognizeJsonAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
            Track("json", pdfPath, dpi, ct, JsonHandler,
                new OcrJsonResult("{\"pages\":[{\"page\":1,\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1));

        public Task<OcrMarkdownResult> RecognizeMarkdownAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
            Track("md", pdfPath, dpi, ct, MarkdownHandler,
                new OcrMarkdownResult("<table><tr><td>x</td></tr></table>\n", new[] { "<table><tr><td>x</td></tr></table>" }, 1, 1));

        async Task<T> TrackImage<T>(string kind, string imagePath, CancellationToken ct, Func<string, CancellationToken, Task<T>>? handler, T fallback)
        {
            lock (Calls) Calls.Add($"{kind}:{Path.GetFileName(imagePath)}");
            var current = Interlocked.Increment(ref _current);
            lock (Calls) MaxConcurrent = Math.Max(MaxConcurrent, current);
            try
            {
                await Task.Delay(15, ct);
                return handler != null ? await handler(imagePath, ct) : fallback;
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }

        public Task<OcrJsonResult> RecognizeImageJsonAsync(string imagePath, CancellationToken ct = default) =>
            TrackImage("imgjson", imagePath, ct, ImageJsonHandler,
                new OcrJsonResult("{\"pages\":[{\"page\":1,\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1));

        public Task<OcrMarkdownResult> RecognizeImageMarkdownAsync(string imagePath, CancellationToken ct = default) =>
            TrackImage("imgmd", imagePath, ct, ImageMarkdownHandler,
                new OcrMarkdownResult("<table><tr><td>x</td></tr></table>\n", new[] { "<table><tr><td>x</td></tr></table>" }, 1, 1));
    }

    sealed class FakeFactory : ITurboOcrClientFactory
    {
        public FakeOcrClient Client { get; } = new();
        public List<(string BaseUrl, string ApiKey, IReadOnlyDictionary<string, string>? Headers)> Created { get; } = new();
        public ITurboOcrClient Create(string baseUrl, string apiKey, IReadOnlyDictionary<string, string>? extraHeaders = null)
        {
            Created.Add((baseUrl, apiKey, extraHeaders));
            return Client;
        }
    }

    sealed class ProgressCollector : IProgress<JobProgress>
    {
        public ConcurrentQueue<JobProgress> Items { get; } = new();
        public void Report(JobProgress value) => Items.Enqueue(value);
    }

    [Fact]
    public async Task Run_Success_ProcessesJsonFilesAutoStopsBoxAndWritesOutputs()
    {
        AddPdf("a.pdf");
        AddPdf("sub/b.pdf");
        var provider = new FakeProvider();
        var progress = new ProgressCollector();
        var factory = new FakeFactory();
        factory.Client.JsonHandler = (path, dpi, _) =>
        {
            var pages = Path.GetFileName(path) == "a.pdf" ? 2 : 1;
            var tables = Path.GetFileName(path) == "a.pdf" ? 1 : 0;
            return Task.FromResult(new OcrJsonResult(
                $"{{\"pages\":[],\"file\":\"{Path.GetFileName(path)}\"}}", pages, tables, tables));
        };
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Json, progress: progress, includeSubfolders: true));

        Assert.Null(summary.FatalError);
        Assert.Null(summary.CleanupWarning);
        Assert.False(summary.Cancelled);
        Assert.True(summary.BoxCreated);
        Assert.Equal(2, summary.TotalFiles);
        Assert.True(summary.SucceededFiles == 2, string.Join(" | ", summary.Files.Select(f => $"{f.RelativePath}:{f.Success}:{f.Error}")));
        Assert.Equal(0, summary.FailedFiles);
        Assert.Equal(3, summary.TotalPages);
        Assert.Equal(1, summary.TablePages);
        Assert.Equal(1, summary.Tables);
        Assert.Equal(1, summary.ZeroTableFiles);
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
        Assert.Equal(1, provider.TerminateCalls);
        Assert.Empty(provider.Stopped);
        Assert.Equal(Path.Combine(_output, "json", "a.pdf".Replace(".pdf", ".json")), summary.Files.Single(f => f.RelativePath == "a.pdf").JsonOutputPath);
        var nestedPath = Path.Combine(_output, "json", "sub", "b.json");
        Assert.True(File.Exists(nestedPath));
        Assert.Equal(Path.Combine(_output, "json", "sub", "b.json"), summary.Files.Single(f => f.RelativePath == "sub/b.pdf").JsonOutputPath);
        Assert.False(Directory.Exists(Path.Combine(_output, "markdown")));
        Assert.Contains("0 tabel", summary.Files.Single(f => f.RelativePath == "sub/b.pdf").Warning);

        var spec = Assert.Single(provider.Specs);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.4", spec.Image);
        Assert.Equal("sm120-5090", spec.ComputeOptionKey);
        Assert.Equal(8090, spec.ExposedPort);
        var boxKey = spec.Environment["TURBOOCR_API_KEY"];
        Assert.Equal(64, boxKey.Length);
        var created = Assert.Single(factory.Created);
        Assert.Equal("https://box.example", created.BaseUrl);
        Assert.Equal(boxKey, created.ApiKey);
        Assert.True(created.Headers!.Count == 0);

        var last = progress.Items.Last(p => p.Phase == "Memproses OCR…");
        Assert.Equal(2, last.CompletedFiles);
        Assert.Equal(2, last.TotalFiles);
        Assert.Equal(2, last.ProcessedPageUnits);
        Assert.Equal(2, last.TotalPageUnits);
        Assert.Equal(2, last.RequestsCompleted);
        Assert.Equal(2, last.TotalRequests);
        Assert.Contains(progress.Items, p => p.Phase == "Menghapus box…");
    }

    [Fact]
    public async Task Run_TwoRuns_GenerateDifferentRandomBoxApiKeys()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        await service.RunAsync(BaseRequest(provider));
        await service.RunAsync(BaseRequest(provider));

        Assert.Equal(2, provider.Specs.Count);
        Assert.NotEqual(provider.Specs[0].Environment["TURBOOCR_API_KEY"], provider.Specs[1].Environment["TURBOOCR_API_KEY"]);
    }

    [Fact]
    public async Task Run_BothMode_CallsMarkdownThenJsonPerFileAndWritesBothOutputs()
    {
        AddPdf("a.pdf");
        AddPdf("b.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        var perFileOrder = new ConcurrentDictionary<string, List<string>>();
        factory.Client.MarkdownHandler = (path, dpi, _) =>
        {
            var name = Path.GetFileName(path);
            lock (perFileOrder.GetOrAdd(name, _ => new List<string>())) perFileOrder[name].Add("md");
            Assert.Equal(120, dpi);
            return Task.FromResult(new OcrMarkdownResult("<table><tr><td>x</td></tr></table>\n", new[] { "<table><tr><td>x</td></tr></table>" }, 1, 1));
        };
        factory.Client.JsonHandler = (path, dpi, _) =>
        {
            var name = Path.GetFileName(path);
            lock (perFileOrder.GetOrAdd(name, _ => new List<string>())) perFileOrder[name].Add("json");
            return Task.FromResult(new OcrJsonResult("{\"pages\":[{\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1));
        };
        var progress = new ProgressCollector();
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Both, concurrency: 1, progress: progress));

        Assert.Equal(2, summary.SucceededFiles);
        foreach (var name in new[] { "a.pdf", "b.pdf" })
        {
            Assert.Equal(new[] { "md", "json" }, perFileOrder[name]);
            var stem = name[..^4];
            Assert.True(File.Exists(Path.Combine(_output, "json", stem + ".json")));
            Assert.True(File.Exists(Path.Combine(_output, "markdown", stem + ".md")));
        }
        var fileResult = summary.Files[0];
        Assert.Equal(2, fileResult.Requests);
        Assert.Equal(1, fileResult.Pages);
        Assert.Equal(1, fileResult.TablePages);
        var last = progress.Items.Last(p => p.Phase == "Memproses OCR…");
        Assert.Equal(4, last.TotalRequests);
        Assert.Equal(4, last.RequestsCompleted);
        Assert.Equal(4, last.TotalPageUnits);
        Assert.Equal(4, last.ProcessedPageUnits);
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
    }

    [Fact]
    public async Task Run_MarkdownOnly_WritesMarkdownAndCountsTablePages()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        factory.Client.MarkdownHandler = (_, _, _) =>
            Task.FromResult(new OcrMarkdownResult("plain\n", new[] { "plain" }, 1, 0));
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Markdown));

        var file = Assert.Single(summary.Files);
        Assert.Equal(1, summary.ZeroTableFiles);
        Assert.Equal(0, summary.TablePages);
        Assert.Contains("0 tabel", file.Warning);
        Assert.True(File.Exists(Path.Combine(_output, "markdown", "a.md")));
        Assert.False(Directory.Exists(Path.Combine(_output, "json")));
        Assert.Equal("plain\n", await File.ReadAllTextAsync(Path.Combine(_output, "markdown", "a.md")));
    }

    [Fact]
    public async Task Run_FileError_ContinuesOtherFilesAndStillTerminatesBox()
    {
        AddPdf("bad.pdf");
        AddPdf("good.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        factory.Client.JsonHandler = (path, _, _) =>
        {
            if (Path.GetFileName(path) == "bad.pdf")
                throw new OcrBoxException(400, "invalid pdf");
            return Task.FromResult(new OcrJsonResult("{\"pages\":[{\"tables\":[]}]}", 1, 0, 0));
        };
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Json, concurrency: 1));

        Assert.Equal(2, summary.TotalFiles);
        Assert.Equal(1, summary.SucceededFiles);
        Assert.Equal(1, summary.FailedFiles);
        Assert.Equal(1, summary.ZeroTableFiles);
        var bad = summary.Files.Single(f => f.RelativePath == "bad.pdf");
        Assert.False(bad.Success);
        Assert.Contains("HTTP 400", bad.Error);
        Assert.False(File.Exists(Path.Combine(_output, "json", "bad.json")));
        Assert.True(File.Exists(Path.Combine(_output, "json", "good.json")));
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
    }

    [Fact]
    public async Task Run_OversizedPdf_IsFailedWithoutUpload_AndValidOnesStillProcess()
    {
        AddPdf("ok.pdf");
        using (var fs = File.Create(Path.Combine(_input, "big.pdf"))) fs.SetLength(InputFileDiscovery.MaxFileBytes + 1);
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        var progress = new ProgressCollector();
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Json, progress: progress));

        Assert.Equal(2, summary.TotalFiles);
        Assert.Equal(1, summary.SucceededFiles);
        Assert.Equal(1, summary.FailedFiles);
        var big = summary.Files.Single(f => f.RelativePath == "big.pdf");
        Assert.False(big.Success);
        Assert.Contains("50 MB", big.Error);
        Assert.DoesNotContain(factory.Client.Calls, c => c.Contains("big.pdf"));
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
        Assert.Equal(2, progress.Items.Last().TotalFiles);
        Assert.Equal(2, provider.Specs[0].Environment.Count);
        Assert.Equal("4", provider.Specs[0].Environment["PIPELINE_POOL_SIZE"]);
    }

    [Fact]
    public async Task Run_AllOversized_CreatesNoBox()
    {
        using (var fs = File.Create(Path.Combine(_input, "big.pdf"))) fs.SetLength(InputFileDiscovery.MaxFileBytes + 1);
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Equal(0, provider.CreateCalls);
        Assert.False(summary.BoxCreated);
        Assert.Equal(1, summary.FailedFiles);
        Assert.NotNull(summary.FatalError);
        Assert.Empty(factory.Client.Calls);
    }

    [Fact]
    public async Task Run_NoPdfFiles_CreatesNoBoxAndReportsFatalError()
    {
        var provider = new FakeProvider();
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Equal(0, provider.CreateCalls);
        Assert.Equal(0, summary.TotalFiles);
        Assert.Contains("Tidak ada file PDF", summary.FatalError);
    }

    [Fact]
    public async Task Run_ProvisioningFailure_ReportsFatalErrorWithoutCleanup()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { CreateException = new CloudProviderException(403, "SaladCloud HTTP 403: forbidden") };
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.False(summary.BoxCreated);
        Assert.Contains("403", summary.FatalError);
        Assert.Equal(0, provider.TerminateCalls);
        Assert.Equal(0, summary.EstimatedCostUsd);
    }

    [Fact]
    public async Task Run_SaladBilling_StartsAtContainerStartedTime()
    {
        AddPdf("a.pdf");
        var time = new ManualTimeProvider(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var startedAt = time.GetUtcNow().AddMinutes(-3);
        var provider = new FakeProvider { BillsFromRequestStart = false, ContainerStartedAtUtc = startedAt };
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask, timeProvider: time);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Null(summary.FatalError);
        Assert.Equal(1, provider.ContainerStartCalls);
        Assert.Equal(TimeSpan.FromMinutes(3), summary.BillingDuration);
        Assert.Equal(BillingSourceKind.Calculated, summary.BillingSource);
        Assert.Equal(
            CostEstimator.EstimateUsd(provider.ComputeOptions[0].PricePerHour, summary.BillingDuration),
            summary.EstimatedCostUsd, 9);
    }

    [Fact]
    public async Task Run_RunPodBilling_StartsAtCreatedAtAndIgnoresContainerStart()
    {
        AddPdf("a.pdf");
        var time = new ManualTimeProvider(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var createdAt = time.GetUtcNow().AddMinutes(-2);
        var provider = new FakeProvider
        {
            BillsFromRequestStart = true,
            CreatedAtUtc = createdAt,
            ContainerStartedAtUtc = time.GetUtcNow().AddMinutes(-20),
        };
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask, timeProvider: time);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Equal(0, provider.ContainerStartCalls);
        Assert.Equal(TimeSpan.FromMinutes(2), summary.BillingDuration);
        Assert.Equal(BillingSourceKind.Calculated, summary.BillingSource);
    }

    [Fact]
    public async Task Run_ProviderBillingLedger_OverridesLocalDurationRateAndCost()
    {
        AddPdf("a.pdf");
        var time = new ManualTimeProvider(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var provider = new FakeProvider
        {
            BillsFromRequestStart = true,
            CreatedAtUtc = time.GetUtcNow().AddMinutes(-5),
            ActualBilling = new WorkspaceBilling
            {
                Runs = new[]
                {
                    new WorkspaceBillingRun
                    {
                        Id = "run-1",
                        StartedAtUtc = time.GetUtcNow().AddSeconds(20),
                        EndedAtUtc = time.GetUtcNow().AddSeconds(34),
                        EndStatus = "TERMINATED",
                        HourlyRate = 0.5,
                        DurationSeconds = 14,
                        Active = false,
                    },
                },
            },
        };
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask, timeProvider: time);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Equal(BillingSourceKind.Provider, summary.BillingSource);
        Assert.Equal(TimeSpan.FromSeconds(14), summary.BillingDuration);
        Assert.Equal(0.5, summary.PricePerHour, 9);
        Assert.Equal(14 * 0.5 / 3600.0, summary.EstimatedCostUsd, 9);
        Assert.Equal(new[] { "box-1" }, provider.BillingRequested);
    }

    [Fact]
    public async Task Run_StartupRetry_CombinesProviderBillingFromAllBoxes()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider
        {
            BillingHandler = workspaceId => new WorkspaceBilling
            {
                Runs = new[]
                {
                    new WorkspaceBillingRun
                    {
                        Id = "run-" + workspaceId,
                        HourlyRate = 0.5,
                        DurationSeconds = workspaceId == "box-1" ? 3 : 11,
                    },
                },
            },
        };
        provider.ActiveInstanceHandler = createCalls => createCalls != 1;
        var factory = new FakeFactory();
        factory.Client.ReadyHandler = _ => Task.FromResult(provider.CreateCalls >= 2);
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider,
            maxStartupAttempts: 3,
            startupRetryDelay: TimeSpan.Zero,
            startupInstanceGrace: TimeSpan.Zero,
            startupInstanceCheckInterval: TimeSpan.FromMilliseconds(1)));

        Assert.Equal(BillingSourceKind.Provider, summary.BillingSource);
        Assert.Equal(TimeSpan.FromSeconds(14), summary.BillingDuration);
        Assert.Equal(0.5, summary.PricePerHour, 9);
        Assert.Equal(14 * 0.5 / 3600.0, summary.EstimatedCostUsd, 9);
        Assert.Equal(new[] { "box-1", "box-2" }, provider.BillingRequested);
    }

    [Fact]
    public async Task Run_SaladBilling_WithoutContainerStart_FallsBackToUrlReachable()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { BillsFromRequestStart = false, ContainerStartedAtUtc = null };
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Null(summary.FatalError);
        Assert.True(provider.ContainerStartCalls >= 1);
        Assert.True(summary.BillingDuration >= TimeSpan.Zero);
        Assert.True(summary.BillingDuration <= summary.Duration);
    }

    [Fact]
    public async Task Run_StartupBoxDiesBeforeReady_RetriesNewBoxAndSucceeds()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        provider.ActiveInstanceHandler = createCalls => createCalls == 1 ? false : true;
        var factory = new FakeFactory();
        factory.Client.ReadyHandler = _ => Task.FromResult(provider.CreateCalls >= 2);
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider,
            maxStartupAttempts: 3,
            startupRetryDelay: TimeSpan.Zero,
            startupInstanceGrace: TimeSpan.Zero,
            startupInstanceCheckInterval: TimeSpan.FromMilliseconds(1)));

        Assert.Null(summary.FatalError);
        Assert.Null(summary.CleanupWarning);
        Assert.Equal(1, summary.SucceededFiles);
        Assert.Equal(2, summary.StartupAttempts);
        Assert.Equal(2, provider.CreateCalls);
        Assert.Equal(new[] { "box-1", "box-2" }, provider.Terminated);
    }

    [Fact]
    public async Task Run_ActiveInstancePermanentError_FailsFastAndCleansUp()
    {
        AddPdf("a.pdf");
        var time = new ManualTimeProvider();
        var provider = new FakeProvider
        {
            ActiveInstanceException = new CloudProviderException(403, "GPUtw HTTP 403: Missing required scope: ports:manage"),
        };
        var service = CreateTimedService(new FakeFactory { Client = { ReadyResult = false } }, time);
        var request = BaseRequest(provider,
            maxStartupAttempts: 3,
            startupRetryDelay: TimeSpan.Zero,
            startupInstanceGrace: TimeSpan.Zero,
            startupInstanceCheckInterval: TimeSpan.FromMilliseconds(1));
        var fast = new OcrJobRequest
        {
            Provider = request.Provider,
            Credential = request.Credential,
            ComputeOption = request.ComputeOption,
            ImageRef = request.ImageRef,
            InputDirectory = request.InputDirectory,
            OutputDirectory = request.OutputDirectory,
            Format = request.Format,
            Dpi = request.Dpi,
            Concurrency = request.Concurrency,
            ReadyTimeout = TimeSpan.FromSeconds(10),
            PollInterval = TimeSpan.FromMilliseconds(5),
            MaxStartupAttempts = request.MaxStartupAttempts,
            StartupRetryDelay = request.StartupRetryDelay,
            StartupInstanceGrace = request.StartupInstanceGrace,
            StartupInstanceCheckInterval = request.StartupInstanceCheckInterval,
        };

        var started = time.GetTimestamp();
        var summary = await service.RunAsync(fast);
        var elapsed = time.GetElapsedTime(started);

        Assert.NotNull(summary.FatalError);
        Assert.Contains("403", summary.FatalError);
        Assert.Equal(1, summary.StartupAttempts);
        Assert.Equal(1, provider.CreateCalls);
        Assert.Equal(new[] { "box-1" }, provider.Terminated);
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"fail-fast took {elapsed}");
    }

    [Fact]
    public async Task Run_StartupBoxDies_ExhaustsAttemptsAndTerminatesAllBoxes()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { ActiveInstanceResult = false };
        var factory = new FakeFactory { Client = { ReadyResult = false } };
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider,
            maxStartupAttempts: 2,
            startupRetryDelay: TimeSpan.Zero,
            startupInstanceGrace: TimeSpan.Zero,
            startupInstanceCheckInterval: TimeSpan.FromMilliseconds(1)));

        Assert.NotNull(summary.FatalError);
        Assert.Contains("2 percobaan", summary.FatalError);
        Assert.Equal(2, summary.StartupAttempts);
        Assert.Equal(2, provider.CreateCalls);
        Assert.Equal(new[] { "box-1", "box-2" }, provider.Terminated);
    }

    [Fact]
    public async Task Run_ReadyTimeoutWithActiveInstance_DoesNotRetry()
    {
        AddPdf("a.pdf");
        var time = new ManualTimeProvider();
        var provider = new FakeProvider { ActiveInstanceResult = true };
        var factory = new FakeFactory { Client = { ReadyResult = false } };
        var service = CreateTimedService(factory, time);
        var request = BaseRequest(provider,
            maxStartupAttempts: 3,
            startupRetryDelay: TimeSpan.Zero,
            startupInstanceGrace: TimeSpan.Zero,
            startupInstanceCheckInterval: TimeSpan.FromMilliseconds(1));
        var fast = new OcrJobRequest
        {
            Provider = request.Provider,
            Credential = request.Credential,
            ComputeOption = request.ComputeOption,
            ImageRef = request.ImageRef,
            InputDirectory = request.InputDirectory,
            OutputDirectory = request.OutputDirectory,
            Format = request.Format,
            Dpi = request.Dpi,
            Concurrency = request.Concurrency,
            ReadyTimeout = TimeSpan.FromMilliseconds(30),
            PollInterval = TimeSpan.FromMilliseconds(5),
            MaxStartupAttempts = request.MaxStartupAttempts,
            StartupRetryDelay = request.StartupRetryDelay,
            StartupInstanceGrace = request.StartupInstanceGrace,
            StartupInstanceCheckInterval = request.StartupInstanceCheckInterval,
        };

        var summary = await service.RunAsync(fast);

        Assert.NotNull(summary.FatalError);
        Assert.Contains("siap", summary.FatalError);
        Assert.Equal(1, summary.StartupAttempts);
        Assert.Equal(1, provider.CreateCalls);
        Assert.Equal(new[] { "box-1" }, provider.Terminated);
    }

    [Fact]
    public async Task Run_StartupDeadAndCleanupFails_StopsWithoutCreatingAnotherBox()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { ActiveInstanceResult = false, TerminateFailuresRemaining = 3 };
        var factory = new FakeFactory { Client = { ReadyResult = false } };
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider,
            maxStartupAttempts: 3,
            startupRetryDelay: TimeSpan.Zero,
            startupInstanceGrace: TimeSpan.Zero,
            startupInstanceCheckInterval: TimeSpan.FromMilliseconds(1)));

        Assert.NotNull(summary.FatalError);
        Assert.Contains("Penghapusan box gagal", summary.FatalError);
        Assert.NotNull(summary.CleanupWarning);
        Assert.Equal(1, summary.StartupAttempts);
        Assert.Equal(1, provider.CreateCalls);
    }

    [Fact]
    public async Task Run_WorkspaceCallbacks_AllocatedAndReleasedAfterCleanup()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var allocated = new List<string>();
        var released = 0;
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider,
            onWorkspaceAllocated: id => allocated.Add(id),
            onWorkspaceReleased: () => released++));

        Assert.Null(summary.FatalError);
        Assert.Equal(new[] { "box-1" }, allocated);
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task Run_WorkspaceCallback_NotReleasedWhenCleanupFails()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { TerminateFailuresRemaining = 3 };
        var released = 0;
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, onWorkspaceReleased: () => released++));

        Assert.NotNull(summary.CleanupWarning);
        Assert.Equal(0, released);
    }

    [Fact]
    public async Task Run_BoxNeverReady_TimesOutAndTerminatesBox()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        factory.Client.ReadyResult = false;
        var request = BaseRequest(provider);
        var fast = new OcrJobRequest
        {
            Provider = request.Provider,
            Credential = request.Credential,
            ComputeOption = request.ComputeOption,
            ImageRef = request.ImageRef,
            InputDirectory = request.InputDirectory,
            OutputDirectory = request.OutputDirectory,
            Format = request.Format,
            Dpi = request.Dpi,
            Concurrency = request.Concurrency,
            ReadyTimeout = TimeSpan.FromMilliseconds(30),
            PollInterval = TimeSpan.FromMilliseconds(5),
        };
        var time = new ManualTimeProvider();
        var service = CreateTimedService(factory, time);

        var summary = await service.RunAsync(fast);

        Assert.NotNull(summary.FatalError);
        Assert.Contains("siap", summary.FatalError);
        Assert.True(summary.BoxCreated);
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
        Assert.True(factory.Client.ReadyCalls >= 2);
        Assert.Equal(TimeSpan.FromMilliseconds(30), time.GetUtcNow() - new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Run_CancelDuringWaitReady_TerminatesBoxAndReturnsCancelledSummary()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        using var cts = new CancellationTokenSource();
        factory.Client.ReadyHandler = async ct =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return true;
        };
        var service = new OcrJobService(factory, (span, ct) => Task.Delay(span, ct));

        var summary = await service.RunAsync(BaseRequest(provider), cts.Token);

        Assert.True(summary.Cancelled);
        Assert.True(summary.BoxCreated);
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
    }

    [Fact]
    public async Task Run_CancelDuringProcessing_TerminatesBoxAndReturnsCancelledSummary()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        using var cts = new CancellationTokenSource();
        factory.Client.JsonHandler = async (_, _, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return new OcrJsonResult("{}", 1, 0, 0);
        };
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Json, concurrency: 1), cts.Token);

        Assert.True(summary.Cancelled);
        Assert.Equal(0, summary.SucceededFiles);
        Assert.Equal(1, summary.TotalFiles);
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
    }

    [Fact]
    public async Task Run_ConcurrencyLimit_IsRespected()
    {
        for (var i = 0; i < 5; i++) AddPdf($"f{i}.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Json, concurrency: 2));

        Assert.Equal(5, summary.SucceededFiles);
        Assert.InRange(factory.Client.MaxConcurrent, 1, 2);
        Assert.Equal(2, factory.Client.MaxConcurrent);
    }

    [Fact]
    public async Task Run_ImageFiles_ProcessBothModeViaImageEndpointsAndWriteOutputs()
    {
        AddFile("scan.png", "png-bytes");
        AddFile("sub/photo.jpg", "jpg-bytes");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        factory.Client.ImageMarkdownHandler = (_, _) =>
            Task.FromResult(new OcrMarkdownResult("<table></table>\n", new[] { "<table></table>" }, 1, 1));
        factory.Client.ImageJsonHandler = (_, _) =>
            Task.FromResult(new OcrJsonResult("{\"pages\":[{\"page\":1,\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1));
        var progress = new ProgressCollector();
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Both, concurrency: 1, progress: progress, includeSubfolders: true));

        Assert.Null(summary.FatalError);
        Assert.Equal(2, summary.TotalFiles);
        Assert.Equal(2, summary.SucceededFiles);
        Assert.Equal(0, summary.FailedFiles);
        Assert.Equal(2, summary.TotalPages);
        Assert.Equal(2, summary.TablePages);
        Assert.Equal(2, summary.Tables);
        Assert.Equal(4, progress.Items.Last().TotalRequests);
        Assert.True(File.Exists(Path.Combine(_output, "json", "scan.json")));
        Assert.True(File.Exists(Path.Combine(_output, "markdown", "scan.md")));
        Assert.True(File.Exists(Path.Combine(_output, "json", "sub", "photo.json")));
        Assert.True(File.Exists(Path.Combine(_output, "markdown", "sub", "photo.md")));
        Assert.Contains("imgmd:scan.png", factory.Client.Calls);
        Assert.Contains("imgjson:scan.png", factory.Client.Calls);
        Assert.Contains("imgmd:photo.jpg", factory.Client.Calls);
        Assert.Contains("imgjson:photo.jpg", factory.Client.Calls);
        Assert.DoesNotContain(factory.Client.Calls, c => c.StartsWith("json:") || c.StartsWith("md:"));
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
    }

    [Fact]
    public async Task Run_MixedPdfAndImages_ProcessesAllSupportedFiles()
    {
        AddPdf("doc.pdf");
        AddFile("foto.webp", "webp-bytes");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Json, concurrency: 1));

        Assert.Equal(2, summary.SucceededFiles);
        Assert.Contains("json:doc.pdf", factory.Client.Calls);
        Assert.Contains("imgjson:foto.webp", factory.Client.Calls);
    }

    [Fact]
    public async Task Run_TerminateRetry_RecoversTransientCleanupFailure()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { TerminateFailuresRemaining = 2 };
        var delays = 0;
        var service = new OcrJobService(new FakeFactory(), (_, _) => { delays++; return Task.CompletedTask; });

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Null(summary.CleanupWarning);
        Assert.Equal(3, provider.TerminateCalls);
        Assert.Equal("box-1", Assert.Single(provider.Terminated));
        Assert.Equal(2, delays);
    }

    [Fact]
    public async Task Run_TerminateFailsAll_ReportsManualDeleteWarningWithoutStopFallback()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider { TerminateFailuresRemaining = 99, TerminateException = new InvalidOperationException("boom") };
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Equal(3, provider.TerminateCalls);
        Assert.Empty(provider.Stopped); // seragam: langsung delete, bukan fallback stop
        Assert.NotNull(summary.CleanupWarning);
        Assert.Contains("GAGAL menghapus box", summary.CleanupWarning);
        Assert.Contains("hapus secara manual", summary.CleanupWarning);
        Assert.True(summary.SucceededFiles == 1);
    }

    [Fact]
    public async Task Run_EmptyProxyUrl_FetchesWorkspaceUntilUrlAvailable()
    {
        AddPdf("a.pdf");
        var provider = new FakeProvider();
        var factory = new FakeFactory();
        var createWorkspace = new CloudWorkspace { Id = "box-9", ProviderKey = "fake", ProxyBaseUrl = "" };
        provider.CreateResult = createWorkspace;
        provider.ProxyBaseUrl = "https://late.example";
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider));

        Assert.Null(summary.FatalError);
        Assert.Equal("https://late.example", factory.Created.Single().BaseUrl);
        Assert.Equal("box-9", Assert.Single(provider.Terminated));
    }

    [Fact]
    public async Task Run_InvalidArguments_Throw()
    {
        var provider = new FakeProvider();
        var service = new OcrJobService(new FakeFactory(), (_, _) => Task.CompletedTask);
        var req = BaseRequest(provider);
        var badDpi = new OcrJobRequest
        {
            Provider = req.Provider,
            Credential = req.Credential,
            ComputeOption = req.ComputeOption,
            ImageRef = req.ImageRef,
            InputDirectory = req.InputDirectory,
            OutputDirectory = req.OutputDirectory,
            Dpi = 10,
        };
        var badConcurrency = new OcrJobRequest
        {
            Provider = req.Provider,
            Credential = req.Credential,
            ComputeOption = req.ComputeOption,
            ImageRef = req.ImageRef,
            InputDirectory = req.InputDirectory,
            OutputDirectory = req.OutputDirectory,
            Concurrency = 32,
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.RunAsync(badDpi));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.RunAsync(badConcurrency));
    }

    [Fact]
    public async Task Run_ProgressIncludesEstimatedTotalPageUnitsAndZeroTableWarnings()
    {
        AddPdf("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n<< /Type /Page >>\n");
        AddPdf("b.pdf");
        var provider = new FakeProvider();
        var progress = new ProgressCollector();
        var factory = new FakeFactory();
        factory.Client.MarkdownHandler = (path, _, _) =>
        {
            var pages = Path.GetFileName(path) == "a.pdf" ? 2 : 1;
            return Task.FromResult(new OcrMarkdownResult("plain\n", Enumerable.Repeat("plain", pages).ToArray(), pages, 0));
        };
        factory.Client.JsonHandler = (path, _, _) =>
        {
            var pages = Path.GetFileName(path) == "a.pdf" ? 2 : 1;
            return Task.FromResult(new OcrJsonResult("{\"pages\":[{\"tables\":[]}]}", pages, 0, 0));
        };
        var service = new OcrJobService(factory, (_, _) => Task.CompletedTask);

        var summary = await service.RunAsync(BaseRequest(provider, OutputFormat.Both, concurrency: 1, progress: progress));

        Assert.Equal(3, summary.TotalPages);
        Assert.Equal(2, summary.ZeroTableFiles);
        Assert.Contains(progress.Items, p => p.TotalPages == 3 && p.TotalPageUnits == 6 && p.TotalRequests == 4);
        Assert.Equal(3, progress.Items.Last().CompletedPages);
        Assert.Equal(6, progress.Items.Last().ProcessedPageUnits);
        Assert.Equal(4, progress.Items.Last().RequestsCompleted);
        Assert.Equal(2, progress.Items.Last().CompletedFiles);
    }
}
