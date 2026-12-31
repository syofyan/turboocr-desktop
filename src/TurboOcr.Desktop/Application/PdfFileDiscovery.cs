namespace TurboOcr.Desktop.Application;

public sealed record PdfFileEntry(string FullPath, string RelativePath, long SizeBytes, bool IsOversized);

/// <summary>Menemukan file PDF di folder input dan menandai yang melebihi batas ukuran body TurboOCR.</summary>
public static class PdfFileDiscovery
{
    public const long MaxPdfBytes = 50L * 1024 * 1024;

    public static IReadOnlyList<PdfFileEntry> Discover(
        string directory,
        bool includeSubfolders,
        long maxBytes = MaxPdfBytes)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Folder input tidak ditemukan: {directory}");

        var root = Path.GetFullPath(directory);
        var option = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var list = new List<PdfFileEntry>();
        foreach (var path in Directory.EnumerateFiles(root, "*", option))
        {
            if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
            var info = new FileInfo(path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            list.Add(new PdfFileEntry(path, relative, info.Length, info.Length > maxBytes));
        }

        return list
            .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.RelativePath, StringComparer.Ordinal)
            .ToList();
    }
}
