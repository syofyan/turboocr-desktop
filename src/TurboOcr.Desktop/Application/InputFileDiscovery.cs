namespace TurboOcr.Desktop.Application;

public enum InputFileKind
{
    Pdf,
    Image,
}

public sealed record InputFileEntry(
    string FullPath,
    string RelativePath,
    long SizeBytes,
    bool IsOversized,
    InputFileKind Kind);

/// <summary>
/// Menemukan file input yang didukung (PDF dan gambar) di folder input,
/// menandai file yang melebihi batas ukuran body TurboOCR.
/// </summary>
public static class InputFileDiscovery
{
    public const long MaxFileBytes = 50L * 1024 * 1024;

    static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff",
    };

    public static IReadOnlyList<InputFileEntry> Discover(
        string directory,
        bool includeSubfolders,
        long maxBytes = MaxFileBytes)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Folder input tidak ditemukan: {directory}");

        var root = Path.GetFullPath(directory);
        var option = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var list = new List<InputFileEntry>();
        foreach (var path in Directory.EnumerateFiles(root, "*", option))
        {
            var extension = Path.GetExtension(path);
            InputFileKind kind;
            if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                kind = InputFileKind.Pdf;
            else if (ImageExtensions.Contains(extension))
                kind = InputFileKind.Image;
            else
                continue;

            var info = new FileInfo(path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            list.Add(new InputFileEntry(path, relative, info.Length, info.Length > maxBytes, kind));
        }

        return list
            .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.RelativePath, StringComparer.Ordinal)
            .ToList();
    }
}
