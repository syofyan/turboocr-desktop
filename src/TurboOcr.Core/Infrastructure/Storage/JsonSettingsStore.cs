using System.Text.Json;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Infrastructure.Storage;

/// <summary>
/// Penyimpanan settings lokal (termasuk API key provider) dalam JSON di folder aplikasi.
/// File permission ketat (0600 di Unix) dan tidak pernah ditulis ke log.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string FilePath { get; }

    public JsonSettingsStore(string filePath)
    {
        FilePath = filePath;
    }

    public static string DefaultPath() => AppDataPaths.SettingsFilePath();

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new AppSettings();
            var raw = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(raw, JsonOptions);
            return loaded ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        AtomicFile.WriteAllText(
            FilePath,
            JsonSerializer.Serialize(settings, JsonOptions),
            restrictPermissions: true);
    }
}
