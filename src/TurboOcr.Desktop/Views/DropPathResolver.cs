namespace TurboOcr.Desktop.Views;

/// <summary>Menentukan folder input dari path hasil drag &amp; drop (folder atau file).</summary>
public static class DropPathResolver
{
    public static string? ResolveFolder(IEnumerable<string?>? localPaths)
    {
        if (localPaths is null) return null;
        var paths = localPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim())
            .ToList();

        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                    return Path.GetFullPath(path);
            }
            catch
            {
                // abaikan path yang tidak valid
            }
        }

        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path))
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                    if (!string.IsNullOrWhiteSpace(dir))
                        return dir;
                }
            }
            catch
            {
                // abaikan path yang tidak valid
            }
        }

        return null;
    }
}
