using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Application.Ports;

/// <summary>
/// Port untuk provider GPU cloud (SaladCloud, RunPod, ...).
/// Semua detail API provider terisolasi di adapter Infrastructure.
/// </summary>
public interface ICloudProvider
{
    string Key { get; }
    string DisplayName { get; }
    /// <summary>True bila provider menagih sejak create/start request (termasuk pull image), seperti RunPod.</summary>
    bool BillsFromRequestStart { get; }
    IReadOnlyList<ComputeOption> ComputeOptions { get; }

    Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default);
    Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default);
    Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default);
    Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default);
    Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default);
    Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default);
    /// <summary>
    /// Hapus langsung resource box (SaladCloud: DELETE container group; RunPod: DELETE pod).
    /// Dipakai seragam oleh auto-stop di OcrJobService setelah batch/error/cancel.
    /// </summary>
    Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default);

    /// <summary>
    /// Waktu container mulai berjalan (state Starting/Running) untuk provider yang baru
    /// menagih sejak container mulai (mis. SaladCloud). Null bila belum/tidak tersedia.
    /// Provider yang menagih sejak request dibuat (RunPod) tidak memerlukan ini.
    /// </summary>
    Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default);

    /// <summary>
    /// Billing ledger aktual untuk workspace/instance jika provider menyediakannya
    /// (mis. GPUtw GET /instances/{id}/runs). Null bila provider tidak mendukung / data belum tersedia;
    /// pemanggil lalu memakai estimasi lokal.
    /// </summary>
    Task<WorkspaceBilling?> GetBillingAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
        Task.FromResult<WorkspaceBilling?>(null);

    /// <summary>
    /// True bila box masih memiliki instance aktif (allocating/downloading/creating/running/starting).
    /// False bila tidak ada instance aktif; null bila status tidak dapat ditentukan.
    /// Dipakai untuk mendeteksi kegagalan startup lebih cepat dari status container group.
    /// </summary>
    Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default);

    /// <summary>Env yang di-inject ke box (mis. TURBOOCR_API_KEY).</summary>
    Dictionary<string, string> BuildEnvironment(string boxApiKey);

    /// <summary>Header auth yang dibutuhkan untuk mengakses proxy box (selain API key TurboOCR).</summary>
    Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential);
}
