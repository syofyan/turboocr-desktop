namespace TurboOcr.Desktop.Views;

/// <summary>
/// Mengatur keputusan close window: saat job aktif, close pertama memulai shutdown
/// (cancel + tunggu auto-stop), dan semua permintaan close berulang selama shutdown
/// tetap dibatalkan sampai <see cref="MarkShutdownComplete"/> dipanggil.
/// </summary>
public sealed class CloseCoordinator
{
    bool _closing;
    bool _allowClose;

    public bool IsShuttingDown => _closing;

    /// <summary>
    /// Mengembalikan true bila close harus dibatalkan. <paramref name="startShutdown"/> true
    /// hanya pada permintaan pertama saat job masih berjalan.
    /// </summary>
    public bool HandleClosing(bool isRunning, out bool startShutdown)
    {
        startShutdown = false;
        if (_allowClose) return false;
        if (_closing) return true;
        if (!isRunning) return false;
        _closing = true;
        startShutdown = true;
        return true;
    }

    public void MarkShutdownComplete()
    {
        _closing = false;
        _allowClose = true;
    }
}
