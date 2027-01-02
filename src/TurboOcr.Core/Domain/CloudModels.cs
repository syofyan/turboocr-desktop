namespace TurboOcr.Core.Domain;

public enum WorkspaceStatus
{
    Unknown,
    Preparing,
    Provisioning,
    Starting,
    Running,
    Stopped,
    Error,
    Terminated,
}

/// <summary>Opsi compute GPU yang ditawarkan provider cloud (provider-agnostic di core).</summary>
public sealed class ComputeOption
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string FamilyKey { get; init; } = "";
    public string FamilyTitle { get; init; } = "";
    public int VramGb { get; init; }
    public double PricePerHour { get; init; }
    public int DefaultConcurrency { get; init; } = 12;
    /// <summary>Jumlah slot pipeline OCR yang dikirim ke box lewat env PIPELINE_POOL_SIZE.</summary>
    public int PipelinePoolSize => PipelinePool.ForVramGb(VramGb);
}

/// <summary>
/// Mapping pool pipeline TurboOCR berdasarkan total VRAM GPU (sumber kebenaran di desktop).
/// 8 GB → 1, 12 GB → 2, 16 GB → 2, 24 GB → 3, 32 GB ke atas → 4.
/// </summary>
public static class PipelinePool
{
    public static int ForVramGb(int vramGb) =>
        vramGb >= 32 ? 4 :
        vramGb >= 24 ? 3 :
        vramGb >= 12 ? 2 :
        1;
}

/// <summary>Harga live + ketersediaan satu ComputeOption dari katalog provider.</summary>
public sealed class ComputePriceQuote
{
    public string ComputeOptionKey { get; init; } = "";
    public string GpuId { get; init; } = "";
    public double PricePerHour { get; init; }
    public string Availability { get; init; } = "";
    public bool Available { get; init; }
    public DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Kredensial + konteks provider (RunPod: apiKey; SaladCloud: apiKey + org + project + country codes).</summary>
public sealed class ProviderCredential
{
    public string ApiKey { get; init; } = "";
    public string Organization { get; init; } = "";
    public string Project { get; init; } = "";
    public IReadOnlyList<string> CountryCodes { get; init; } = Array.Empty<string>();
    public string Priority { get; init; } = "";
}

public static class CountryCodeList
{
    public const string Default = "US, CA, GB, DE, NL, FR, JP, SG, KR, AU";
    static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n' };

    public static (IReadOnlyList<string> Codes, string? Error) Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (Array.Empty<string>(), null);
        var codes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in raw.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var code = token.Trim().ToUpperInvariant();
            if (code.Length != 2 || !char.IsAsciiLetter(code[0]) || !char.IsAsciiLetter(code[1]))
                return (Array.Empty<string>(), $"Kode negara tidak valid: '{token}' (gunakan 2 huruf ISO, misalnya US, JP).");
            if (seen.Add(code)) codes.Add(code);
        }
        return (codes, null);
    }
}

public sealed class WorkspaceSpec
{
    public string Name { get; init; } = "";
    public string Image { get; init; } = "";
    public string ComputeOptionKey { get; init; } = "";
    public Dictionary<string, string> Environment { get; init; } = new();
    public int DiskGb { get; init; } = 50;
    public int ExposedPort { get; init; } = 8090;
}

public sealed class CloudWorkspace
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ProviderKey { get; init; } = "";
    public WorkspaceStatus Status { get; init; } = WorkspaceStatus.Unknown;
    public string ProxyBaseUrl { get; init; } = "";
    public string Image { get; init; } = "";
    public string ComputeOptionKey { get; init; } = "";
    public string RestartPolicy { get; init; } = "";
    public DateTimeOffset? CreatedAtUtc { get; init; }
}

/// <summary>One billed run/session of a workspace from the provider billing ledger (e.g. GPUtw /instances/{id}/runs).</summary>
public sealed class WorkspaceBillingRun
{
    public string Id { get; init; } = "";
    public DateTimeOffset? StartedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; init; }
    public string EndStatus { get; init; } = "";
    public double HourlyRate { get; init; }
    public int DurationSeconds { get; init; }
    public double ExtraPortFee { get; init; }
    public bool Active { get; init; }
}

/// <summary>Actual billed runs for a workspace. Cost follows provider docs: sum(durationSec * hourlyRate / 3600).</summary>
public sealed class WorkspaceBilling
{
    public IReadOnlyList<WorkspaceBillingRun> Runs { get; init; } = Array.Empty<WorkspaceBillingRun>();

    public TimeSpan TotalDuration =>
        TimeSpan.FromSeconds(Runs.Sum(r => Math.Max(0, r.DurationSeconds)));

    public double TotalCostUsd =>
        Runs.Sum(r => Math.Max(0, r.DurationSeconds) * Math.Max(0, r.HourlyRate) / 3600.0);

    public double EffectiveHourlyRate
    {
        get
        {
            var duration = TotalDuration;
            if (duration > TimeSpan.Zero)
                return TotalCostUsd / duration.TotalHours;
            return Runs.FirstOrDefault(r => r.HourlyRate > 0)?.HourlyRate ?? 0;
        }
    }
}

public sealed class CloudProviderException : Exception
{
    public int StatusCode { get; }

    public CloudProviderException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}

public sealed class OcrBoxException : Exception
{
    public int StatusCode { get; }
    public string Body { get; }

    public OcrBoxException(int statusCode, string body)
        : base(statusCode == 0
            ? Truncate(body, 300)
            : $"HTTP {statusCode}: {Truncate(body, 300)}")
    {
        StatusCode = statusCode;
        Body = body;
    }

    static string Truncate(string s, int len) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= len ? s : s[..len]);
}
