using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Infrastructure.Salad;

/// <summary>
/// Adapter ICloudProvider untuk SaladCloud Container Groups API.
/// Workspace = container group yang dibuat stopped lalu di-start; auto-stop = DELETE group.
/// Container Gateway auth dimatikan (auth=false) karena image TurboOCR punya API key sendiri.
/// </summary>
public sealed class SaladCloudProvider : ICloudProvider
{
    const string DefaultBaseUrl = "https://api.salad.com/api/public";
    const string DefaultPriority = "medium";

    static readonly Dictionary<string, string> GpuClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sm120-5060ti"] = "RTX 5060 Ti (16 GB)",
        ["sm120-5070ti"] = "RTX 5070 Ti (16 GB)",
        ["sm120-5080"] = "RTX 5080 (16 GB)",
        ["sm120-5090"] = "RTX 5090 (32 GB)",
        ["sm89-4060ti"] = "RTX 4060 Ti (16 GB)",
        ["sm89-4070ti-super"] = "RTX 4070 Ti Super (16 GB)",
        ["sm89-4080"] = "RTX 4080 (16 GB)",
        ["sm89-4090"] = "RTX 4090 (24 GB)",
    };

    const string FamilyBlackwell = "Blackwell";
    const string FamilyAda = "Ada";

    static readonly IReadOnlyList<ComputeOption> Options = new[]
    {
        new ComputeOption
        {
            Key = "sm120-5060ti", Title = "RTX 5060 Ti", Subtitle = "16 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 16, PricePerHour = 0.10, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-5070ti", Title = "RTX 5070 Ti", Subtitle = "16 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 16, PricePerHour = 0.16, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-5080", Title = "RTX 5080", Subtitle = "16 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 16, PricePerHour = 0.21, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-5090", Title = "RTX 5090", Subtitle = "32 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 32, PricePerHour = 0.37, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-4060ti", Title = "RTX 4060 Ti", Subtitle = "16 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 16, PricePerHour = 0.10, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-4070ti-super", Title = "RTX 4070 Ti Super", Subtitle = "16 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 16, PricePerHour = 0.14, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-4080", Title = "RTX 4080", Subtitle = "16 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 16, PricePerHour = 0.16, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-4090", Title = "RTX 4090", Subtitle = "24 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 24, PricePerHour = 0.25, DefaultConcurrency = 12,
        },
    };

    sealed record GpuClassInfo(string Id, string Name, Dictionary<string, double> Prices);

    sealed class CatalogEntry
    {
        public Dictionary<string, GpuClassInfo> ById { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, GpuClassInfo> ByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    readonly HttpClient _http;
    readonly string _baseUrl;
    readonly Func<TimeSpan, CancellationToken, Task> _delay;
    readonly ConcurrentDictionary<string, CatalogEntry> _catalogCache = new(StringComparer.OrdinalIgnoreCase);

    public SaladCloudProvider(HttpClient http, string? baseUrl = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _baseUrl = (baseUrl ?? http.BaseAddress?.ToString() ?? DefaultBaseUrl).TrimEnd('/');
        _delay = delay ?? Task.Delay;
    }

    public string Key => "salad";
    public string DisplayName => "SaladCloud";
    public bool BillsFromRequestStart => false;
    public IReadOnlyList<ComputeOption> ComputeOptions => Options;

    public async Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Get, ProjectPath(credential, "/containers?pageSize=1"), credential);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        var catalog = await GetCatalogAsync(credential, forceRefresh: true, ct).ConfigureAwait(false);
        var countries = NormalizeCountries(credential.CountryCodes);
        var priority = NormalizePriority(credential.Priority);
        var fetchedAt = DateTimeOffset.UtcNow;

        var tasks = Options
            .Where(o => GpuClassNames.ContainsKey(o.Key))
            .Select(async option =>
            {
                var className = GpuClassNames[option.Key];
                if (!catalog.ByName.TryGetValue(className, out var info))
                    return null;

                var price = info.Prices.TryGetValue(priority, out var p) ? p : option.PricePerHour;
                var body = new Dictionary<string, object?> { ["gpu_classes"] = new[] { info.Id } };
                if (countries.Count > 0) body["country_codes"] = countries;

                using var req = NewRequest(HttpMethod.Post,
                    OrgPath(credential, "/availability/sce-gpu-availability"), credential,
                    JsonSerializer.Serialize(body));
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw await ErrorAsync(resp, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(text);
                var count = 0;
                if (doc.RootElement.TryGetProperty(AvailabilityField(priority), out var countEl) &&
                    countEl.ValueKind == JsonValueKind.Number)
                    countEl.TryGetInt32(out count);

                var availability = count >= 20 ? "HIGH" : count >= 10 ? "MEDIUM" : count >= 1 ? "LOW" : "NONE";
                return new ComputePriceQuote
                {
                    ComputeOptionKey = option.Key,
                    GpuId = info.Id,
                    PricePerHour = price,
                    Availability = availability,
                    Available = count > 0,
                    FetchedAt = fetchedAt,
                };
            })
            .ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(q => q != null).Select(q => q!).ToList();
    }

    public async Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        if (!GpuClassNames.TryGetValue(spec.ComputeOptionKey, out var className))
            throw new CloudProviderException(0, $"Pilihan GPU tidak dikenali untuk SaladCloud: {spec.ComputeOptionKey}");
        var option = Options.FirstOrDefault(o => string.Equals(o.Key, spec.ComputeOptionKey, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(spec.Image))
            throw new CloudProviderException(0, "Image TurboOCR belum dipilih.");
        var image = spec.Image.Trim();

        var catalog = await GetCatalogAsync(credential, forceRefresh: false, ct).ConfigureAwait(false);
        if (!catalog.ByName.TryGetValue(className, out var classInfo))
        {
            catalog = await GetCatalogAsync(credential, forceRefresh: true, ct).ConfigureAwait(false);
            if (!catalog.ByName.TryGetValue(className, out classInfo))
                throw new CloudProviderException(0, $"Kelas GPU SaladCloud tidak ditemukan di katalog: {className}");
        }

        var countries = NormalizeCountries(credential.CountryCodes);
        var priority = NormalizePriority(credential.Priority);
        var body = new Dictionary<string, object?>
        {
            ["name"] = spec.Name,
            ["display_name"] = spec.Name,
            ["autostart_policy"] = false,
            ["replicas"] = 1,
            // Jangan restart-loop saat startup gagal: box berhenti, tidak membakar biaya diam-diam.
            ["restart_policy"] = "never",
            ["container"] = new Dictionary<string, object?>
            {
                ["image"] = image,
                ["image_caching"] = true,
                ["priority"] = priority,
                ["environment_variables"] = spec.Environment,
                ["resources"] = new Dictionary<string, object?>
                {
                    ["cpu"] = 8,
                    ["memory"] = 16384,
                    ["shm_size"] = 8192,
                    ["storage_amount"] = (long)Math.Max(1, spec.DiskGb) * 1024L * 1024L * 1024L,
                    ["gpu_classes"] = new[] { classInfo.Id },
                },
            },
            ["networking"] = new Dictionary<string, object?>
            {
                // Auth gateway mati: klien mengirim Authorization: Bearer <TURBOOCR_API_KEY> ke image.
                ["auth"] = false,
                ["port"] = spec.ExposedPort,
                ["protocol"] = "http",
                ["load_balancer"] = "round_robin",
                ["client_request_timeout"] = 100000,
                ["server_response_timeout"] = 100000,
                ["single_connection_limit"] = false,
            },
            ["readiness_probe"] = Probe("/health/live", spec.ExposedPort, initialDelay: 5, period: 5, failureThreshold: 3, timeout: 5),
            ["startup_probe"] = Probe("/health/ready", spec.ExposedPort, initialDelay: 30, period: 5, failureThreshold: 20, timeout: 10),
        };
        if (countries.Count > 0) body["country_codes"] = countries;

        var actualName = spec.Name;
        var postAttempted = false;
        var postResponseReceived = false;
        var created = false;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                body["name"] = actualName;
                body["display_name"] = actualName;
                using var postReq = NewRequest(HttpMethod.Post, ProjectPath(credential, "/containers"), credential,
                    JsonSerializer.Serialize(body));
                postAttempted = true;
                postResponseReceived = false;
                using var resp = await _http.SendAsync(postReq, ct).ConfigureAwait(false);
                postResponseReceived = true;
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    if (IsNameConflict(resp.StatusCode, text) && attempt < 4)
                    {
                        actualName = AlternateWorkspaceName(spec.Name, attempt + 1);
                        continue;
                    }
                    throw ErrorFromBody(resp.StatusCode, text);
                }
                created = true;
                CloudWorkspace workspace;
                using (var doc = JsonDocument.Parse(text))
                    workspace = ParseWorkspace(doc.RootElement, option?.Key ?? spec.ComputeOptionKey);

                var settleStatus = await WaitSettledAsync(credential, actualName, ct).ConfigureAwait(false);
                if (settleStatus == WorkspaceStatus.Stopped)
                {
                    using var startReq = NewRequest(HttpMethod.Post,
                        ProjectPath(credential, $"/containers/{Uri.EscapeDataString(actualName)}/start"),
                        credential, "{}");
                    using var startResp = await _http.SendAsync(startReq, ct).ConfigureAwait(false);
                    if (!startResp.IsSuccessStatusCode)
                        throw await ErrorAsync(startResp, ct).ConfigureAwait(false);
                }
                else if (settleStatus != WorkspaceStatus.Running)
                {
                    throw new CloudProviderException(0,
                        $"Container group {actualName} tidak siap untuk dijalankan (status {settleStatus}).");
                }

                if (string.IsNullOrEmpty(workspace.ProxyBaseUrl))
                {
                    var refreshed = await GetWorkspaceAsync(credential, actualName, ct).ConfigureAwait(false);
                    if (refreshed != null && !string.IsNullOrEmpty(refreshed.ProxyBaseUrl))
                        workspace = CopyWorkspace(workspace, refreshed.ProxyBaseUrl, null);
                }

                return CopyWorkspace(workspace, null, WorkspaceStatus.Running);
            }
        }
        catch
        {
            if (created || (postAttempted && !postResponseReceived))
            {
                try { await TerminateWorkspaceAsync(credential, actualName, CancellationToken.None).ConfigureAwait(false); }
                catch { /* best effort cleanup */ }
            }
            throw;
        }
    }

    public async Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Get,
            ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}"), credential);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return ParseWorkspace(doc.RootElement, "");
    }

    public async Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Get,
            ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}/instances"), credential);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("instances", out var instances) || instances.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var inst in instances.EnumerateArray())
        {
            if (inst.ValueKind != JsonValueKind.Object) continue;
            var state = Str(inst, "state").Trim().ToLowerInvariant();
            // API tidak punya state "starting" terpisah: instance "running" dengan
            // started=false berarti Starting — saat itulah billing SaladCloud mulai.
            if (state is not ("running" or "starting")) continue;
            var raw = Str(inst, "update_time");
            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                return parsed;
        }
        return null;
    }

    public async Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Get,
            ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}/instances"), credential);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return false;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("instances", out var instances) || instances.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var inst in instances.EnumerateArray())
        {
            if (inst.ValueKind != JsonValueKind.Object) continue;
            var state = Str(inst, "state").Trim().ToLowerInvariant();
            if (state is "allocating" or "downloading" or "creating" or "running" or "starting")
                return true;
        }
        return false;
    }

    public async Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Post,
            ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}/start"), credential, "{}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Post,
            ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}/stop"), credential, "{}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureCredential(credential);
        using var req = NewRequest(HttpMethod.Delete,
            ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}"), credential);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NotFound)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public Dictionary<string, string> BuildEnvironment(string boxApiKey) => new()
    {
        ["TURBOOCR_API_KEY"] = boxApiKey,
    };

    public Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential) => new();

    async Task<WorkspaceStatus> WaitSettledAsync(ProviderCredential credential, string workspaceId, CancellationToken ct)
    {
        const int maxAttempts = 600; // 10 menit: preparing image bisa lama
        var path = ProjectPath(credential, $"/containers/{Uri.EscapeDataString(workspaceId)}");
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            using var req = NewRequest(HttpMethod.Get, path, credential);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw await ErrorAsync(resp, ct).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            var raw = "";
            if (doc.RootElement.TryGetProperty("current_state", out var st) && st.ValueKind == JsonValueKind.Object)
                raw = Str(st, "status");
            if (!string.Equals(raw, "pending", StringComparison.OrdinalIgnoreCase))
                return MapStatus(raw);
            if (attempt < maxAttempts - 1)
                await _delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
        throw new CloudProviderException(0, $"Container group {workspaceId} masih berstatus pending setelah 10 menit.");
    }

    async Task<CatalogEntry> GetCatalogAsync(ProviderCredential credential, bool forceRefresh, CancellationToken ct)
    {
        var org = NormalizeOrg(credential);
        if (!forceRefresh && _catalogCache.TryGetValue(org, out var cached))
            return cached;

        using var req = NewRequest(HttpMethod.Get, OrgPath(credential, "/gpu-classes"), credential);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var entry = new CatalogEntry();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in items.EnumerateArray())
            {
                if (it.ValueKind != JsonValueKind.Object) continue;
                var id = Str(it, "id");
                var name = Str(it, "name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
                var prices = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (it.TryGetProperty("prices", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var pe in arr.EnumerateArray())
                    {
                        if (pe.ValueKind != JsonValueKind.Object) continue;
                        var pr = Str(pe, "priority");
                        var raw = Str(pe, "price");
                        if (!string.IsNullOrWhiteSpace(pr) &&
                            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                            prices[pr] = value;
                    }
                }
                var info = new GpuClassInfo(id, name, prices);
                entry.ById[id] = info;
                entry.ByName[name] = info;
            }
        }
        _catalogCache[org] = entry;
        return entry;
    }

    static bool IsNameConflict(HttpStatusCode status, string body) =>
        status == HttpStatusCode.Conflict ||
        (status == HttpStatusCode.BadRequest &&
         body.Contains("name_conflict", StringComparison.OrdinalIgnoreCase));

    static string AlternateWorkspaceName(string baseName, int attempt)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var candidate = attempt <= 1 ? $"{baseName}-{stamp}" : $"{baseName}-{stamp}-{attempt}";
        return candidate.Length <= 63 ? candidate : candidate[..63].TrimEnd('-');
    }

    static Dictionary<string, object?> Probe(string path, int port, int initialDelay, int period, int failureThreshold, int timeout) => new()
    {
        ["http"] = new Dictionary<string, object?>
        {
            ["headers"] = Array.Empty<object>(),
            ["path"] = path,
            ["port"] = port,
            ["scheme"] = "http",
        },
        ["failure_threshold"] = failureThreshold,
        ["initial_delay_seconds"] = initialDelay,
        ["protocol"] = "HTTP/1.X",
        ["period_seconds"] = period,
        ["success_threshold"] = 1,
        ["timeout_seconds"] = timeout,
    };

    static CloudWorkspace ParseWorkspace(JsonElement root, string optionKeyHint)
    {
        var name = Str(root, "name");
        var display = Str(root, "display_name");
        var status = WorkspaceStatus.Unknown;
        if (root.TryGetProperty("current_state", out var state) && state.ValueKind == JsonValueKind.Object)
            status = MapStatus(Str(state, "status"));
        var dns = "";
        if (root.TryGetProperty("networking", out var net) && net.ValueKind == JsonValueKind.Object)
            dns = Str(net, "dns");
        var image = "";
        if (root.TryGetProperty("container", out var container) && container.ValueKind == JsonValueKind.Object)
            image = Str(container, "image");
        return new CloudWorkspace
        {
            Id = name,
            Name = string.IsNullOrWhiteSpace(display) ? name : display,
            ProviderKey = "salad",
            Status = status,
            ProxyBaseUrl = string.IsNullOrWhiteSpace(dns) ? "" : $"https://{dns}",
            Image = image,
            ComputeOptionKey = optionKeyHint,
            RestartPolicy = Str(root, "restart_policy"),
        };
    }

    static CloudWorkspace CopyWorkspace(CloudWorkspace ws, string? proxyBaseUrl, WorkspaceStatus? status) => new()
    {
        Id = ws.Id,
        Name = ws.Name,
        ProviderKey = ws.ProviderKey,
        Status = status ?? ws.Status,
        ProxyBaseUrl = proxyBaseUrl ?? ws.ProxyBaseUrl,
        Image = ws.Image,
        ComputeOptionKey = ws.ComputeOptionKey,
        RestartPolicy = ws.RestartPolicy,
        CreatedAtUtc = ws.CreatedAtUtc,
    };

    static WorkspaceStatus MapStatus(string status) =>
        (status ?? "").Trim().ToLowerInvariant() switch
        {
            "pending" => WorkspaceStatus.Preparing,
            "deploying" => WorkspaceStatus.Starting,
            "running" => WorkspaceStatus.Running,
            "stopped" => WorkspaceStatus.Stopped,
            "succeeded" => WorkspaceStatus.Stopped,
            "failed" => WorkspaceStatus.Error,
            _ => WorkspaceStatus.Unknown,
        };

    static string NormalizeOrg(ProviderCredential c) => (c.Organization ?? "").Trim().ToLowerInvariant();

    static string NormalizeProject(ProviderCredential c)
    {
        var p = (c.Project ?? "").Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(p) ? "default" : p;
    }

    static List<string> NormalizeCountries(IReadOnlyList<string>? codes) =>
        (codes ?? Array.Empty<string>())
            .Select(c => (c ?? "").Trim().ToLowerInvariant())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    static string NormalizePriority(string? priority)
    {
        var p = (priority ?? "").Trim().ToLowerInvariant();
        return p is "high" or "medium" or "low" or "batch" ? p : DefaultPriority;
    }

    static string AvailabilityField(string priority) => priority switch
    {
        "high" => "available_gpu_high",
        "medium" => "available_gpu_medium",
        "low" => "available_gpu_low",
        _ => "available_gpu_batch",
    };

    static void EnsureCredential(ProviderCredential credential)
    {
        if (credential == null || string.IsNullOrWhiteSpace(credential.ApiKey))
            throw new CloudProviderException(0, "API key SaladCloud belum diisi.");
        if (string.IsNullOrWhiteSpace(credential.Organization))
            throw new CloudProviderException(0, "Organisasi SaladCloud belum diisi.");
        if (string.IsNullOrWhiteSpace(credential.Project))
            throw new CloudProviderException(0, "Proyek SaladCloud belum diisi.");
    }

    static string OrgPath(ProviderCredential credential, string suffix) =>
        $"/organizations/{Uri.EscapeDataString(NormalizeOrg(credential))}{suffix}";

    static string ProjectPath(ProviderCredential credential, string suffix) =>
        $"/organizations/{Uri.EscapeDataString(NormalizeOrg(credential))}/projects/{Uri.EscapeDataString(NormalizeProject(credential))}{suffix}";

    HttpRequestMessage NewRequest(HttpMethod method, string path, ProviderCredential credential,
        string? jsonBody = null, string contentType = "application/json")
    {
        var uri = new Uri(_baseUrl + "/" + path.TrimStart('/'));
        var req = new HttpRequestMessage(method, uri);
        req.Headers.TryAddWithoutValidation("Salad-Api-Key", credential.ApiKey);
        if (jsonBody != null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, contentType);
        return req;
    }

    static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static async Task<CloudProviderException> ErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ErrorFromBody(resp.StatusCode, body);
    }

    static CloudProviderException ErrorFromBody(HttpStatusCode status, string body)
    {
        var message = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var parts = new List<string>();
            foreach (var key in new[] { "title", "detail", "message" })
            {
                var val = Str(root, key);
                if (!string.IsNullOrWhiteSpace(val)) parts.Add(val);
            }
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in errors.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var e in prop.Value.EnumerateArray())
                        {
                            if (e.ValueKind == JsonValueKind.String) parts.Add(e.GetString() ?? "");
                            else parts.Add(e.GetRawText());
                        }
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        parts.Add(prop.Value.GetString() ?? "");
                    }
                }
            }
            var type = Str(root, "type");
            if (!string.IsNullOrWhiteSpace(type) && !type.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                parts.Add(type);
            var combined = string.Join(": ", parts.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
            if (!string.IsNullOrWhiteSpace(combined)) message = combined;
        }
        catch
        {
            // Biarkan body mentah sebagai pesan.
        }
        if (message.Length > 400) message = message[..400];
        return new CloudProviderException((int)status,
            $"SaladCloud HTTP {(int)status}: {message}");
    }
}
