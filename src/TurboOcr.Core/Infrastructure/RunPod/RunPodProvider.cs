using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Infrastructure.RunPod;

/// <summary>
/// Adapter ICloudProvider untuk RunPod REST API v2 (Pod).
/// Proxy URL diparameterisasi ke port OCR 8090 (<c>https://&lt;pod-id&gt;-8090.proxy.runpod.net</c>),
/// bukan 5000 seperti orchestrator DTractor.
/// </summary>
public sealed class RunPodProvider : ICloudProvider
{
    const string DefaultBaseUrl = "https://api.runpod.io";
    public const int DefaultProxyPort = 8090;

    static readonly Dictionary<string, string> GpuIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sm120-pro4000"] = "NVIDIA RTX PRO 4000 Blackwell",
        ["sm120-pro4500"] = "NVIDIA RTX PRO 4500 Blackwell",
        ["sm120-5090"] = "NVIDIA GeForce RTX 5090",
        ["sm89-ada5000"] = "NVIDIA RTX 5000 Ada Generation",
        ["sm89-4090"] = "NVIDIA GeForce RTX 4090",
        ["sm89-ada6000"] = "NVIDIA RTX 6000 Ada Generation",
    };

    const string FamilyBlackwell = "Blackwell · sm_120";
    const string FamilyAda = "Ada · sm_89";

    static readonly IReadOnlyList<ComputeOption> Options = new[]
    {
        new ComputeOption
        {
            Key = "sm120-pro4000", Title = "RTX PRO 4000 Blackwell", Subtitle = "24 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 24, PricePerHour = 0.57, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-pro4500", Title = "RTX PRO 4500 Blackwell", Subtitle = "32 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 32, PricePerHour = 0.72, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-5090", Title = "GeForce RTX 5090", Subtitle = "32 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 32, PricePerHour = 1.39, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-ada5000", Title = "RTX 5000 Ada", Subtitle = "32 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 32, PricePerHour = 0.83, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-4090", Title = "GeForce RTX 4090", Subtitle = "24 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 24, PricePerHour = 0.89, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-ada6000", Title = "RTX 6000 Ada", Subtitle = "48 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 48, PricePerHour = 1.09, DefaultConcurrency = 12,
        },
    };

    readonly HttpClient _http;
    readonly string _baseUrl;
    readonly int _proxyPort;

    public RunPodProvider(HttpClient http, string? baseUrl = null, int proxyPort = DefaultProxyPort)
    {
        _http = http;
        _baseUrl = (baseUrl ?? http.BaseAddress?.ToString() ?? DefaultBaseUrl).TrimEnd('/');
        _proxyPort = proxyPort;
    }

    public string Key => "runpod";
    public string DisplayName => "RunPod";
    public bool BillsFromRequestStart => true;
    public IReadOnlyList<ComputeOption> ComputeOptions => Options;

    public async Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get, "/v2/pods", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get, "/v2/catalog/gpus?include=AVAILABILITY&product=POD", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        var byId = new Dictionary<string, (double Price, bool Secure, string Availability)>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("gpus", out var gpus) && gpus.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in gpus.EnumerateArray())
            {
                if (g.ValueKind != JsonValueKind.Object) continue;
                var id = Str(g, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                var secure = g.TryGetProperty("secure", out var sv) && sv.ValueKind == JsonValueKind.True;
                var availability = Str(g, "availability");
                var price = 0.0;
                if (g.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object &&
                    p.TryGetProperty("secure", out var sp) && sp.ValueKind == JsonValueKind.Number)
                    sp.TryGetDouble(out price);
                byId[id] = (price, secure, availability);
            }
        }

        var fetchedAt = DateTimeOffset.UtcNow;
        var quotes = new List<ComputePriceQuote>();
        foreach (var option in Options)
        {
            if (!GpuIds.TryGetValue(option.Key, out var gpuId)) continue;
            if (!byId.TryGetValue(gpuId, out var info)) continue;
            if (info.Price <= 0) continue;
            var availability = (info.Availability ?? "").Trim().ToUpperInvariant();
            if (!info.Secure) availability = "NONE";
            var available = info.Secure && availability != "NONE";
            quotes.Add(new ComputePriceQuote
            {
                ComputeOptionKey = option.Key,
                GpuId = gpuId,
                PricePerHour = info.Price,
                Availability = availability,
                Available = available,
                FetchedAt = fetchedAt,
            });
        }
        return quotes;
    }

    public async Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        if (!GpuIds.TryGetValue(spec.ComputeOptionKey, out var gpuId))
            throw new CloudProviderException(0, $"Pilihan GPU tidak dikenali untuk RunPod: {spec.ComputeOptionKey}");
        if (string.IsNullOrWhiteSpace(spec.Image))
            throw new CloudProviderException(0, "Image TurboOCR belum dipilih.");

        var body = new
        {
            name = spec.Name,
            image = spec.Image.Trim(),
            cloud = "SECURE",
            disk = spec.DiskGb,
            gpu = new
            {
                id = gpuId,
                count = 1,
                minCudaVersion = "13.0",
            },
            ports = new[] { $"{spec.ExposedPort}/http" },
            env = spec.Environment,
        };
        var postAttempted = false;
        var postResponseReceived = false;
        var postMayHaveCreated = false;
        try
        {
            using var req = NewRequest(HttpMethod.Post, "/v2/pods", credential.ApiKey, JsonSerializer.Serialize(body));
            postAttempted = true;
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            postResponseReceived = true;
            if (!resp.IsSuccessStatusCode)
                throw await ErrorAsync(resp, ct).ConfigureAwait(false);
            postMayHaveCreated = true;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            return ParseWorkspace(doc.RootElement);
        }
        catch (Exception ex) when (postAttempted && (postMayHaveCreated || !postResponseReceived))
        {
            // POST mungkin sudah diterima RunPod (response hilang/timeout/cancel/body invalid).
            // Cari pod berdasarkan nama unik lalu hapus agar tidak orphan dan tetap ditagih.
            var cleanupError = await CleanupPodByNameAsync(credential.ApiKey, spec.Name).ConfigureAwait(false);
            if (cleanupError is null)
                throw;

            var message = $"{ex.Message} (pembersihan pod '{spec.Name}' gagal: {cleanupError.Message}; periksa dashboard RunPod)";
            if (ex is OperationCanceledException oce)
                throw new OperationCanceledException(message, oce, oce.CancellationToken);
            throw new CloudProviderException(0, message);
        }
    }

    async Task<Exception?> CleanupPodByNameAsync(string apiKey, string podName)
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var listReq = NewRequest(HttpMethod.Get, "/v2/pods", apiKey);
            using var listResp = await _http.SendAsync(listReq, timeoutCts.Token).ConfigureAwait(false);
            if (!listResp.IsSuccessStatusCode)
                return new CloudProviderException((int)listResp.StatusCode,
                    $"RunPod HTTP {(int)listResp.StatusCode}: gagal mengambil daftar pod untuk pembersihan.");
            var text = await listResp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("pods", out var pods) || pods.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var pod in pods.EnumerateArray())
            {
                if (pod.ValueKind != JsonValueKind.Object) continue;
                if (!string.Equals(Str(pod, "name"), podName, StringComparison.Ordinal)) continue;
                var id = Str(pod, "id");
                if (string.IsNullOrWhiteSpace(id))
                    return new CloudProviderException(0, $"Pod '{podName}' ditemukan tanpa ID sehingga tidak dapat dibersihkan.");
                using var delReq = NewRequest(HttpMethod.Delete, $"/v2/pods/{Uri.EscapeDataString(id)}", apiKey);
                using var delResp = await _http.SendAsync(delReq, timeoutCts.Token).ConfigureAwait(false);
                if (!delResp.IsSuccessStatusCode && delResp.StatusCode != HttpStatusCode.NotFound)
                    return new CloudProviderException((int)delResp.StatusCode,
                        $"RunPod HTTP {(int)delResp.StatusCode}: gagal menghapus pod {id} saat pembersihan.");
                return null;
            }
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public async Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get, $"/v2/pods/{Uri.EscapeDataString(workspaceId)}", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return ParseWorkspace(doc.RootElement);
    }

    public Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
        ActionAsync(credential, workspaceId, "start", ct);

    public Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
        ActionAsync(credential, workspaceId, "stop", ct);

    public async Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Delete, $"/v2/pods/{Uri.EscapeDataString(workspaceId)}", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NotFound)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    // RunPod menagih sejak pod dibuat/di-request (BillsFromRequestStart=true),
    // jadi waktu mulai container tidak dipakai untuk perhitungan biaya.
    public Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
        Task.FromResult<DateTimeOffset?>(null);

    public async Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        var ws = await GetWorkspaceAsync(credential, workspaceId, ct).ConfigureAwait(false);
        if (ws is null) return false;
        return ws.Status is not (WorkspaceStatus.Stopped or WorkspaceStatus.Error or WorkspaceStatus.Terminated);
    }

    public Dictionary<string, string> BuildEnvironment(string boxApiKey) => new()
    {
        ["TURBOOCR_API_KEY"] = boxApiKey,
    };

    public Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential) => new();

    public static WorkspaceStatus MapStatus(string status) =>
        (status ?? "").Trim().ToUpperInvariant() switch
        {
            "RUNNING" => WorkspaceStatus.Running,
            "PROVISIONING" => WorkspaceStatus.Provisioning,
            "STARTING" => WorkspaceStatus.Starting,
            "EXITED" => WorkspaceStatus.Stopped,
            "ERROR" => WorkspaceStatus.Error,
            "TERMINATED" => WorkspaceStatus.Terminated,
            _ => WorkspaceStatus.Unknown,
        };

    async Task ActionAsync(ProviderCredential credential, string workspaceId, string action, CancellationToken ct)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Post,
            $"/v2/pods/{Uri.EscapeDataString(workspaceId)}/action", credential.ApiKey,
            JsonSerializer.Serialize(new { action }));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    CloudWorkspace ParseWorkspace(JsonElement root)
    {
        var id = Str(root, "id");
        var name = Str(root, "name");
        var statusText = Str(root, "status");
        var image = Str(root, "image");
        var gpuId = "";
        if (root.TryGetProperty("gpu", out var gpu) && gpu.ValueKind == JsonValueKind.Object)
            gpuId = Str(gpu, "id");
        var optionKey = GpuIds.FirstOrDefault(kv =>
            string.Equals(kv.Value, gpuId, StringComparison.OrdinalIgnoreCase)).Key ?? "";
        DateTimeOffset? createdAt = null;
        var createdRaw = Str(root, "createdAt");
        if (!string.IsNullOrWhiteSpace(createdRaw) &&
            DateTimeOffset.TryParse(createdRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            createdAt = parsed;

        return new CloudWorkspace
        {
            Id = id,
            Name = name,
            ProviderKey = "runpod",
            Status = MapStatus(statusText),
            ProxyBaseUrl = string.IsNullOrWhiteSpace(id) ? "" : $"https://{id}-{_proxyPort}.proxy.runpod.net",
            Image = image,
            ComputeOptionKey = optionKey,
            CreatedAtUtc = createdAt,
        };
    }

    HttpRequestMessage NewRequest(HttpMethod method, string path, string apiKey, string? jsonBody = null)
    {
        var uri = new Uri(_baseUrl + "/" + path.TrimStart('/'));
        var req = new HttpRequestMessage(method, uri);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
        if (jsonBody != null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return req;
    }

    static void EnsureApiKey(ProviderCredential credential)
    {
        if (credential == null || string.IsNullOrWhiteSpace(credential.ApiKey))
            throw new CloudProviderException(0, "API key RunPod belum diisi.");
    }

    static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static async Task<CloudProviderException> ErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var message = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var title = Str(root, "title");
            var detail = Str(root, "detail");
            var msg = Str(root, "message");
            var combined = string.Join(": ", new[] { title, detail, msg }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (!string.IsNullOrWhiteSpace(combined)) message = combined;
        }
        catch
        {
            // Biarkan body mentah sebagai pesan.
        }
        if (message.Length > 400) message = message[..400];
        return new CloudProviderException((int)resp.StatusCode,
            $"RunPod HTTP {(int)resp.StatusCode}: {message}");
    }
}
