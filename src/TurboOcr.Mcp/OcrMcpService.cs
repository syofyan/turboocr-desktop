using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.Storage;

namespace TurboOcr.Mcp;

public static class McpJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);
}

public sealed class StartOcrArgs
{
    public string InputDirectory { get; init; } = "";
    public string? OutputDirectory { get; init; }
    public string Format { get; init; } = "markdown";
    public int Dpi { get; init; } = 120;
    public int Concurrency { get; init; } = 12;
    public string? Provider { get; init; }
    public string? Gpu { get; init; }
    public string? ImageTag { get; init; }
    public bool IncludeSubfolders { get; init; }
    public bool Confirm { get; init; }
}

public sealed class OcrMcpService
{
    sealed class JobRecord
    {
        public string Id { get; }
        public string InputDirectory { get; }
        public string OutputDirectory { get; }
        public string ProviderKey { get; }
        public string GpuKey { get; }
        public string ImageRef { get; }
        public DateTimeOffset StartedAtUtc { get; }
        public CancellationTokenSource Cts { get; } = new();
        public object Sync { get; } = new();
        public JobProgress? Progress { get; private set; }
        public string Phase { get; private set; } = "Menyiapkan…";
        public OcrJobSummary? Summary { get; private set; }
        public string? FailureMessage { get; private set; }
        public bool CancelledByException { get; private set; }
        public bool CancelRequested { get; private set; }
        public JobLock? Lock { get; set; }
        public Task Task { get; set; } = Task.CompletedTask;

        public JobRecord(string id, string inputDirectory, string outputDirectory, string providerKey, string gpuKey, string imageRef, DateTimeOffset startedAtUtc)
        {
            Id = id;
            InputDirectory = inputDirectory;
            OutputDirectory = outputDirectory;
            ProviderKey = providerKey;
            GpuKey = gpuKey;
            ImageRef = imageRef;
            StartedAtUtc = startedAtUtc;
        }

        public void UpdateProgress(JobProgress progress)
        {
            lock (Sync)
            {
                Progress = progress;
                Phase = progress.Phase;
            }
        }

        public void SetSummary(OcrJobSummary summary)
        {
            lock (Sync)
            {
                Summary = summary;
                Phase = summary.Cancelled
                    ? "Dibatalkan — box telah dihapus secara otomatis."
                    : !string.IsNullOrWhiteSpace(summary.FatalError)
                        ? "Gagal."
                        : "Selesai — box telah dihapus secara otomatis.";
            }
        }

        public void SetFailure(string message)
        {
            lock (Sync)
            {
                FailureMessage = message;
                Phase = "Gagal.";
            }
        }

        public void SetCancelledByException()
        {
            lock (Sync)
            {
                CancelledByException = true;
                Phase = "Dibatalkan.";
            }
        }

        public bool RequestCancel()
        {
            lock (Sync) CancelRequested = true;
            try { Cts.Cancel(); } catch (ObjectDisposedException) { }
            return true;
        }

        public string Status
        {
            get
            {
                lock (Sync)
                {
                    if (Summary is { } s)
                    {
                        if (s.Cancelled) return "cancelled";
                        if (!string.IsNullOrWhiteSpace(s.FatalError)) return "failed";
                        return s.FailedFiles > 0 ? "completed_with_errors" : "succeeded";
                    }
                    if (CancelledByException) return "cancelled";
                    if (!string.IsNullOrWhiteSpace(FailureMessage)) return "failed";
                    return "running";
                }
            }
        }

        public string GetPhase() { lock (Sync) return Phase; }
        public JobProgress? GetProgress() { lock (Sync) return Progress; }
        public OcrJobSummary? GetSummary() { lock (Sync) return Summary; }
        public string? GetFailure() { lock (Sync) return FailureMessage; }
        public bool IsCancelRequested() { lock (Sync) return CancelRequested; }
    }

    sealed class InlineProgress : IProgress<JobProgress>
    {
        readonly Action<JobProgress> _handler;
        public InlineProgress(Action<JobProgress> handler) => _handler = handler;
        public void Report(JobProgress value) => _handler(value);
    }

    readonly ISettingsStore _settingsStore;
    readonly ICloudProvider[] _providers;
    readonly IImageTagService _imageTagService;
    readonly OcrJobService _jobService;
    readonly JobStateStore _stateStore;
    readonly string _lockPath;
    readonly TimeSpan _readyTimeout;
    readonly TimeProvider _timeProvider;
    readonly object _gate = new();
    readonly Dictionary<string, JobRecord> _jobs = new(StringComparer.Ordinal);
    JobRecord? _activeJob;

