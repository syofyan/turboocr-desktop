using System.ComponentModel;
using ModelContextProtocol.Server;

namespace TurboOcr.Mcp;

[McpServerToolType]
public sealed class OcrTools
{
    readonly OcrMcpService _service;

    public OcrTools(OcrMcpService service) => _service = service;

    static async Task<string> ExecuteAsync(Func<Task<object>> action)
    {
        try
        {
            return McpJson.Serialize(await action().ConfigureAwait(false));
        }
        catch (McpToolException ex)
        {
            return McpJson.Serialize(new { ok = false, error = new { code = ex.Code, message = ex.Message } });
        }
        catch (OperationCanceledException)
        {
            return McpJson.Serialize(new { ok = false, error = new { code = "cancelled", message = "Operasi dibatalkan." } });
        }
        catch (Exception ex)
        {
            var message = string.IsNullOrWhiteSpace(ex.Message) ? "Terjadi kesalahan internal." : ex.Message;
            if (message.Length > 500) message = message[..500];
            return McpJson.Serialize(new { ok = false, error = new { code = "internal_error", message } });
        }
    }

    [McpServerTool, Description("Scan folder input untuk menghitung jumlah file, PDF vs gambar, estimasi total halaman, dan file >50 MB. Tidak membuat box dan tidak menimbulkan biaya.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "MCP tool methods stay instance-based for DI discovery.")]
    public Task<string> ScanInput(
        [Description("Path folder input (boleh relatif atau absolut).")] string inputDirectory,
        [Description("Sertakan subfolder di bawah input (default false).")] bool includeSubfolders = false,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => OcrMcpService.ScanInputAsync(inputDirectory, includeSubfolders, cancellationToken));

    [McpServerTool, Description("Daftar provider GPU (SaladCloud/RunPod/GPUtw), GPU yang tersedia, harga live/estimasi, stok, dan tag image Docker terbaru. Tidak menampilkan API key.")]
    public Task<string> ListProvidersGpus(CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.ListProvidersGpusAsync(cancellationToken));

    [McpServerTool, Description("Estimasi jumlah file/halaman dan tarif per jam untuk provider/GPU terpilih sebelum menjalankan OCR berbayar.")]
    public Task<string> EstimateCost(
        [Description("Path folder input.")] string inputDirectory,
        [Description("Provider: 'salad', 'runpod', atau 'gputw'. Kosongkan untuk memakai settings.")] string? provider = null,
        [Description("Key GPU (lihat list_providers_gpus). Kosongkan untuk preset Standar provider: SaladCloud sm120-5080, RunPod sm120-pro4000, GPUtw sm89-4090. Cepat: sm120-5090 / sm120-pro4500 / sm120-5090; GPUtw manual: sm120-pro6000.")] string? gpu = null,
        [Description("Format output: 'json', 'markdown', atau 'both' (default markdown).")] string format = "markdown",
        [Description("Sertakan subfolder input (default false).")] bool includeSubfolders = false,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.EstimateCostAsync(inputDirectory, provider, gpu, format, includeSubfolders, cancellationToken));

    [McpServerTool, Description("Mulai job OCR di GPU cloud berbayar. Wajib confirm=true setelah pengguna menyetujui estimasi biaya. Langsung mengembalikan job_id; gunakan get_job_status untuk memantau progres.")]
    public Task<string> StartOcr(
        [Description("Path folder input.")] string inputDirectory,
        [Description("Path folder output. Kosongkan untuk default '<input>/ocr-output'.")] string? outputDirectory = null,
        [Description("Format output: 'json', 'markdown', atau 'both' (default markdown).")] string format = "markdown",
        [Description("DPI 50-300 (default 120).")] int dpi = 120,
        [Description("Concurrency 1-16 (default 12).")] int concurrency = 12,
        [Description("Provider: 'salad', 'runpod', atau 'gputw'. Kosongkan untuk memakai settings.")] string? provider = null,
        [Description("Key GPU (lihat list_providers_gpus). Kosongkan untuk preset Standar provider: SaladCloud sm120-5080, RunPod sm120-pro4000, GPUtw sm89-4090. Cepat: sm120-5090 / sm120-pro4500 / sm120-5090; GPUtw manual: sm120-pro6000.")] string? gpu = null,
        [Description("Tag image Docker tertentu (mis. 'v1.0.8'). Kosongkan untuk otomatis memakai tag terbaru.")] string? imageTag = null,
        [Description("Sertakan subfolder input (default false).")] bool includeSubfolders = false,
        [Description("Harus true untuk mengonfirmasi job berbayar akan dijalankan.")] bool confirm = false,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.StartOcrAsync(new StartOcrArgs
        {
            InputDirectory = inputDirectory,
            OutputDirectory = outputDirectory,
            Format = format,
            Dpi = dpi,
            Concurrency = concurrency,
            Provider = provider,
            Gpu = gpu,
            ImageTag = imageTag,
            IncludeSubfolders = includeSubfolders,
            Confirm = confirm,
        }, cancellationToken));

    [McpServerTool, Description("Lihat status dan progres job OCR berdasarkan job_id.")]
    public Task<string> GetJobStatus(
        [Description("ID job dari start_ocr.")] string jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.GetJobStatusAsync(jobId, cancellationToken));

    [McpServerTool, Description("Hentikan job OCR yang sedang berjalan dan hapus box secara otomatis. Menunggu cleanup sampai 30 detik.")]
    public Task<string> CancelJob(
        [Description("ID job dari start_ocr.")] string jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.CancelJobAsync(jobId, cancellationToken));

    [McpServerTool, Description("Ambil ringkasan akhir job OCR: sukses/gagal, halaman, tabel, durasi, estimasi biaya, dan daftar file.")]
    public Task<string> GetJobSummary(
        [Description("ID job dari start_ocr.")] string jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.GetJobSummaryAsync(jobId, cancellationToken));

    [McpServerTool, Description("Daftar file hasil OCR (relatif terhadap folder output) untuk job yang sudah selesai.")]
    public Task<string> ListResults(
        [Description("ID job dari start_ocr.")] string jobId,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.ListResultsAsync(jobId, cancellationToken));

    [McpServerTool, Description("Baca isi file hasil OCR (.md atau .json) dari folder output job, dengan offset dan batas karakter.")]
    public Task<string> ReadResult(
        [Description("ID job dari start_ocr.")] string jobId,
        [Description("Path relatif file hasil terhadap folder output, mis. 'markdown/a.md' atau 'json/a.json'.")] string relativePath,
        [Description("Offset karakter awal (default 0).")] int offsetChars = 0,
        [Description("Maksimal karakter yang dikembalikan (default 20000, maks 200000).")] int maxChars = 20000,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(() => _service.ReadResultAsync(jobId, relativePath, offsetChars, maxChars, cancellationToken));
}
