using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TurboOcr.Desktop.Application.Ports;
using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.Infrastructure.DockerHub;

/// <summary>
/// Mengambil daftar tag publik kapteng/dtractor-turboocr dari Docker Hub.
/// Hanya tag semver vX.Y.Z yang dipakai, diurutkan versi terbaru; bila gagal
/// memakai fallback bawaan agar UI tetap bisa dipakai offline.
/// </summary>
public sealed class DockerHubTagService : IImageTagService
{
    public const string DefaultEndpoint =
        "https://hub.docker.com/v2/repositories/kapteng/dtractor-turboocr/tags?page_size=100&ordering=last_updated";

    /// <summary>Batasi daftar tag yang ditampilkan ke 3 versi terbaru.</summary>
    public const int MaxTags = 3;

    static readonly Regex SemverRegex = new(@"^v(\d+)\.(\d+)\.(\d+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    readonly HttpClient _http;
    readonly string _endpoint;

    public DockerHubTagService(HttpClient http, string? endpoint = null)
    {
        _http = http;
        _endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint;
    }

    public async Task<ImageTagCatalog> GetTagsAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(_endpoint, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return Fallback($"Docker Hub HTTP {(int)resp.StatusCode}");
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var tags = ParseTags(json);
            if (tags.Count == 0)
                return Fallback("Docker Hub tidak mengembalikan tag semver.");
            return new ImageTagCatalog { Tags = tags, UsedFallback = false };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fallback($"Gagal mengambil daftar tag: {ex.Message}");
        }
    }

    public static IReadOnlyList<ImageTagInfo> ParseTags(string json)
    {
        var parsed = new List<(int Major, int Minor, int Patch, ImageTagInfo Info)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
            return Array.Empty<ImageTagInfo>();

        foreach (var item in results.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = Str(item, "name");
            var match = SemverRegex.Match(name);
            if (!match.Success || !seen.Add(name)) continue;
            if (!int.TryParse(match.Groups[1].Value, out var major) ||
                !int.TryParse(match.Groups[2].Value, out var minor) ||
                !int.TryParse(match.Groups[3].Value, out var patch))
                continue;

            DateTimeOffset? updated = null;
            var rawUpdated = Str(item, "last_updated");
            if (!string.IsNullOrWhiteSpace(rawUpdated) &&
                DateTimeOffset.TryParse(rawUpdated, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                updated = dt;

            var digest = Str(item, "digest");
            if (string.IsNullOrWhiteSpace(digest) &&
                item.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array)
            {
                foreach (var img in images.EnumerateArray())
                {
                    if (img.ValueKind != JsonValueKind.Object) continue;
                    digest = Str(img, "digest");
                    if (!string.IsNullOrWhiteSpace(digest)) break;
                }
            }

            var info = new ImageTagInfo
            {
                Name = name,
                LastUpdatedUtc = updated,
                Digest = digest,
                IsRecommended = string.Equals(name, ImageCatalog.RecommendedTag, StringComparison.OrdinalIgnoreCase),
                Warning = ImageCatalog.WarningForTag(name),
            };
            parsed.Add((major, minor, patch, info));
        }

        return parsed
            .OrderByDescending(p => p.Major)
            .ThenByDescending(p => p.Minor)
            .ThenByDescending(p => p.Patch)
            .Select(p => p.Info)
            .Take(MaxTags)
            .ToList();
    }

    static ImageTagCatalog Fallback(string error) => new()
    {
        Tags = ImageCatalog.FallbackTags,
        UsedFallback = true,
        Error = error,
    };

    static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