    public OcrMcpService(
        ISettingsStore settingsStore,
        IEnumerable<ICloudProvider> providers,
        IImageTagService imageTagService,
        OcrJobService jobService,
        string? userDataRoot = null,
        TimeSpan? readyTimeout = null,
        TimeProvider? timeProvider = null)
    {
        _settingsStore = settingsStore;
        _providers = providers.ToArray();
        if (_providers.Length == 0) throw new ArgumentException("Minimal satu provider diperlukan.", nameof(providers));
        _imageTagService = imageTagService;
        _jobService = jobService;
        _lockPath = AppDataPaths.JobLockFilePath(userDataRoot);
        _stateStore = new JobStateStore(AppDataPaths.McpJobStateFilePath(userDataRoot));
        _readyTimeout = readyTimeout ?? TimeSpan.FromMinutes(20);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    AppSettings LoadEffectiveSettings()
    {
        var s = _settingsStore.Load();
        s.ProviderKey = EnvOr("TURBOOCR_PROVIDER", s.ProviderKey);
        s.RunPodApiKey = EnvOr("TURBOOCR_RUNPOD_API_KEY", s.RunPodApiKey);
        s.GpuTwApiKey = EnvOr("TURBOOCR_GPUTW_API_KEY", s.GpuTwApiKey);
        s.SaladApiKey = EnvOr("TURBOOCR_SALAD_API_KEY", s.SaladApiKey);
        s.SaladOrganization = EnvOr("TURBOOCR_SALAD_ORGANIZATION", s.SaladOrganization);
        s.SaladProject = EnvOr("TURBOOCR_SALAD_PROJECT", s.SaladProject);
        s.SaladCountryCodes = EnvOr("TURBOOCR_SALAD_COUNTRY_CODES", s.SaladCountryCodes);
        s.SaladPriority = EnvOr("TURBOOCR_SALAD_PRIORITY", s.SaladPriority);
        return s;
    }

    static string EnvOr(string name, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    static string ValidateInputDirectory(string? inputDirectory)
    {
        if (string.IsNullOrWhiteSpace(inputDirectory))
            throw new McpToolException("invalid_input", "input_directory wajib diisi.");
        string full;
        try { full = Path.GetFullPath(inputDirectory.Trim()); }
        catch (Exception ex) { throw new McpToolException("invalid_input", $"Path input tidak valid: {ex.Message}"); }
        if (!Directory.Exists(full))
            throw new McpToolException("invalid_input", $"Folder input tidak ditemukan: {full}");
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                          root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                          StringComparison.OrdinalIgnoreCase))
            throw new McpToolException("invalid_input", "Folder root filesystem tidak diizinkan sebagai input.");
        return full;
    }

    static string ValidateOutputDirectory(string? outputDirectory, string inputDirectory)
    {
        var raw = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.Combine(inputDirectory, "ocr-output")
            : outputDirectory.Trim();
        string full;
        try { full = Path.GetFullPath(raw); }
        catch (Exception ex) { throw new McpToolException("invalid_input", $"Path output tidak valid: {ex.Message}"); }
        if (File.Exists(full))
            throw new McpToolException("invalid_input", $"Path output adalah file: {full}");
        return full;
    }

    static OutputFormat ParseFormat(string? raw)
    {
        var value = (raw ?? "markdown").Trim().ToLowerInvariant();
        return value switch
        {
            "json" => OutputFormat.Json,
            "markdown" or "md" => OutputFormat.Markdown,
            "both" => OutputFormat.Both,
            _ => throw new McpToolException("invalid_format", "format harus 'json', 'markdown', atau 'both'."),
        };
    }

    static ComputeOption WithPrice(ComputeOption option, double pricePerHour) => new()
    {
        Key = option.Key,
        Title = option.Title,
        Subtitle = option.Subtitle,
        FamilyKey = option.FamilyKey,
        FamilyTitle = option.FamilyTitle,
        VramGb = option.VramGb,
        PricePerHour = pricePerHour,
        DefaultConcurrency = option.DefaultConcurrency,
    };

