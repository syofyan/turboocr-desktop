using System.Diagnostics;
using TurboOcr.Desktop.Application.Ports;

namespace TurboOcr.Desktop.Infrastructure.Platform;

/// <summary>Membuka folder di file manager OS (Finder/Explorer/xdg-open) via shell.</summary>
public sealed class ShellFolderOpener : IFolderOpener
{
    public void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException($"Folder hasil tidak ditemukan: {path}");

        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }
}
