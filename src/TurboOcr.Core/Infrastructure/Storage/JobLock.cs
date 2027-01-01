namespace TurboOcr.Core.Infrastructure.Storage;

/// <summary>
/// Lock lintas proses agar Desktop dan MCP tidak menjalankan OCR (membuat box berbayar)
/// secara bersamaan. Menggunakan FileShare.None + gate in-process.
/// </summary>
public sealed class JobLock : IDisposable
{
    static readonly SemaphoreSlim ProcessGate = new(1, 1);

    readonly FileStream _stream;
    int _disposed;

    JobLock(FileStream stream) => _stream = stream;

    public static JobLock? TryAcquire(string? path = null)
    {
        if (!ProcessGate.Wait(0)) return null;
        FileStream? stream = null;
        try
        {
            var filePath = path ?? AppDataPaths.JobLockFilePath();
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            stream = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new JobLock(stream);
        }
        catch (IOException)
        {
            stream?.Dispose();
            ProcessGate.Release();
            return null;
        }
        catch
        {
            stream?.Dispose();
            ProcessGate.Release();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stream.Dispose();
        ProcessGate.Release();
    }
}
