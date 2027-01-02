namespace TurboOcr.Core.Domain;

public enum OutputFormat
{
    Json,
    Markdown,
    Both,
}

public static class OutputFormats
{
    public static OutputFormat Parse(string? value) =>
        (value ?? "").Trim().ToLowerInvariant() switch
        {
            "json" => OutputFormat.Json,
            "markdown" => OutputFormat.Markdown,
            "both" => OutputFormat.Both,
            _ => OutputFormat.Markdown,
        };

    public static string ToSetting(OutputFormat format) => format switch
    {
        OutputFormat.Json => "json",
        OutputFormat.Markdown => "markdown",
        _ => "both",
    };
}

public sealed record OcrJsonResult(string RawJson, int PageCount, int TablePageCount, int TableCount);

public sealed record OcrMarkdownResult(
    string Markdown,
    IReadOnlyList<string> Pages,
    int PageCount,
    int TablePageCount);

public sealed class OcrFileResult
{
    public string RelativePath { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool Success { get; init; }
    public int Pages { get; init; }
    public int TablePages { get; init; }
    public int Tables { get; init; }
    public int Requests { get; init; }
    public string? Error { get; init; }
    public string? Warning { get; init; }
    public string JsonOutputPath { get; init; } = "";
    public string MarkdownOutputPath { get; init; } = "";
    public TimeSpan Duration { get; init; }
}

public sealed record JobProgress(
    int CompletedFiles,
    int TotalFiles,
    int CompletedPages,
    int TotalPages,
    int ProcessedPageUnits,
    int TotalPageUnits,
    int RequestsCompleted,
    int TotalRequests,
    TimeSpan Elapsed,
    string Phase,
    string? CurrentFile = null);

public enum BillingSourceKind
{
    Calculated,
    Provider,
}

public sealed class OcrJobSummary
{
    public IReadOnlyList<OcrFileResult> Files { get; init; } = Array.Empty<OcrFileResult>();
    public int TotalFiles { get; init; }
    public int SucceededFiles { get; init; }
    public int FailedFiles { get; init; }
    public int TotalPages { get; init; }
    public int TablePages { get; init; }
    public int Tables { get; init; }
    public int ZeroTableFiles { get; init; }
    public TimeSpan Duration { get; init; }
    public TimeSpan BillingDuration { get; init; }
    public double EstimatedCostUsd { get; init; }
    public BillingSourceKind BillingSource { get; init; } = BillingSourceKind.Calculated;
    public string ProviderKey { get; init; } = "";
    public string ComputeOptionTitle { get; init; } = "";
    public double PricePerHour { get; init; }
    public bool Cancelled { get; init; }
    public bool BoxCreated { get; init; }
    public int StartupAttempts { get; init; } = 1;
    public string? FatalError { get; init; }
    public string? CleanupWarning { get; init; }
}

public sealed class ImageTagInfo
{
    public string Name { get; init; } = "";
    public DateTimeOffset? LastUpdatedUtc { get; init; }
    public string Digest { get; init; } = "";
    public string Warning { get; init; } = "";
}

public sealed class ImageTagCatalog
{
    public IReadOnlyList<ImageTagInfo> Tags { get; init; } = Array.Empty<ImageTagInfo>();
    public bool UsedFallback { get; init; }
    public string? Error { get; init; }
}

public static class ImageCatalog
{
    public const string Repository = "kapteng/dtractor-turboocr";
    public const string FallbackTag = "v1.0.8";
    public const string UpstreamRepoUrl = "https://github.com/aiptimizer/TurboOCR";
    public const string UpstreamBaseImage = "ghcr.io/aiptimizer/turboocr:v3.5.6";

    public static IReadOnlyList<ImageTagInfo> FallbackTags { get; } = new[]
    {
        new ImageTagInfo { Name = FallbackTag },
    };

    public static string BuildImageRef(string tag)
    {
        var trimmed = (tag ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > 128 || trimmed.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')))
            throw new ArgumentException($"Tag image tidak valid: '{tag}'", nameof(tag));
        return $"{Repository}:{trimmed}";
    }

    public static string WarningForTag(string tag)
    {
        var t = (tag ?? "").Trim();
        if (t == "v1.0.0")
            return $"Tag {t} dikenal bermasalah dengan endpoint terbaru; gunakan tag terbaru dari Docker Hub.";
        return "";
    }
}
