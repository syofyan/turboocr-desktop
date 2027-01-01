namespace TurboOcr.Core.Infrastructure.Storage;

/// <summary>Lokasi data user yang writable lintas OS (settings lokal).</summary>
public static class AppDataPaths
{
    public const string AppFolderName = "TurboOcrDesktop";
    public const string SettingsFileName = "turboocr.desktop.json";

    public static string UserDataRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
                appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(appData, AppFolderName);
        }
        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", AppFolderName);
        }
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var configRoot = !string.IsNullOrWhiteSpace(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configRoot, "turboocr-desktop");
    }

    public static string SettingsFilePath(string? userDataRoot = null) =>
        Path.Combine(userDataRoot ?? UserDataRoot(), SettingsFileName);

    public static string JobLockFilePath(string? userDataRoot = null) =>
        Path.Combine(userDataRoot ?? UserDataRoot(), "ocr-job.lock");

    public static string McpJobStateFilePath(string? userDataRoot = null) =>
        Path.Combine(userDataRoot ?? UserDataRoot(), "mcp-job-state.json");
}
