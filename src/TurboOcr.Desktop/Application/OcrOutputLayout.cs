using System.Text;
using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.Application;

/// <summary>Struktur output: subfolder json/ dan/atau markdown/ di folder hasil, mempertahankan subfolder input.</summary>
public sealed class OcrOutputLayout
{
    public const string JsonFolderName = "json";
    public const string MarkdownFolderName = "markdown";

    public string OutputRoot { get; }
    public OutputFormat Format { get; }
    public bool WantsJson => Format is OutputFormat.Json or OutputFormat.Both;
    public bool WantsMarkdown => Format is OutputFormat.Markdown or OutputFormat.Both;
    public string JsonRoot => Path.Combine(OutputRoot, JsonFolderName);
    public string MarkdownRoot => Path.Combine(OutputRoot, MarkdownFolderName);

    public OcrOutputLayout(string outputRoot, OutputFormat format)
    {
        OutputRoot = Path.GetFullPath(outputRoot);
        Format = format;
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(OutputRoot);
        if (WantsJson) Directory.CreateDirectory(JsonRoot);
        if (WantsMarkdown) Directory.CreateDirectory(MarkdownRoot);
    }

    public string JsonPathFor(string relativePdfPath) => PathFor(JsonRoot, relativePdfPath, ".json");

    public string MarkdownPathFor(string relativePdfPath) => PathFor(MarkdownRoot, relativePdfPath, ".md");

    static string PathFor(string root, string relativePdfPath, string extension)
    {
        var normalized = (relativePdfPath ?? "").Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        var lastDot = normalized.LastIndexOf('.');
        if (lastDot > lastSlash + 1)
            normalized = normalized[..lastDot];
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or ".."))
            throw new ArgumentException($"Path relatif PDF tidak valid: '{relativePdfPath}'", nameof(relativePdfPath));

        var result = root;
        foreach (var part in parts)
            result = Path.Combine(result, part);
        return result + extension;
    }

    public static async Task WriteTextAsync(string path, string content, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
            .ConfigureAwait(false);
    }
}
