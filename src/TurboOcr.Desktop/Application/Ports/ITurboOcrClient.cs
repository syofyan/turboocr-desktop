using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.Application.Ports;

/// <summary>Port klien HTTP ke box TurboOCR (kontrak /health/* dan /ocr/pdf).</summary>
public interface ITurboOcrClient
{
    Task<bool> CheckLiveAsync(CancellationToken ct = default);
    Task<bool> CheckReadyAsync(CancellationToken ct = default);
    Task<OcrJsonResult> RecognizeJsonAsync(string pdfPath, int dpi, CancellationToken ct = default);
    Task<OcrMarkdownResult> RecognizeMarkdownAsync(string pdfPath, int dpi, CancellationToken ct = default);
    Task<OcrJsonResult> RecognizeImageJsonAsync(string imagePath, CancellationToken ct = default);
    Task<OcrMarkdownResult> RecognizeImageMarkdownAsync(string imagePath, CancellationToken ct = default);
}

public interface ITurboOcrClientFactory
{
    ITurboOcrClient Create(string baseUrl, string apiKey, IReadOnlyDictionary<string, string>? extraHeaders = null);
}

public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}

public interface IFolderPicker
{
    Task<string?> PickFolderAsync(string title, string? initialDirectory = null);
}
