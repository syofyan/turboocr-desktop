using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using TurboOcr.Desktop.Application.Ports;
using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.Infrastructure.RunPod;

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
        ["sm120-5090"] = "NVIDIA GeForce RTX 5090",
        ["sm89-4090"] = "NVIDIA GeForce RTX 4090",
    };

    static readonly IReadOnlyList<ComputeOption> Options = new[]
    {
        new ComputeOption
        {
            Key = "sm120-5090", Title = "GeForce RTX 5090", Subtitle = "32 GB VRAM · RunPod",
            VramGb = 32, PricePerHour = 1.39, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm89-4090", Title = "GeForce RTX 4090", Subtitle = "24 GB VRAM · RunPod",
            VramGb = 24, PricePerHour = 0.89, DefaultConcurrency = 12,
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

    public async Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        if (!GpuIds.TryGetValue(spec.ComputeOptionKey, out var gpuId))
            throw new CloudProviderException(0, $"Opsi compute tidak dikenal untuk RunPod: {spec.ComputeOptionKey}");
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
        using var req = NewRequest(HttpMethod.Post, "/v2/pods", credential.ApiKey, JsonSerializer.Serialize(body));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return ParseWorkspace(doc.RootElement);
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
            throw new CloudProviderException(0, "RunPod API key belum diisi.");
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
