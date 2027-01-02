using System.Text.Json;
using TurboOcr.Core.Infrastructure.Storage;

namespace TurboOcr.Mcp;

public sealed class JobStateRecord
{
    public string JobId { get; set; } = "";
    public string ProviderKey { get; set; } = "";
    public string WorkspaceId { get; set; } = "";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>State job aktif yang dipersist agar box orphan bisa dibersihkan saat MCP dijalankan ulang.</summary>
public sealed class JobStateStore
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string FilePath { get; }

    public JobStateStore(string filePath) => FilePath = filePath;

    public JobStateRecord? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize<JobStateRecord>(File.ReadAllText(FilePath), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Save(JobStateRecord record)
    {
        Write(record);
    }

    public void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch
        {
            // best effort
        }
    }

    void Write(JobStateRecord record)
    {
        try
        {
            AtomicFile.WriteAllText(
                FilePath,
                JsonSerializer.Serialize(record, JsonOptions),
                restrictPermissions: true);
        }
        catch
        {
            // State file best-effort; jangan gagalkan job.
        }
    }
}
