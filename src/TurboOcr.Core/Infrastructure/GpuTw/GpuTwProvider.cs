using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Infrastructure.GpuTw;

/// <summary>
/// Adapter ICloudProvider untuk GPUtw REST API (https://gputw.ai/api).
/// Workspace = instance custom image yang langsung deploy (mirip RunPod), lalu port HTTP
/// dipublikasikan setelah instance RUNNING dan instance dihapus lewat POST /instances/delete.
/// </summary>
public sealed class GpuTwProvider : ICloudProvider
{
    const string DefaultBaseUrl = "https://gputw.ai/api";
    const int DefaultBandwidthMbps = 100;
    const int DefaultShmGb = 8;

    const string FamilyBlackwell = "Blackwell · sm_120";
    const string FamilyAda = "Ada · sm_89";

    static readonly Dictionary<string, string> CatalogNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sm89-4090"] = "RTX 4090 24GB",
        ["sm120-5090"] = "RTX 5090 32GB",
        ["sm120-pro6000"] = "RTX PRO 6000 96GB · Workstation",
    };

    static readonly IReadOnlyList<ComputeOption> Options = new[]
    {
        new ComputeOption
        {
            Key = "sm89-4090", Title = "RTX 4090", Subtitle = "24 GB VRAM",
            FamilyKey = "sm_89", FamilyTitle = FamilyAda,
            VramGb = 24, PricePerHour = 0.70, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-5090", Title = "RTX 5090", Subtitle = "32 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 32, PricePerHour = 0.875, DefaultConcurrency = 12,
        },
        new ComputeOption
        {
            Key = "sm120-pro6000", Title = "RTX PRO 6000", Subtitle = "96 GB VRAM",
            FamilyKey = "sm_120", FamilyTitle = FamilyBlackwell,
            VramGb = 96, PricePerHour = 2.52, DefaultConcurrency = 12,
        },
    };

    sealed record NodeCandidate(string NodeId, int CpuCores, int DiskGb, int RamGb, double? HourlyRate, string CudaVersion);

    readonly HttpClient _http;
    readonly string _baseUrl;
    readonly int _proxyPort;
    readonly ConcurrentDictionary<string, byte> _publicPortsEnsured = new(StringComparer.OrdinalIgnoreCase);

    public GpuTwProvider(HttpClient http, string? baseUrl = null, int proxyPort = 8090)
    {
        _http = http;
        _baseUrl = (baseUrl ?? http.BaseAddress?.ToString() ?? DefaultBaseUrl).TrimEnd('/');
        _proxyPort = proxyPort;
    }

    public string Key => "gputw";
    public string DisplayName => "GPUtw";
    // Compute GPUtw dimeter selama RUNNING; billing run aktual diambil dari /instances/{id}/runs.
    public bool BillsFromRequestStart => false;
    public IReadOnlyList<ComputeOption> ComputeOptions => Options;

    public async Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get, "/instances", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        var catalog = await GetCatalogModelsAsync(credential, ct).ConfigureAwait(false);
        var fetchedAt = DateTimeOffset.UtcNow;

        var tasks = Options.Select(async option =>
        {
            if (!CatalogNames.TryGetValue(option.Key, out var catalogName)) return null;
            var model = FindCatalogModel(catalog, catalogName);
            if (model is null) return null;
            var catalogEl = model.Value;
            var catalogId = Str(catalogEl, "id");
            if (string.IsNullOrWhiteSpace(catalogId)) return null;

            var fallbackPrice = Double(catalogEl, "liveRentablePrice")
                                ?? Double(catalogEl, "publicPriceMin")
                                ?? option.PricePerHour;
            var nodes = await GetNodesAsync(credential, catalogId, ct).ConfigureAwait(false);
            double? bestPrice = null;
            var slots = 0;
            foreach (var node in nodes)
            {
                var available = Int(node, "availableGpus");
                if (available <= 0) continue;
                var singleOffers = GetOffers(node)
                    .Where(o => Int(o, "gpuCount") == 1)
                    .ToList();
                if (singleOffers.Count > 0)
                {
                    foreach (var offer in singleOffers)
                    {
                        var rate = Double(offer, "hourlyRate");
                        if (rate is > 0) bestPrice = MinPrice(bestPrice, rate.Value);
                    }
                    slots += Math.Max(1, available);
                }
                else if (Int(node, "totalGpus") == 1)
                {
                    var rate = Double(node, "hourlyRate");
                    if (rate is > 0) bestPrice = MinPrice(bestPrice, rate.Value);
                    slots += Math.Max(1, available);
                }
            }

            var availableNow = slots > 0 && bestPrice is > 0;
            var availability = !availableNow ? "NONE"
                : slots >= 10 ? "HIGH"
                : slots >= 3 ? "MEDIUM"
                : "LOW";
            return new ComputePriceQuote
            {
                ComputeOptionKey = option.Key,
                GpuId = catalogId,
                PricePerHour = availableNow ? bestPrice!.Value : fallbackPrice,
                Availability = availability,
                Available = availableNow,
                FetchedAt = fetchedAt,
            };
        }).ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(q => q != null).Select(q => q!).ToList();
    }

    public async Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        var image = (spec.Image ?? "").Trim();
        if (string.IsNullOrWhiteSpace(image))
            throw new CloudProviderException(0, "Image TurboOCR belum dipilih.");
        if (!HasExplicitNonLatestTag(image))
            throw new CloudProviderException(0, "GPUtw memerlukan tag image eksplisit non-latest (mis. v1.0.8) atau digest.");
        if (!CatalogNames.TryGetValue(spec.ComputeOptionKey ?? "", out var catalogName))
            throw new CloudProviderException(0, $"Pilihan GPU tidak dikenali untuk GPUtw: {spec.ComputeOptionKey}");

        var catalog = await GetCatalogModelsAsync(credential, ct).ConfigureAwait(false);
        var model = FindCatalogModel(catalog, catalogName);
        if (model is null)
            throw new CloudProviderException(0, $"GPU {catalogName} tidak ditemukan di katalog GPUtw.");
        var catalogId = Str(model.Value, "id");
        if (string.IsNullOrWhiteSpace(catalogId))
            throw new CloudProviderException(0, $"GPU {catalogName} di katalog GPUtw tidak memiliki ID.");

        var nodes = await GetNodesAsync(credential, catalogId, ct).ConfigureAwait(false);
        var candidates = BuildCandidates(nodes, spec.DiskGb);
        if (candidates.Count == 0)
            throw new CloudProviderException(0, $"GPU {catalogName} tidak tersedia di GPUtw saat ini (tidak ada node/offer yang bisa dipakai).");

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var body = BuildCreateBody(spec, catalogId, image, candidate);
            var postResponseReceived = false;
            var postMayHaveCreated = false;
            try
            {
                using var req = NewRequest(HttpMethod.Post, "/instances/create", credential.ApiKey,
                    JsonSerializer.Serialize(body));
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                postResponseReceived = true;
                if (!resp.IsSuccessStatusCode)
                {
                    // 409 = node/mesin terambil di antara saat list dan create: coba kandidat berikutnya.
                    if (resp.StatusCode == HttpStatusCode.Conflict && i < candidates.Count - 1)
                        continue;
                    var errorText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    throw ErrorFromBody(resp.StatusCode, errorText);
                }
                postMayHaveCreated = true;
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var workspace = ParseCreatedWorkspace(text, spec);
                if (string.IsNullOrWhiteSpace(workspace.Id))
                    throw new CloudProviderException(0, "GPUtw tidak mengembalikan ID instance setelah create.");
                return workspace;
            }
            catch (Exception ex) when (postMayHaveCreated || !postResponseReceived)
            {
                // POST mungkin sudah diterima GPUtw (response hilang/timeout/cancel/body invalid).
                // Cari instance berdasarkan nama unik lalu hapus agar tidak orphan dan tetap ditagih.
                var cleanupError = await CleanupByNameAsync(credential, spec.Name).ConfigureAwait(false);
                if (cleanupError is null)
                {
                    if (ex is OperationCanceledException oce)
                        throw new OperationCanceledException(ex.Message, oce, oce.CancellationToken);
                    throw;
                }

                var message = $"{ex.Message} (pembersihan instance '{spec.Name}' gagal: {cleanupError.Message}; periksa dashboard GPUtw)";
                if (ex is OperationCanceledException oce2)
                    throw new OperationCanceledException(message, oce2, oce2.CancellationToken);
                throw new CloudProviderException(0, message);
            }
        }

        throw new CloudProviderException(0, $"GPU {catalogName} tidak tersedia di GPUtw saat ini.");
    }

    public async Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get, $"/instances/{Uri.EscapeDataString(workspaceId)}", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        if (!TryGetDataObject(doc.RootElement, out var data))
            return null;
        var workspace = ParseWorkspace(data, workspaceId, "", _proxyPort);
        if (workspace.Status == WorkspaceStatus.Running)
            await TryEnsurePublicPortAsync(credential, workspaceId, data, ct).ConfigureAwait(false);
        return workspace;
    }

    public async Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["mode"] = "same" });
        using var req = NewRequest(HttpMethod.Post,
            $"/instances/{Uri.EscapeDataString(workspaceId)}/restart", credential.ApiKey, body);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        var body = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["instanceId"] = workspaceId,
            ["skipVaultSave"] = true,
        });
        using var req = NewRequest(HttpMethod.Post, "/instances/stop", credential.ApiKey, body);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NotFound)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
    }

    public async Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        await DeleteInstanceAsync(credential, workspaceId, allowAbandon: false, ct).ConfigureAwait(false);
        _publicPortsEnsured.TryRemove(workspaceId, out _);
    }

    public Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
        Task.FromResult<DateTimeOffset?>(null);

    public async Task<WorkspaceBilling?> GetBillingAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get,
            $"/instances/{Uri.EscapeDataString(workspaceId)}/runs?limit=200", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);

        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        var runs = new List<WorkspaceBillingRun>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                runs.Add(new WorkspaceBillingRun
                {
                    Id = Str(item, "id"),
                    StartedAtUtc = ParseDate(Str(item, "startedAt")),
                    EndedAtUtc = ParseDate(Str(item, "endedAt")),
                    EndStatus = Str(item, "endStatus"),
                    HourlyRate = Double(item, "hourlyRate") ?? 0,
                    DurationSeconds = Int(item, "durationSec"),
                    ExtraPortFee = Double(item, "extraPortFee") ?? 0,
                    Active = item.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True,
                });
            }
        }
        return new WorkspaceBilling { Runs = runs };
    }

    public async Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
    {
        EnsureApiKey(credential);
        using var req = NewRequest(HttpMethod.Get, $"/instances/{Uri.EscapeDataString(workspaceId)}", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return false;
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        if (!TryGetDataObject(doc.RootElement, out var data))
            return null;
        return (Str(data, "status").Trim().ToUpperInvariant()) switch
        {
            "DEPLOYING" => true,
            "RUNNING" => await MarkRunningAsync(credential, workspaceId, data, ct).ConfigureAwait(false),
            "STOPPED" or "FAILED" or "TERMINATED" or "INSUFFICIENT_FUNDS" => false,
            _ => null,
        };
    }

    public Dictionary<string, string> BuildEnvironment(string boxApiKey) => new()
    {
        ["TURBOOCR_API_KEY"] = boxApiKey,
        // GPUtw: pakai backend loopback 5050 (bukan 8080); nginx publik tetap 8090
        // dan start-turboocr.sh merender upstream/probe mengikuti env ini.
        ["TURBOOCR_BACKEND_PORT"] = "5050",
    };

    public Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential) => new();

    async Task<bool> MarkRunningAsync(ProviderCredential credential, string workspaceId, JsonElement data, CancellationToken ct)
    {
        await TryEnsurePublicPortAsync(credential, workspaceId, data, ct).ConfigureAwait(false);
        return true;
    }

    async Task TryEnsurePublicPortAsync(ProviderCredential credential, string workspaceId, JsonElement instance, CancellationToken ct)
    {
        if (_publicPortsEnsured.ContainsKey(workspaceId)) return;
        var ports = new SortedSet<int>();
        if (instance.TryGetProperty("allowedPorts", out var allowed) && allowed.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in allowed.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var port) && port > 0)
                    ports.Add(port);
            }
        }
        ports.Add(_proxyPort);
        var body = new Dictionary<string, object?>
        {
            ["ports"] = ports.ToArray(),
            ["portAccess"] = new Dictionary<string, object?>
            {
                [_proxyPort.ToString(CultureInfo.InvariantCulture)] = new Dictionary<string, object?>
                {
                    ["mode"] = "public",
                },
            },
        };
        try
        {
            using var req = NewRequest(HttpMethod.Patch,
                $"/instances/{Uri.EscapeDataString(workspaceId)}/ports", credential.ApiKey,
                JsonSerializer.Serialize(body));
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                _publicPortsEnsured[workspaceId] = 1;
                return;
            }
            if (IsPermanentHttpStatus(resp.StatusCode))
            {
                var errorText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var error = ErrorFromBody(resp.StatusCode, errorText);
                throw new CloudProviderException((int)resp.StatusCode,
                    $"Gagal membuka port publik {_proxyPort} GPUtw: {error.Message}");
            }
        }
        catch (CloudProviderException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // API sesaat gagal (5xx/jaringan): coba lagi pada pengecekan berikutnya.
        }
    }

    static bool IsPermanentHttpStatus(HttpStatusCode status) =>
        (int)status is >= 400 and < 500 and not 408 and not 429;

    async Task DeleteInstanceAsync(ProviderCredential credential, string workspaceId, bool allowAbandon, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["instanceId"] = workspaceId,
            ["skipVaultSave"] = true,
        };
        if (allowAbandon) body["abandonMaintenance"] = true;
        using var req = NewRequest(HttpMethod.Post, "/instances/delete", credential.ApiKey,
            JsonSerializer.Serialize(body));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NotFound)
            return;
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!allowAbandon && resp.StatusCode == HttpStatusCode.Conflict && IsMaintenanceError(text))
        {
            await DeleteInstanceAsync(credential, workspaceId, allowAbandon: true, ct).ConfigureAwait(false);
            return;
        }
        throw ErrorFromBody(resp.StatusCode, text);
    }

    async Task<Exception?> CleanupByNameAsync(ProviderCredential credential, string name)
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var instances = await GetInstancesAsync(credential, timeoutCts.Token).ConfigureAwait(false);
            foreach (var inst in instances)
            {
                if (!string.Equals(Str(inst, "name"), name, StringComparison.Ordinal)) continue;
                var id = Str(inst, "id");
                if (string.IsNullOrWhiteSpace(id))
                    return new CloudProviderException(0, $"Instance '{name}' ditemukan tanpa ID sehingga tidak dapat dibersihkan.");
                await DeleteInstanceAsync(credential, id, allowAbandon: true, timeoutCts.Token).ConfigureAwait(false);
                return null;
            }
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    async Task<List<JsonElement>> GetCatalogModelsAsync(ProviderCredential credential, CancellationToken ct)
    {
        using var req = NewRequest(HttpMethod.Get, "/gpus/active", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return ReadDataArray(doc.RootElement);
    }

    async Task<List<JsonElement>> GetNodesAsync(ProviderCredential credential, string catalogId, CancellationToken ct)
    {
        using var req = NewRequest(HttpMethod.Get,
            $"/nodes/available?catalogId={Uri.EscapeDataString(catalogId)}", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return ReadDataArray(doc.RootElement);
    }

    async Task<List<JsonElement>> GetInstancesAsync(ProviderCredential credential, CancellationToken ct)
    {
        using var req = NewRequest(HttpMethod.Get, "/instances", credential.ApiKey);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw await ErrorAsync(resp, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return ReadDataArray(doc.RootElement);
    }

    static List<JsonElement> ReadDataArray(JsonElement root)
    {
        var list = new List<JsonElement>();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
                list.Add(item.Clone());
        }
        return list;
    }

    static List<JsonElement> GetOffers(JsonElement node)
    {
        var list = new List<JsonElement>();
        if (!node.TryGetProperty("offers", out var offers) || offers.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var offer in offers.EnumerateArray())
        {
            if (offer.ValueKind == JsonValueKind.Object)
                list.Add(offer.Clone());
        }
        return list;
    }

    static List<NodeCandidate> BuildCandidates(IReadOnlyList<JsonElement> nodes, int defaultDiskGb)
    {
        var candidates = new List<NodeCandidate>();
        foreach (var node in nodes)
        {
            var nodeId = Str(node, "id");
            if (string.IsNullOrWhiteSpace(nodeId)) continue;
            if (Int(node, "availableGpus") <= 0) continue;

            var singleOffers = GetOffers(node)
                .Where(o => Int(o, "gpuCount") == 1)
                .OrderBy(o => Double(o, "hourlyRate") ?? double.MaxValue)
                .ToList();
            if (singleOffers.Count > 0)
            {
                var offer = singleOffers[0];
                var cpu = Int(offer, "cpuCores");
                if (cpu <= 0) cpu = Int(node, "cpuCores");
                if (cpu <= 0) cpu = 1;
                var disk = Int(offer, "diskSizeGb");
                if (disk <= 0) disk = Int(node, "rentableStorageGb");
                if (disk <= 0) disk = defaultDiskGb;
                var ram = Int(offer, "ramGb");
                if (ram <= 0) ram = Int(node, "rentableRamGb");
                if (ram <= 0) ram = DefaultShmGb;
                candidates.Add(new NodeCandidate(nodeId, cpu, disk, ram, Double(offer, "hourlyRate"), Str(node, "cudaVersion")));
            }
            else if (Int(node, "totalGpus") <= 1)
            {
                var cpu = Int(node, "cpuCores");
                if (cpu <= 0) cpu = 1;
                var disk = Int(node, "rentableStorageGb");
                if (disk <= 0) disk = defaultDiskGb;
                var ram = Int(node, "rentableRamGb");
                if (ram <= 0) ram = DefaultShmGb;
                candidates.Add(new NodeCandidate(nodeId, cpu, disk, ram, Double(node, "hourlyRate"), Str(node, "cudaVersion")));
            }
        }
        // Utamakan node dengan CUDA driver 13.2: set engine baked (sm_120 dan
        // pro6000-ws) dibangun untuk CUDA 13.2, sehingga boot langsung memakai
        // cache. Node CUDA lain tetap dipilih bila tidak ada kandidat 13.2
        // (akan rebuild engine di boot).
        return candidates
            .OrderBy(c => c.CudaVersion.StartsWith("13.2", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(c => c.HourlyRate ?? double.MaxValue)
            .ToList();
    }

    static Dictionary<string, object?> BuildCreateBody(WorkspaceSpec spec, string catalogId, string image, NodeCandidate candidate)
    {
        var customImage = new Dictionary<string, object?>
        {
            ["dockerImage"] = image,
            ["sshEnabled"] = false,
            ["webUiEnabled"] = true,
            ["webUiLabel"] = "TurboOCR",
            ["webUiPort"] = spec.ExposedPort,
            ["webUiHttps"] = false,
        };
        if (spec.Environment.Count > 0)
        {
            customImage["env"] = spec.Environment
                .Select(kv => new Dictionary<string, string> { ["name"] = kv.Key, ["value"] = kv.Value })
                .ToArray();
        }
        return new Dictionary<string, object?>
        {
            ["nodeId"] = candidate.NodeId,
            ["gpuType"] = catalogId,
            ["listingCatalogId"] = catalogId,
            ["gpuCount"] = 1,
            ["cpuCores"] = candidate.CpuCores,
            ["diskSizeGb"] = candidate.DiskGb,
            ["shmSizeGb"] = Math.Min(DefaultShmGb, Math.Max(1, candidate.RamGb)),
            ["bandwidthMbps"] = DefaultBandwidthMbps,
            ["customImage"] = customImage,
            ["ports"] = new[] { spec.ExposedPort },
            ["name"] = spec.Name,
        };
    }

    CloudWorkspace ParseCreatedWorkspace(string text, WorkspaceSpec spec)
    {
        using var doc = JsonDocument.Parse(text);
        if (!TryGetDataObject(doc.RootElement, out var data))
            return new CloudWorkspace();
        return ParseWorkspace(data, "", spec.ComputeOptionKey, _proxyPort, spec.Image);
    }

    static CloudWorkspace ParseWorkspace(JsonElement data, string idFallback, string optionKeyHint, int proxyPort, string? fallbackImage = null)
    {
        var id = Str(data, "id");
        if (string.IsNullOrWhiteSpace(id)) id = idFallback;
        var optionKey = optionKeyHint;
        if (string.IsNullOrWhiteSpace(optionKey) &&
            data.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.Object)
            optionKey = OptionKeyForCatalogName(Str(node, "gpuModel"));
        var image = Str(data, "template");
        if (string.IsNullOrWhiteSpace(image)) image = fallbackImage ?? "";
        return new CloudWorkspace
        {
            Id = id,
            Name = Str(data, "name"),
            ProviderKey = "gputw",
            Status = MapStatus(Str(data, "status")),
            ProxyBaseUrl = string.IsNullOrWhiteSpace(id) ? "" : $"https://{proxyPort}-{id}.gputw.ai",
            Image = image,
            ComputeOptionKey = optionKey,
            CreatedAtUtc = ParseDate(Str(data, "createdAt")),
        };
    }

    static JsonElement? FindCatalogModel(IReadOnlyList<JsonElement> catalog, string catalogName)
    {
        foreach (var model in catalog)
        {
            if (string.Equals(Str(model, "name").Trim(), catalogName, StringComparison.OrdinalIgnoreCase))
                return model;
        }
        var target = NormalizeModelName(catalogName);
        foreach (var model in catalog)
        {
            if (string.Equals(NormalizeModelName(Str(model, "name")), target, StringComparison.OrdinalIgnoreCase))
                return model;
        }
        return null;
    }

    static string NormalizeModelName(string value)
    {
        var cleaned = (value ?? "").Replace("·", " ");
        return string.Join(" ", cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    }

    static string OptionKeyForCatalogName(string catalogName)
    {
        var normalized = NormalizeModelName(catalogName);
        if (normalized.Length == 0) return "";
        foreach (var pair in CatalogNames)
        {
            if (NormalizeModelName(pair.Value) == normalized)
                return pair.Key;
        }
        return "";
    }

    static bool HasExplicitNonLatestTag(string image)
    {
        var lastSlash = image.LastIndexOf('/');
        var lastSegment = lastSlash >= 0 ? image[(lastSlash + 1)..] : image;
        if (lastSegment.Contains('@'))
            return !lastSegment.EndsWith("@sha256:", StringComparison.OrdinalIgnoreCase);
        var colon = lastSegment.LastIndexOf(':');
        if (colon < 0) return false;
        var tag = lastSegment[(colon + 1)..];
        return !string.IsNullOrWhiteSpace(tag) &&
               !tag.Equals("latest", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsMaintenanceError(string body)
    {
        if (body.Contains("INSTANCE_IN_MAINTENANCE", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Str(doc.RootElement, "code").Equals("INSTANCE_IN_MAINTENANCE", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static WorkspaceStatus MapStatus(string status) =>
        (status ?? "").Trim().ToUpperInvariant() switch
        {
            "DEPLOYING" => WorkspaceStatus.Provisioning,
            "RUNNING" => WorkspaceStatus.Running,
            "STOPPED" => WorkspaceStatus.Stopped,
            "FAILED" or "INSUFFICIENT_FUNDS" => WorkspaceStatus.Error,
            "TERMINATED" => WorkspaceStatus.Terminated,
            _ => WorkspaceStatus.Unknown,
        };

    static bool TryGetDataObject(JsonElement root, out JsonElement data)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("data", out var payload) &&
            payload.ValueKind == JsonValueKind.Object)
        {
            data = payload;
            return true;
        }
        if (root.ValueKind == JsonValueKind.Object)
        {
            data = root;
            return true;
        }
        data = default;
        return false;
    }

    static double MinPrice(double? current, double candidate) =>
        current.HasValue ? Math.Min(current.Value, candidate) : candidate;

    static DateTimeOffset? ParseDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    static int Int(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    static double? Double(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        return v.TryGetDouble(out var d) ? d : null;
    }

    static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static void EnsureApiKey(ProviderCredential credential)
    {
        if (credential == null || string.IsNullOrWhiteSpace(credential.ApiKey))
            throw new CloudProviderException(0, "API key GPUtw belum diisi.");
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

    static async Task<CloudProviderException> ErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ErrorFromBody(resp.StatusCode, body);
    }

    static CloudProviderException ErrorFromBody(HttpStatusCode status, string body)
    {
        var message = body;
        var code = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var error = Str(root, "error");
                var msg = Str(root, "message");
                code = Str(root, "code");
                var combined = !string.IsNullOrWhiteSpace(error) ? error : msg;
                if (!string.IsNullOrWhiteSpace(combined)) message = combined;
            }
        }
        catch
        {
            // Biarkan body mentah sebagai pesan.
        }
        if (!string.IsNullOrWhiteSpace(code)) message = $"{message} ({code})";
        if (message.Length > 400) message = message[..400];
        return new CloudProviderException((int)status, $"GPUtw HTTP {(int)status}: {message}");
    }
}