    ICloudProvider ResolveProvider(AppSettings settings, string? providerKey)
    {
        var key = string.IsNullOrWhiteSpace(providerKey) ? settings.ProviderKey : providerKey.Trim();
        var provider = _providers.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (provider == null)
        {
            var available = string.Join(", ", _providers.Select(p => p.Key));
            throw new McpToolException("invalid_provider", $"Provider tidak dikenal: '{key}'. Pilihan: {available}.");
        }
        return provider;
    }

    static ComputeOption ResolveGpu(ICloudProvider provider, string? gpuKey)
    {
        // Default MCP = preset Standar provider; user bisa menyebut GPU tertentu (atau Cepat) lewat parameter gpu.
        var key = string.IsNullOrWhiteSpace(gpuKey) ? GpuPresets.StandarKey(provider.Key) : gpuKey.Trim();
        var option = provider.ComputeOptions.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (option == null)
        {
            var available = string.Join(", ", provider.ComputeOptions.Select(o => o.Key));
            throw new McpToolException("invalid_gpu", $"GPU '{key}' tidak tersedia di {provider.DisplayName}. Pilihan: {available}.");
        }
        return option;
    }

    static ProviderCredential WithSaladPriority(ProviderCredential credential, string priority) => new()
    {
        ApiKey = credential.ApiKey,
        Organization = credential.Organization,
        Project = credential.Project,
        CountryCodes = credential.CountryCodes,
        Priority = priority,
    };

    static ProviderCredential ApplyPresetPriority(ICloudProvider provider, string? requestedGpu, ProviderCredential credential)
    {
        if (!string.IsNullOrWhiteSpace(requestedGpu)) return credential;
        if (!provider.Key.Equals("salad", StringComparison.OrdinalIgnoreCase)) return credential;
        return WithSaladPriority(credential, GpuPresets.SaladPresetPriority);
    }

    static async Task<ImageTagCatalog> GetTagCatalogAsync(IImageTagService service, CancellationToken ct)
    {
        try
        {
            var catalog = await service.GetTagsAsync(ct).ConfigureAwait(false);
            if (catalog.Tags.Count > 0) return catalog;
        }
        catch
        {
            // fallback di bawah
        }
        return new ImageTagCatalog { Tags = ImageCatalog.FallbackTags, UsedFallback = true };
    }

    static string LatestTagName(ImageTagCatalog catalog) =>
        catalog.Tags.Count > 0 ? catalog.Tags[0].Name : ImageCatalog.FallbackTag;

    static async Task<Dictionary<string, ComputePriceQuote>> TryGetLiveQuotesAsync(
        ICloudProvider provider, ProviderCredential credential, CancellationToken ct, List<string>? warnings = null)
    {
        try
        {
            var quotes = await provider.GetLivePricingAsync(credential, ct).ConfigureAwait(false);
            return quotes
                .Where(q => !string.IsNullOrWhiteSpace(q.ComputeOptionKey))
                .GroupBy(q => q.ComputeOptionKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            warnings?.Add($"Gagal mengambil harga live {provider.DisplayName}: {ex.Message}");
            return new Dictionary<string, ComputePriceQuote>(StringComparer.OrdinalIgnoreCase);
        }
    }

    static object BuildSummaryObject(JobRecord job, OcrJobSummary summary)
    {
        var files = summary.Files.Select(f => new
        {
            relative_path = f.RelativePath,
            success = f.Success,
            pages = f.Pages,
            table_pages = f.TablePages,
            tables = f.Tables,
            error = f.Error,
            warning = f.Warning,
            json_output = RelativeIfInside(job.OutputDirectory, f.JsonOutputPath),
            markdown_output = RelativeIfInside(job.OutputDirectory, f.MarkdownOutputPath),
            duration_seconds = Math.Round(f.Duration.TotalSeconds, 2),
        }).ToList();

        return new
        {
            ok = true,
            job_id = job.Id,
            status = job.Status,
            completed = true,
            cancelled = summary.Cancelled,
            provider_key = summary.ProviderKey,
            gpu_key = job.GpuKey,
            compute_option_title = summary.ComputeOptionTitle,
            price_per_hour_usd = summary.PricePerHour,
            image = job.ImageRef,
            input_directory = job.InputDirectory,
            output_directory = job.OutputDirectory,
            total_files = summary.TotalFiles,
            succeeded_files = summary.SucceededFiles,
            failed_files = summary.FailedFiles,
            total_pages = summary.TotalPages,
            table_pages = summary.TablePages,
            tables = summary.Tables,
            zero_table_files = summary.ZeroTableFiles,
            duration_seconds = Math.Round(summary.Duration.TotalSeconds, 2),
            billing_duration_seconds = Math.Round(summary.BillingDuration.TotalSeconds, 2),
            estimated_cost_usd = Math.Round(summary.EstimatedCostUsd, 6),
            billing_source = summary.BillingSource == BillingSourceKind.Provider ? "provider" : "calculated",
            box_created = summary.BoxCreated,
            startup_attempts = summary.StartupAttempts,
            fatal_error = summary.FatalError,
            cleanup_warning = summary.CleanupWarning,
            warnings = BuildWarnings(summary),
            files,
        };
    }

    static List<string> BuildWarnings(OcrJobSummary summary)
    {
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(summary.CleanupWarning))
            warnings.Add("Penghapusan otomatis: " + summary.CleanupWarning);
        if (summary.Cancelled)
            warnings.Add("Proses dibatalkan; hasil parsial tetap disimpan.");
        foreach (var f in summary.Files)
        {
            if (!f.Success)
                warnings.Add($"Gagal: {f.RelativePath} — {f.Error}");
            else if (f.TablePages == 0)
                warnings.Add($"0 tabel: {f.RelativePath} — dokumen mungkin bukan dokumen bertabel atau OCR gagal mendeteksi tabel.");
        }
        return warnings;
    }

