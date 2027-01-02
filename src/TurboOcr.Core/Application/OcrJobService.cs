using System.Globalization;
using System.Security.Cryptography;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Application;

public sealed class OcrJobRequest
{
    public ICloudProvider Provider { get; init; } = null!;
    public ProviderCredential Credential { get; init; } = new();
    public ComputeOption ComputeOption { get; init; } = null!;
    public string ImageRef { get; init; } = "";
    public string InputDirectory { get; init; } = "";
    public string OutputDirectory { get; init; } = "";
    public bool IncludeSubfolders { get; init; }
    public OutputFormat Format { get; init; } = OutputFormat.Markdown;
    public int Dpi { get; init; } = 120;
    public int Concurrency { get; init; } = 12;
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromMinutes(20);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);
    public IProgress<JobProgress>? Progress { get; init; }
    /// <summary>Batas percobaan pembuatan box saat box mati sebelum siap (default 3 = 1 awal + 2 retry).</summary>
    public int MaxStartupAttempts { get; init; } = 3;
    /// <summary>Jeda sebelum membuat box baru setelah box gagal saat startup.</summary>
    public TimeSpan StartupRetryDelay { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Jeda awal sebelum memeriksa status instance (memberi waktu penjadwalan box).</summary>
    public TimeSpan StartupInstanceGrace { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Interval pemeriksaan status instance saat menunggu box siap.</summary>
    public TimeSpan StartupInstanceCheckInterval { get; init; } = TimeSpan.FromSeconds(4);
    /// <summary>Dipanggil setelah workspace/box berhasil dibuat (untuk mencatat state job/orphan cleanup).</summary>
    public Action<string>? OnWorkspaceAllocated { get; init; }
    /// <summary>Dipanggil setelah box berhasil dihapus (cleanup sukses).</summary>
    public Action? OnWorkspaceReleased { get; init; }
}

public sealed class OcrJobException : Exception
{
    public OcrJobException(string message) : base(message) { }
}

/// <summary>
/// Use-case batch OCR: buat box lewat ICloudProvider (API key TurboOCR acak per sesi),
/// tunggu /health/ready, proses PDF dengan concurrency terbatas, tulis output,
/// dan SELALU terminate box di blok finally (sukses, error, cancel, timeout).
/// </summary>
public sealed class OcrJobService
{
    sealed class RunCounters
    {
        public int CompletedFiles;
        public int CompletedPages;
        public int ProcessedUnits;
        public int RequestsCompleted;
    }

    readonly ITurboOcrClientFactory _clientFactory;
    readonly Func<TimeSpan, CancellationToken, Task> _delay;
    readonly Func<string> _apiKeyGenerator;
    readonly TimeProvider _timeProvider;

    public OcrJobService(
        ITurboOcrClientFactory clientFactory,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<string>? apiKeyGenerator = null,
        TimeProvider? timeProvider = null)
    {
        _clientFactory = clientFactory;
        _delay = delay ?? Task.Delay;
        _apiKeyGenerator = apiKeyGenerator ?? GenerateApiKey;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static string GenerateApiKey() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string GenerateWorkspaceName(TimeProvider? timeProvider = null) =>
        $"turboocr-{(timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime:yyyyMMdd-HHmmss}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}";

    static void ValidateRequest(OcrJobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Provider is null) throw new ArgumentException("Provider belum dipilih.", nameof(request));
        if (request.ComputeOption is null) throw new ArgumentException("GPU belum dipilih.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.ImageRef)) throw new ArgumentException("Image TurboOCR belum dipilih.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.InputDirectory)) throw new ArgumentException("Folder input belum dipilih.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.OutputDirectory)) throw new ArgumentException("Folder hasil belum dipilih.", nameof(request));
        if (request.Dpi < 50 || request.Dpi > 300)
            throw new ArgumentOutOfRangeException(nameof(request), "DPI harus di antara 50 dan 300.");
        if (request.Concurrency < 1 || request.Concurrency > 16)
            throw new ArgumentOutOfRangeException(nameof(request), "Concurrency harus di antara 1 dan 16.");
    }

    sealed class StartupBoxStoppedException : Exception
    {
        public StartupBoxStoppedException(string message) : base(message) { }
    }

    public async Task<OcrJobSummary> RunAsync(OcrJobRequest request, CancellationToken ct = default)
    {
        ValidateRequest(request);
        var totalStart = _timeProvider.GetTimestamp();
        TimeSpan TotalElapsed() => _timeProvider.GetElapsedTime(totalStart);
        var files = InputFileDiscovery.Discover(request.InputDirectory, request.IncludeSubfolders);
        if (files.Count == 0)
            return BasicSummary(request, TotalElapsed(), "Tidak ada file PDF atau gambar yang didukung di folder input.");

        var layout = new OcrOutputLayout(request.OutputDirectory, request.Format);
        layout.EnsureDirectories();

        var requestsPerFile = request.Format == OutputFormat.Both ? 2 : 1;
        var results = new OcrFileResult?[files.Count];
        var estimates = new int[files.Count];
        var totalEstimatedPages = 0;
        var totalPageUnits = 0;
        var totalRequests = 0;
        var oversizedCount = 0;

        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (f.IsOversized)
            {
                oversizedCount++;
                results[i] = Failed(f, $"Ukuran file melebihi batas 50 MB ({f.SizeBytes / 1024.0 / 1024.0:0.0} MB).");
                continue;
            }
            estimates[i] = f.Kind == InputFileKind.Image
                ? 1
                : await EstimatePagesAsync(f.FullPath, ct).ConfigureAwait(false);
            totalEstimatedPages += estimates[i];
            totalPageUnits += estimates[i] * requestsPerFile;
            totalRequests += requestsPerFile;
        }

        var validCount = files.Count - oversizedCount;
        if (validCount == 0)
        {
            var failed = results.Where(r => r != null).Select(r => r!).ToList();
            return new OcrJobSummary
            {
                Files = failed,
                TotalFiles = files.Count,
                FailedFiles = failed.Count,
                Duration = TotalElapsed(),
                ProviderKey = request.Provider.Key,
                ComputeOptionTitle = request.ComputeOption.Title,
                PricePerHour = request.ComputeOption.PricePerHour,
                FatalError = "Tidak ada file PDF atau gambar yang dapat diproses karena semua file melebihi batas 50 MB.",
            };
        }

        var counters = new RunCounters { CompletedFiles = oversizedCount };
        void Report(string phase, string? currentFile = null) =>
            request.Progress?.Report(new JobProgress(
                Volatile.Read(ref counters.CompletedFiles),
                files.Count,
                Volatile.Read(ref counters.CompletedPages),
                totalEstimatedPages,
                Volatile.Read(ref counters.ProcessedUnits),
                totalPageUnits,
                Volatile.Read(ref counters.RequestsCompleted),
                totalRequests,
                TotalElapsed(),
                phase,
                currentFile));

        Report("Menyiapkan box…");

        var boxCreated = false;
        var cancelled = false;
        string? fatalError = null;
        string? cleanupWarning = null;
        string? workspaceId = null;
        var boxKey = "";
        DateTimeOffset? billingStart = null;
        var billedBeforeCurrent = TimeSpan.Zero;
        var actualBillings = new List<WorkspaceBilling>();
        var billingEnd = _timeProvider.GetUtcNow();
        var startupAttempts = 0;
        ITurboOcrClient? client = null;

        try
        {
            ct.ThrowIfCancellationRequested();
            boxKey = _apiKeyGenerator();
            var env = request.Provider.BuildEnvironment(boxKey);
            // Desktop yang menentukan ukuran pool pipeline berdasarkan VRAM GPU terpilih
            // (override eksplisit; entrypoint image memakai env ini bila ada).
            env["PIPELINE_POOL_SIZE"] = request.ComputeOption.PipelinePoolSize.ToString(CultureInfo.InvariantCulture);
            var maxAttempts = Math.Max(1, request.MaxStartupAttempts);

            while (client is null)
            {
                startupAttempts++;
                ct.ThrowIfCancellationRequested();
                if (startupAttempts > 1)
                    Report($"Menyiapkan box baru (percobaan {startupAttempts}/{maxAttempts})…");

                var spec = new WorkspaceSpec
                {
                    Name = GenerateWorkspaceName(_timeProvider),
                    Image = request.ImageRef,
                    ComputeOptionKey = request.ComputeOption.Key,
                    Environment = env,
                    DiskGb = 50,
                    ExposedPort = 8090,
                };
                var createRequestedAt = _timeProvider.GetUtcNow();
                var workspace = await request.Provider.CreateWorkspaceAsync(request.Credential, spec, ct).ConfigureAwait(false);
                // RunPod menagih sejak pod dibuat/di-request; SaladCloud baru menagih sejak
                // container mulai (state Starting), yang diambil setelah box merespons.
                billingStart = workspace.CreatedAtUtc ?? (request.Provider.BillsFromRequestStart ? createRequestedAt : null);
                boxCreated = true;
                workspaceId = workspace.Id;
                if (string.IsNullOrWhiteSpace(workspaceId))
                    throw new OcrJobException("Provider tidak mengembalikan ID box.");
                try { request.OnWorkspaceAllocated?.Invoke(workspaceId); } catch { /* callback state tidak boleh menggagalkan job */ }

                try
                {
                    var proxyUrl = await EnsureProxyUrlAsync(request, workspace, ct).ConfigureAwait(false);
                    Report("Menunggu box siap…");
                    var attemptClient = _clientFactory.Create(proxyUrl, boxKey, request.Provider.BuildProxyHeaders(request.Credential));
                    var waitTimeline = await WaitReadyAsync(attemptClient, request, workspaceId, ct).ConfigureAwait(false);
                    if (!billingStart.HasValue && !request.Provider.BillsFromRequestStart)
                        billingStart = waitTimeline.ContainerStartedAtUtc ?? waitTimeline.UrlReachableAtUtc;
                    ct.ThrowIfCancellationRequested();
                    client = attemptClient;
                }
                catch (StartupBoxStoppedException ex)
                {
                    if (billingStart.HasValue)
                    {
                        var failedAt = _timeProvider.GetUtcNow();
                        if (failedAt > billingStart.Value) billedBeforeCurrent += failedAt - billingStart.Value;
                        billingStart = null;
                    }
                    if (startupAttempts >= maxAttempts)
                        throw new OcrJobException($"Box berhenti saat startup setelah {startupAttempts} percobaan: {ex.Message}");

                    Report("Menghapus box gagal…");
                    var failedWorkspaceId = workspaceId;
                    var failedCleanupWarning = await CleanupAsync(request.Provider, request.Credential, failedWorkspaceId).ConfigureAwait(false);
                    var failedBilling = await TryGetBillingAsync(request.Provider, request.Credential, failedWorkspaceId).ConfigureAwait(false);
                    if (failedBilling is not null) actualBillings.Add(failedBilling);
                    workspaceId = null; // sudah dicoba dihapus; jangan dihapus dua kali di finally
                    if (failedCleanupWarning != null)
                    {
                        cleanupWarning = failedCleanupWarning;
                        throw new OcrJobException($"{ex.Message} Penghapusan box gagal: {failedCleanupWarning}");
                    }
                    try { request.OnWorkspaceReleased?.Invoke(); } catch { /* best-effort */ }
                    Report($"Box gagal saat startup; mencoba box baru ({startupAttempts + 1}/{maxAttempts})…");
                    await _delay(request.StartupRetryDelay, ct).ConfigureAwait(false);
                }
            }

            Report("Memproses OCR…");
            var semaphore = new SemaphoreSlim(Math.Clamp(request.Concurrency, 1, 16));
            var tasks = new List<Task>(validCount);
            for (var i = 0; i < files.Count; i++)
            {
                if (results[i] != null) continue;
                var idx = i;
                tasks.Add(Task.Run(async () =>
                {
                    var entry = files[idx];
                    await semaphore.WaitAsync(ct).ConfigureAwait(false);
                    var finished = false;
                    try
                    {
                        var result = await ProcessOneAsync(
                            client, layout, request, entry, estimates[idx], counters, totalPageUnits, totalRequests,
                            files.Count, _timeProvider, Report, ct).ConfigureAwait(false);
                        results[idx] = result;
                        Interlocked.Add(ref counters.CompletedPages, result.Success && result.Pages > 0 ? result.Pages : estimates[idx]);
                        finished = true;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        results[idx] = Failed(entry, ex.Message);
                        Interlocked.Add(ref counters.CompletedPages, estimates[idx]);
                        finished = true;
                    }
                    finally
                    {
                        semaphore.Release();
                        if (finished)
                        {
                            Interlocked.Increment(ref counters.CompletedFiles);
                            Report("Memproses OCR…", entry.RelativePath);
                        }
                    }
                }, ct));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            fatalError = ex.Message;
        }
        finally
        {
            if (boxCreated && !string.IsNullOrWhiteSpace(workspaceId))
            {
                Report("Menghapus box…");
                cleanupWarning = await CleanupAsync(request.Provider, request.Credential, workspaceId).ConfigureAwait(false);
                if (cleanupWarning is null)
                {
                    try { request.OnWorkspaceReleased?.Invoke(); } catch { /* state callback best-effort */ }
                }
            }
            if (boxCreated && !string.IsNullOrWhiteSpace(workspaceId))
            {
                var finalBilling = await TryGetBillingAsync(request.Provider, request.Credential, workspaceId).ConfigureAwait(false);
                if (finalBilling is not null) actualBillings.Add(finalBilling);
            }
            billingEnd = _timeProvider.GetUtcNow();
        }

        var finalFiles = results.Where(r => r != null).Select(r => r!).ToList();
        var currentBilling = billingStart.HasValue && billingEnd > billingStart.Value
            ? billingEnd - billingStart.Value
            : TimeSpan.Zero;
        var calculatedBillingDuration = billedBeforeCurrent + currentBilling;

        WorkspaceBilling? actualBilling = null;
        if (actualBillings.Count > 0)
        {
            actualBilling = new WorkspaceBilling
            {
                Runs = actualBillings.SelectMany(b => b.Runs).ToList(),
            };
        }

        var billingDuration = actualBilling?.TotalDuration ?? calculatedBillingDuration;
        var pricePerHour = request.ComputeOption.PricePerHour;
        var estimatedCostUsd = CostEstimator.EstimateUsd(pricePerHour, billingDuration);
        if (actualBilling is not null)
        {
            if (actualBilling.EffectiveHourlyRate > 0)
                pricePerHour = actualBilling.EffectiveHourlyRate;
            estimatedCostUsd = actualBilling.TotalCostUsd;
        }

        return new OcrJobSummary
        {
            Files = finalFiles,
            TotalFiles = files.Count,
            SucceededFiles = finalFiles.Count(f => f.Success),
            FailedFiles = finalFiles.Count(f => !f.Success),
            TotalPages = finalFiles.Where(f => f.Success).Sum(f => f.Pages),
            TablePages = finalFiles.Where(f => f.Success).Sum(f => f.TablePages),
            Tables = finalFiles.Where(f => f.Success).Sum(f => f.Tables),
            ZeroTableFiles = finalFiles.Count(f => f.Success && f.TablePages == 0),
            Duration = TotalElapsed(),
            BillingDuration = billingDuration,
            EstimatedCostUsd = estimatedCostUsd,
            BillingSource = actualBilling is not null ? BillingSourceKind.Provider : BillingSourceKind.Calculated,
            ProviderKey = request.Provider.Key,
            ComputeOptionTitle = request.ComputeOption.Title,
            PricePerHour = pricePerHour,
            Cancelled = cancelled,
            BoxCreated = boxCreated,
            StartupAttempts = startupAttempts,
            FatalError = fatalError,
            CleanupWarning = cleanupWarning,
        };
    }

    static async Task<OcrFileResult> ProcessOneAsync(
        ITurboOcrClient client,
        OcrOutputLayout layout,
        OcrJobRequest request,
        InputFileEntry entry,
        int pageEstimate,
        RunCounters counters,
        int totalPageUnits,
        int totalRequests,
        int totalFiles,
        TimeProvider timeProvider,
        Action<string, string?> report,
        CancellationToken ct)
    {
        var swStarted = timeProvider.GetTimestamp();
        var rel = entry.RelativePath;
        var jsonPath = "";
        var mdPath = "";
        var pages = 0;
        var tablePages = 0;
        var tables = 0;
        var requests = 0;

        void ReportProgress()
        {
            report("Memproses OCR…", rel);
        }

        try
        {
            if (request.Format is OutputFormat.Markdown or OutputFormat.Both)
            {
                var md = entry.Kind == InputFileKind.Image
                    ? await client.RecognizeImageMarkdownAsync(entry.FullPath, ct).ConfigureAwait(false)
                    : await client.RecognizeMarkdownAsync(entry.FullPath, request.Dpi, ct).ConfigureAwait(false);
                mdPath = layout.MarkdownPathFor(rel);
                await OcrOutputLayout.WriteTextAsync(mdPath, md.Markdown, ct).ConfigureAwait(false);
                requests++;
                Interlocked.Add(ref counters.ProcessedUnits, pageEstimate);
                Interlocked.Increment(ref counters.RequestsCompleted);
                ReportProgress();
                pages = md.PageCount > 0 ? md.PageCount : pageEstimate;
                tablePages = md.TablePageCount;
                tables = CountOccurrences(md.Markdown, "<table");
            }

            if (request.Format is OutputFormat.Json or OutputFormat.Both)
            {
                var json = entry.Kind == InputFileKind.Image
                    ? await client.RecognizeImageJsonAsync(entry.FullPath, ct).ConfigureAwait(false)
                    : await client.RecognizeJsonAsync(entry.FullPath, request.Dpi, ct).ConfigureAwait(false);
                jsonPath = layout.JsonPathFor(rel);
                await OcrOutputLayout.WriteTextAsync(jsonPath, json.RawJson, ct).ConfigureAwait(false);
                requests++;
                Interlocked.Add(ref counters.ProcessedUnits, pageEstimate);
                Interlocked.Increment(ref counters.RequestsCompleted);
                ReportProgress();
                pages = json.PageCount > 0 ? json.PageCount : (pages > 0 ? pages : pageEstimate);
                tablePages = Math.Max(tablePages, json.TablePageCount);
                tables = request.Format == OutputFormat.Both
                    ? Math.Max(tables, json.TableCount)
                    : json.TableCount;
            }

            var warning = tablePages == 0
                ? "0 tabel terdeteksi — dokumen mungkin bukan dokumen bertabel atau OCR gagal mendeteksi tabel."
                : null;
            return new OcrFileResult
            {
                RelativePath = rel,
                FullPath = entry.FullPath,
                Success = true,
                Pages = pages,
                TablePages = tablePages,
                Tables = tables,
                Requests = requests,
                Warning = warning,
                JsonOutputPath = jsonPath,
                MarkdownOutputPath = mdPath,
                Duration = timeProvider.GetElapsedTime(swStarted),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new OcrFileResult
            {
                RelativePath = rel,
                FullPath = entry.FullPath,
                Success = false,
                Error = ex.Message,
                Requests = requests,
                JsonOutputPath = jsonPath,
                MarkdownOutputPath = mdPath,
                Duration = timeProvider.GetElapsedTime(swStarted),
            };
        }
    }

    async Task<string> EnsureProxyUrlAsync(OcrJobRequest request, CloudWorkspace workspace, CancellationToken ct)
    {
        var url = workspace.ProxyBaseUrl;
        if (!string.IsNullOrWhiteSpace(url)) return url;
        var deadline = _timeProvider.GetUtcNow() + request.ReadyTimeout;
        while (string.IsNullOrWhiteSpace(url))
        {
            ct.ThrowIfCancellationRequested();
            if (_timeProvider.GetUtcNow() >= deadline)
                throw new OcrJobException("Box tidak memberikan URL proxy sampai batas waktu habis.");
            await _delay(request.PollInterval, ct).ConfigureAwait(false);
            var refreshed = await request.Provider.GetWorkspaceAsync(request.Credential, workspace.Id, ct).ConfigureAwait(false);
            url = refreshed?.ProxyBaseUrl ?? "";
        }
        return url;
    }

    async Task<(DateTimeOffset UrlReachableAtUtc, DateTimeOffset? ContainerStartedAtUtc)> WaitReadyAsync(
        ITurboOcrClient client, OcrJobRequest request, string workspaceId, CancellationToken ct)
    {
        var startedWaitingAt = _timeProvider.GetUtcNow();
        var deadline = startedWaitingAt + request.ReadyTimeout;
        var urlReachableAt = default(DateTimeOffset);
        DateTimeOffset? containerStartedAt = null;
        var containerStartChecked = false;
        var lastInstanceCheckAt = DateTimeOffset.MinValue;
        var inactiveChecks = 0;

        async Task<DateTimeOffset?> TryGetContainerStartedAsync()
        {
            try
            {
                return await request.Provider.GetContainerStartedAtUtcAsync(request.Credential, workspaceId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return null; // best-effort; fallback ke waktu URL merespons
            }
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (urlReachableAt == default && await client.CheckLiveAsync(ct).ConfigureAwait(false))
            {
                urlReachableAt = _timeProvider.GetUtcNow();
                if (!request.Provider.BillsFromRequestStart && !containerStartChecked)
                {
                    containerStartChecked = true;
                    containerStartedAt = await TryGetContainerStartedAsync().ConfigureAwait(false);
                }
            }
            if (await client.CheckReadyAsync(ct).ConfigureAwait(false))
            {
                if (urlReachableAt == default) urlReachableAt = _timeProvider.GetUtcNow();
                if (!request.Provider.BillsFromRequestStart && containerStartedAt == null)
                    containerStartedAt = await TryGetContainerStartedAsync().ConfigureAwait(false);
                return (urlReachableAt, containerStartedAt);
            }
            var now = _timeProvider.GetUtcNow();
            if (now >= deadline)
                throw new OcrJobException($"Box tidak siap (/health/ready) dalam {request.ReadyTimeout.TotalMinutes:0.#} menit.");
            if (now - startedWaitingAt >= request.StartupInstanceGrace &&
                (lastInstanceCheckAt == DateTimeOffset.MinValue || now - lastInstanceCheckAt >= request.StartupInstanceCheckInterval))
            {
                lastInstanceCheckAt = now;
                bool? active = null;
                try
                {
                    active = await request.Provider.HasActiveInstanceAsync(request.Credential, workspaceId, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (CloudProviderException ex) when (ex.StatusCode is >= 400 and < 500 and not 408 and not 429)
                {
                    // Error permanen (mis. 403 scope API kurang) tidak akan sembuh dengan menunggu;
                    // gagalkan cepat agar box langsung dibersihkan dan tidak menagih sampai timeout.
                    throw new OcrJobException($"Gagal menyiapkan akses box: {ex.Message}");
                }
                catch
                {
                    active = null; // error API sesaat: jangan putuskan box mati
                }

                if (active == false)
                {
                    inactiveChecks++;
                    if (inactiveChecks >= 2)
                        throw new StartupBoxStoppedException("Instance box tidak aktif saat menunggu siap.");
                }
                else if (active == true)
                {
                    inactiveChecks = 0;
                }
            }
            await _delay(request.PollInterval, ct).ConfigureAwait(false);
        }
    }

    static async Task<WorkspaceBilling?> TryGetBillingAsync(ICloudProvider provider, ProviderCredential credential, string workspaceId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return await provider.GetBillingAsync(credential, workspaceId, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Seragam untuk semua provider: box/container/workspace LANGSUNG dihapus (terminate/delete),
    /// bukan sekadar di-stop. Retry 3x; jika tetap gagal, laporkan agar user menghapus manual.
    /// </summary>
    async Task<string?> CleanupAsync(ICloudProvider provider, ProviderCredential credential, string workspaceId)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await provider.TerminateWorkspaceAsync(credential, workspaceId, CancellationToken.None).ConfigureAwait(false);
                return null;
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < 3)
                {
                    try { await _delay(TimeSpan.FromMilliseconds(200), CancellationToken.None).ConfigureAwait(false); }
                    catch { /* best effort */ }
                }
            }
        }

        return $"GAGAL menghapus box {workspaceId} setelah 3 percobaan: {last?.Message}. Silakan hapus secara manual melalui dashboard provider.";
    }

    static async Task<int> EstimatePagesAsync(string path, CancellationToken ct)
    {
        try
        {
            var count = await PdfInspector.CountPagesAsync(path, ct).ConfigureAwait(false);
            return count > 0 ? count : 1;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return 1;
        }
    }

    static OcrFileResult Failed(InputFileEntry entry, string error) => new()
    {
        RelativePath = entry.RelativePath,
        FullPath = entry.FullPath,
        Success = false,
        Error = error,
    };

    static OcrJobSummary BasicSummary(OcrJobRequest request, TimeSpan duration, string fatalError) => new()
    {
        TotalFiles = 0,
        Duration = duration,
        ProviderKey = request.Provider.Key,
        ComputeOptionTitle = request.ComputeOption.Title,
        PricePerHour = request.ComputeOption.PricePerHour,
        FatalError = fatalError,
    };

    static int CountOccurrences(string text, string needle)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle)) return 0;
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }
}