    static object BuildStatusObject(JobRecord job, DateTimeOffset now)
    {
        var progress = job.GetProgress();
        var summary = job.GetSummary();
        var status = job.Status;
        return new
        {
            ok = true,
            job_id = job.Id,
            status,
            phase = job.GetPhase(),
            cancel_requested = job.IsCancelRequested(),
            failure = job.GetFailure(),
            started_at_utc = job.StartedAtUtc,
            elapsed_seconds = summary != null
                ? Math.Round(summary.Duration.TotalSeconds, 2)
                : Math.Round((now - job.StartedAtUtc).TotalSeconds, 2),
            progress = progress == null ? null : new
            {
                completed_files = progress.CompletedFiles,
                total_files = progress.TotalFiles,
                completed_pages = progress.CompletedPages,
                total_pages = progress.TotalPages,
                processed_page_units = progress.ProcessedPageUnits,
                total_page_units = progress.TotalPageUnits,
                requests_completed = progress.RequestsCompleted,
                total_requests = progress.TotalRequests,
                phase = progress.Phase,
                current_file = progress.CurrentFile,
                elapsed_seconds = Math.Round(progress.Elapsed.TotalSeconds, 2),
            },
        };
    }

    static string RelativeIfInside(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var fullRoot = Path.GetFullPath(root);
            var full = Path.GetFullPath(path);
            var rel = Path.GetRelativePath(fullRoot, full);
            if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return path;
            return rel.Replace('\\', '/');
        }
        catch
        {
            return path;
        }
    }

    static string CleanError(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? "Terjadi kesalahan internal." : ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;

    JobRecord FindJob(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId))
            throw new McpToolException("invalid_job_id", "job_id wajib diisi.");
        lock (_gate)
        {
            if (_jobs.TryGetValue(jobId.Trim(), out var job)) return job;
        }
        throw new McpToolException("job_not_found", $"Job tidak ditemukan: {jobId}");
    }

    async Task RunJobAsync(JobRecord job, OcrJobRequest request)
    {
        try
        {
            var summary = await _jobService.RunAsync(request, job.Cts.Token).ConfigureAwait(false);
            job.SetSummary(summary);
        }
        catch (OperationCanceledException)
        {
            job.SetCancelledByException();
        }
        catch (Exception ex)
        {
            job.SetFailure(CleanError(ex));
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeJob, job)) _activeJob = null;
            }
            job.Lock?.Dispose();
            job.Lock = null;
            try { job.Cts.Dispose(); } catch { }
        }
    }

    public static async Task<object> ScanInputAsync(string inputDirectory, bool includeSubfolders, CancellationToken ct = default)
    {
        var input = ValidateInputDirectory(inputDirectory);
        var files = InputFileDiscovery.Discover(input, includeSubfolders);
        var pdfFiles = 0;
        var imageFiles = 0;
        var totalPages = 0;
        var oversized = new List<string>();
        foreach (var entry in files)
        {
            if (entry.IsOversized) oversized.Add(entry.RelativePath);
            if (entry.Kind == InputFileKind.Image)
            {
                imageFiles++;
                totalPages += 1;
            }
            else
            {
                pdfFiles++;
                var pages = await PdfInspector.CountPagesAsync(entry.FullPath, ct).ConfigureAwait(false);
                totalPages += pages > 0 ? pages : 1;
            }
        }
        return new
        {
            ok = true,
            input_directory = input,
            total_files = files.Count,
            pdf_files = pdfFiles,
            image_files = imageFiles,
            total_pages_estimate = totalPages,
            oversized_files = oversized.Count,
            oversized_file_list = oversized,
            note = "Jumlah halaman PDF adalah estimasi heuristik; gambar dihitung 1 halaman. File >50 MB akan gagal saat OCR.",
        };
    }

    public async Task<object> ListProvidersGpusAsync(CancellationToken ct = default)
    {
        var settings = LoadEffectiveSettings();
        var catalog = await GetTagCatalogAsync(_imageTagService, ct).ConfigureAwait(false);
        var providers = new List<object>();
        foreach (var provider in _providers)
        {
            var configured = ProviderCredentialResolver.TryBuild(provider, settings, out var credential, out var credError);
            var quotes = configured
                ? await TryGetLiveQuotesAsync(provider, credential, ct).ConfigureAwait(false)
                : new Dictionary<string, ComputePriceQuote>(StringComparer.OrdinalIgnoreCase);
            var standarKey = GpuPresets.StandarKey(provider.Key);
            var cepatKey = GpuPresets.CepatKey(provider.Key);
            var gpus = provider.ComputeOptions.Select(option =>
            {
                quotes.TryGetValue(option.Key, out var quote);
                var price = quote?.PricePerHour ?? option.PricePerHour;
                var preset = option.Key.Equals(standarKey, StringComparison.OrdinalIgnoreCase) ? "standar"
                    : option.Key.Equals(cepatKey, StringComparison.OrdinalIgnoreCase) ? "cepat" : null;
                return new
                {
                    key = option.Key,
                    title = option.Title,
                    vram_gb = option.VramGb,
                    family_key = option.FamilyKey,
                    preset,
                    price_per_hour_usd = Math.Round(price, 4),
                    price_source = quote != null ? "live" : "estimasi",
                    availability = quote?.Availability,
                    available = quote?.Available ?? true,
                    pipeline_pool_size = option.PipelinePoolSize,
                    selected = provider.Key.Equals(settings.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                               option.Key.Equals(settings.ComputeOptionKey, StringComparison.OrdinalIgnoreCase),
                };
            }).ToList();
            providers.Add(new
            {
                key = provider.Key,
                display_name = provider.DisplayName,
                bills_from_request_start = provider.BillsFromRequestStart,
                credentials_configured = configured,
                credentials_error = configured ? null : credError,
                default_gpu_key = standarKey,
                presets = new { standar = standarKey, cepat = cepatKey },
                gpus,
            });
        }
        return new
        {
            ok = true,
            selected_provider = settings.ProviderKey,
            selected_gpu = settings.ComputeOptionKey,
            latest_image_tag = LatestTagName(catalog),
            image_tag_fallback = catalog.UsedFallback,
            image_tags = catalog.Tags.Select(t => t.Name).ToList(),
            providers,
            note = "Harga live diambil dari provider jika kredensial tersedia; tanpa kredensial memakai estimasi statis.",
        };
    }

    public async Task<object> EstimateCostAsync(
        string inputDirectory, string? providerKey, string? gpuKey, string? format, bool includeSubfolders, CancellationToken ct = default)
    {
        var input = ValidateInputDirectory(inputDirectory);
        var scan = await ScanInputAsync(input, includeSubfolders, ct).ConfigureAwait(false);
        // Ambil field scan lewat serialisasi ulang agar tidak menduplikasi logika hitung.
        using var scanDoc = JsonDocument.Parse(McpJson.Serialize(scan));
        var root = scanDoc.RootElement;
        var totalFiles = root.GetProperty("total_files").GetInt32();
        var pdfFiles = root.GetProperty("pdf_files").GetInt32();
        var imageFiles = root.GetProperty("image_files").GetInt32();
        var totalPages = root.GetProperty("total_pages_estimate").GetInt32();
        var oversized = root.GetProperty("oversized_files").GetInt32();

        var settings = LoadEffectiveSettings();
        var provider = ResolveProvider(settings, providerKey);
        if (!ProviderCredentialResolver.TryBuild(provider, settings, out var credential, out var credError))
            throw new McpToolException("credentials_missing", credError);
        var option = ResolveGpu(provider, gpuKey);
        credential = ApplyPresetPriority(provider, gpuKey, credential);
        var outFormat = ParseFormat(format);
        var warnings = new List<string>();
        var quotes = await TryGetLiveQuotesAsync(provider, credential, ct, warnings).ConfigureAwait(false);
        quotes.TryGetValue(option.Key, out var quote);
        var price = quote?.PricePerHour ?? option.PricePerHour;
        if (quote is { Available: false })
            warnings.Add("GPU terpilih sedang tidak tersedia (stok habis); pilih GPU lain atau cek list_providers_gpus.");

        var requestsPerFile = outFormat == OutputFormat.Both ? 2 : 1;
        return new
        {
            ok = true,
            input_directory = input,
            provider_key = provider.Key,
            provider_name = provider.DisplayName,
            gpu_key = option.Key,
            gpu_title = option.Title,
            vram_gb = option.VramGb,
            price_per_hour_usd = Math.Round(price, 4),
            price_source = quote != null ? "live" : "estimasi",
            availability = quote?.Availability,
            available = quote?.Available ?? true,
            total_files = totalFiles,
            pdf_files = pdfFiles,
            image_files = imageFiles,
            total_pages = totalPages,
            oversized_files = oversized,
            format = OutputFormats.ToSetting(outFormat),
            requests_per_file = requestsPerFile,
            note = "Estimasi biaya aktual = price_per_hour_usd x durasi tertagih. Durasi belum dapat dipastikan sebelum job berjalan; gunakan start_ocr untuk eksekusi.",
            warnings,
        };
    }

    public async Task<object> StartOcrAsync(StartOcrArgs args, CancellationToken ct = default)
    {
        if (!args.Confirm)
            throw new McpToolException("confirmation_required",
                "Jalankan scan_input dan estimate_cost terlebih dahulu, lalu panggil start_ocr dengan confirm=true setelah pengguna menyetujui biaya.");

        var input = ValidateInputDirectory(args.InputDirectory);
        var output = ValidateOutputDirectory(args.OutputDirectory, input);
        var format = ParseFormat(args.Format);
        if (args.Dpi < 50 || args.Dpi > 300)
            throw new McpToolException("invalid_dpi", "dpi harus antara 50 dan 300.");
        if (args.Concurrency < 1 || args.Concurrency > 16)
            throw new McpToolException("invalid_concurrency", "concurrency harus antara 1 dan 16.");

        var settings = LoadEffectiveSettings();
        var provider = ResolveProvider(settings, args.Provider);
        if (!ProviderCredentialResolver.TryBuild(provider, settings, out var credential, out var credError))
            throw new McpToolException("credentials_missing", credError);
        var option = ResolveGpu(provider, args.Gpu);
        credential = ApplyPresetPriority(provider, args.Gpu, credential);

        var warnings = new List<string>();
        var quotes = await TryGetLiveQuotesAsync(provider, credential, ct, warnings).ConfigureAwait(false);
        quotes.TryGetValue(option.Key, out var quote);
        if (quote is { Available: false })
            throw new McpToolException("gpu_unavailable",
                $"GPU {option.Title} ({option.Key}) sedang tidak tersedia di {provider.DisplayName}.");
        var effectivePrice = quote?.PricePerHour ?? option.PricePerHour;

        var catalog = await GetTagCatalogAsync(_imageTagService, ct).ConfigureAwait(false);
        var tagName = string.IsNullOrWhiteSpace(args.ImageTag)
            ? LatestTagName(catalog)
            : args.ImageTag.Trim();
        string imageRef;
        try { imageRef = ImageCatalog.BuildImageRef(tagName); }
        catch (Exception ex) { throw new McpToolException("invalid_image_tag", ex.Message); }

        var jobLock = JobLock.TryAcquire(_lockPath);
        if (jobLock == null)
            throw new McpToolException("job_busy", "Masih ada job OCR yang berjalan (Desktop atau MCP). Tunggu selesai atau batalkan dulu.");

        JobRecord? job = null;
        lock (_gate)
        {
            if (_activeJob != null)
            {
                jobLock.Dispose();
                throw new McpToolException("job_busy", "Masih ada job OCR yang berjalan.");
            }
            var now = _timeProvider.GetUtcNow();
            var jobId = $"job-{now:yyyyMMdd-HHmmss}-{Convert.ToHexString(Guid.NewGuid().ToByteArray(), 0, 3).ToLowerInvariant()}";
            job = new JobRecord(jobId, input, output, provider.Key, option.Key, imageRef, now) { Lock = jobLock };
            _activeJob = job;
            _jobs[job.Id] = job;
            foreach (var old in _jobs.Values
                         .Where(j => !ReferenceEquals(j, job) && !string.Equals(j.Status, "running", StringComparison.Ordinal))
                         .OrderBy(j => j.StartedAtUtc)
                         .Take(Math.Max(0, _jobs.Count - 20)))
                _jobs.Remove(old.Id);
        }

        var effectiveOption = WithPrice(option, effectivePrice);
        var request = new OcrJobRequest
        {
            Provider = provider,
            Credential = credential,
            ComputeOption = effectiveOption,
            ImageRef = imageRef,
            InputDirectory = input,
            OutputDirectory = output,
            IncludeSubfolders = args.IncludeSubfolders,
            Format = format,
            Dpi = args.Dpi,
            Concurrency = args.Concurrency,
            ReadyTimeout = _readyTimeout,
            PollInterval = TimeSpan.FromSeconds(2),
            Progress = new InlineProgress(job.UpdateProgress),
            OnWorkspaceAllocated = workspaceId => _stateStore.Save(new JobStateRecord
            {
                JobId = job.Id,
                ProviderKey = provider.Key,
                WorkspaceId = workspaceId,
                UpdatedAtUtc = _timeProvider.GetUtcNow(),
            }),
            OnWorkspaceReleased = () => _stateStore.Clear(),
        };

        job.Task = RunJobAsync(job, request);
        return new
        {
            ok = true,
            job_id = job.Id,
            status = "running",
            input_directory = input,
            output_directory = output,
            provider_key = provider.Key,
            gpu_key = option.Key,
            gpu_title = option.Title,
            price_per_hour_usd = Math.Round(effectivePrice, 4),
            image = imageRef,
            format = OutputFormats.ToSetting(format),
            dpi = args.Dpi,
            concurrency = args.Concurrency,
            warnings,
            next = "Poll get_job_status(job_id) sampai status selesai, lalu panggil get_job_summary(job_id) dan list_results/read_result.",
        };
    }

    public Task<object> GetJobStatusAsync(string jobId, CancellationToken ct = default) =>
        Task.FromResult(BuildStatusObject(FindJob(jobId), _timeProvider.GetUtcNow()));

    public Task<object> GetJobSummaryAsync(string jobId, CancellationToken ct = default)
    {
        var job = FindJob(jobId);
        var summary = job.GetSummary();
        if (summary == null)
        {
            var status = BuildStatusObject(job, _timeProvider.GetUtcNow());
            using var doc = JsonDocument.Parse(McpJson.Serialize(status));
            var root = doc.RootElement;
            var running = new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["job_id"] = job.Id,
                ["status"] = job.Status,
                ["completed"] = false,
                ["phase"] = job.GetPhase(),
                ["failure"] = job.GetFailure(),
                ["message"] = "Job belum selesai. Gunakan get_job_status untuk memantau progres.",
                ["progress"] = root.TryGetProperty("progress", out var progress) && progress.ValueKind != JsonValueKind.Null
                    ? progress.Clone()
                    : null,
            };
            return Task.FromResult<object>(running);
        }
        return Task.FromResult(BuildSummaryObject(job, summary));
    }

    public async Task<object> CancelJobAsync(string jobId, CancellationToken ct = default)
    {
        var job = FindJob(jobId);
        if (job.GetSummary() != null || job.Status is "cancelled" or "failed")
            return BuildStatusObject(job, _timeProvider.GetUtcNow());

        job.RequestCancel();
        var completed = false;
        try
        {
            await job.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false);
            completed = true;
        }
        catch (TimeoutException)
        {
            completed = false;
        }
        catch
        {
            completed = true;
        }
        var status = BuildStatusObject(job, _timeProvider.GetUtcNow());
        using var doc = JsonDocument.Parse(McpJson.Serialize(status));
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(doc.RootElement.GetRawText());
        dict ??= new Dictionary<string, object?>();
        dict["cancellation_requested"] = true;
        dict["cleanup_completed"] = completed;
        return dict;
    }

    public Task<object> ListResultsAsync(string jobId, CancellationToken ct = default)
    {
        var job = FindJob(jobId);
        var summary = job.GetSummary();
        if (summary == null)
            throw new McpToolException("job_not_completed", "Job belum selesai; hasil belum tersedia.");
        var files = summary.Files.Select(f => new
        {
            relative_path = f.RelativePath,
            success = f.Success,
            pages = f.Pages,
            table_pages = f.TablePages,
            error = f.Error,
            warning = f.Warning,
            json_output = RelativeIfInside(job.OutputDirectory, f.JsonOutputPath),
            markdown_output = RelativeIfInside(job.OutputDirectory, f.MarkdownOutputPath),
        }).ToList();
        return Task.FromResult<object>(new
        {
            ok = true,
            job_id = job.Id,
            output_directory = job.OutputDirectory,
            total_files = summary.TotalFiles,
            succeeded_files = summary.SucceededFiles,
            failed_files = summary.FailedFiles,
            files,
        });
    }

    public async Task<object> ReadResultAsync(
        string jobId, string relativePath, int offsetChars = 0, int maxChars = 20000, CancellationToken ct = default)
    {
        var job = FindJob(jobId);
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new McpToolException("invalid_path", "relative_path wajib diisi.");
        if (Path.IsPathRooted(relativePath))
            throw new McpToolException("invalid_path", "relative_path harus relatif terhadap folder output job.");
        var root = Path.GetFullPath(job.OutputDirectory);
        string full;
        try { full = Path.GetFullPath(Path.Combine(root, relativePath.Trim())); }
        catch (Exception ex) { throw new McpToolException("invalid_path", $"Path tidak valid: {ex.Message}"); }
        var rel = Path.GetRelativePath(root, full);
        if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
            throw new McpToolException("invalid_path", "Path berada di luar folder output job.");
        if (!File.Exists(full))
            throw new McpToolException("result_not_found", $"File hasil tidak ditemukan: {relativePath}");
        var ext = Path.GetExtension(full);
        if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new McpToolException("invalid_path", "Hanya file .md atau .json hasil OCR yang dapat dibaca.");

        if (offsetChars < 0) offsetChars = 0;
        if (maxChars <= 0) maxChars = 20000;
        if (maxChars > 200000) maxChars = 200000;
        var text = await File.ReadAllTextAsync(full, ct).ConfigureAwait(false);
        var start = Math.Min(offsetChars, text.Length);
        var length = Math.Min(maxChars, text.Length - start);
        var content = text.Substring(start, length);
        return new
        {
            ok = true,
            job_id = job.Id,
            relative_path = relativePath.Replace('\\', '/'),
            total_chars = text.Length,
            offset_chars = start,
            returned_chars = length,
            truncated = start + length < text.Length,
            content,
        };
    }

    /// <summary>Bersihkan box orphan dari job MCP sebelumnya yang prosesnya mati mendadak (best-effort).</summary>
    public async Task<string?> CleanupOrphanAsync(CancellationToken ct = default)
    {
        var state = _stateStore.Load();
        if (state == null || string.IsNullOrWhiteSpace(state.WorkspaceId)) return null;
        using var jobLock = JobLock.TryAcquire(_lockPath);
        if (jobLock == null)
            return "Orphan cleanup dilewati: masih ada job OCR aktif.";
        state = _stateStore.Load();
        if (state == null || string.IsNullOrWhiteSpace(state.WorkspaceId)) return null;

        var provider = _providers.FirstOrDefault(p => p.Key.Equals(state.ProviderKey, StringComparison.OrdinalIgnoreCase));
        if (provider == null)
            return $"Box lama {state.WorkspaceId} (provider '{state.ProviderKey}') tidak dapat dibersihkan otomatis: provider tidak dikenal.";
        var settings = LoadEffectiveSettings();
        if (!ProviderCredentialResolver.TryBuild(provider, settings, out var credential, out var credError))
            return $"Box lama {state.WorkspaceId} ({provider.Key}) belum dapat dibersihkan otomatis: {credError}";
        try
        {
            await provider.TerminateWorkspaceAsync(credential, state.WorkspaceId, ct).ConfigureAwait(false);
            _stateStore.Clear();
            return null;
        }
        catch (Exception ex)
        {
            return $"Gagal membersihkan box lama {state.WorkspaceId} ({provider.Key}): {CleanError(ex)}";
        }
    }
}
