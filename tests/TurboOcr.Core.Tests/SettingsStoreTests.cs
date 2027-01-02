using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.Storage;
using Xunit;

namespace TurboOcr.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsAllSettings()
    {
        var path = Path.Combine(_root, "nested", AppDataPaths.SettingsFileName);
        var store = new JsonSettingsStore(path);
        var settings = new AppSettings
        {
            ProviderKey = "runpod",
            RunPodApiKey = "rp-secret",
            GpuTwApiKey = "gt-secret",
            SaladApiKey = "salad-secret",
            SaladOrganization = "my-org",
            SaladProject = "proj",
            SaladCountryCodes = "US, JP",
            SaladPriority = "medium",
            ImageTag = "v1.0.3",
            ComputeOptionKey = "sm89-4090",
            InputDirectory = "/tmp/in",
            OutputDirectory = "/tmp/out",
            IncludeSubfolders = true,
            OutputFormat = "markdown",
            Dpi = 150,
            Concurrency = 8,
        };

        store.Save(settings);
        var loaded = store.Load();

        Assert.Equal("runpod", loaded.ProviderKey);
        Assert.Equal("rp-secret", loaded.RunPodApiKey);
        Assert.Equal("gt-secret", loaded.GpuTwApiKey);
        Assert.Equal("salad-secret", loaded.SaladApiKey);
        Assert.Equal("my-org", loaded.SaladOrganization);
        Assert.Equal("proj", loaded.SaladProject);
        Assert.Equal("US, JP", loaded.SaladCountryCodes);
        Assert.Equal("medium", loaded.SaladPriority);
        Assert.Equal("v1.0.3", loaded.ImageTag);
        Assert.Equal("sm89-4090", loaded.ComputeOptionKey);
        Assert.Equal("/tmp/in", loaded.InputDirectory);
        Assert.Equal("/tmp/out", loaded.OutputDirectory);
        Assert.True(loaded.IncludeSubfolders);
        Assert.Equal("markdown", loaded.OutputFormat);
        Assert.Equal(150, loaded.Dpi);
        Assert.Equal(8, loaded.Concurrency);
    }

    [Fact]
    public void Save_WritesCamelCaseJson_AndRestrictsFilePermissionsOnUnix()
    {
        var path = Path.Combine(_root, AppDataPaths.SettingsFileName);
        var store = new JsonSettingsStore(path);

        store.Save(new AppSettings { SaladApiKey = "do-not-leak" });

        var json = File.ReadAllText(path);
        Assert.Contains("\"saladApiKey\"", json);
        Assert.StartsWith("{", json); // tanpa BOM
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }
    }

    [Fact]
    public void Save_Overwrite_ReplacesContentWithoutLeavingTempFiles()
    {
        var path = Path.Combine(_root, AppDataPaths.SettingsFileName);
        var store = new JsonSettingsStore(path);

        store.Save(new AppSettings { SaladApiKey = "first-key" });
        store.Save(new AppSettings { SaladApiKey = "second-key" });

        Assert.Equal("second-key", store.Load().SaladApiKey);
        Assert.Equal(new[] { path }, Directory.GetFiles(_root));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var store = new JsonSettingsStore(Path.Combine(_root, "missing.json"));

        var loaded = store.Load();

        Assert.Equal("salad", loaded.ProviderKey);
        Assert.Equal("v1.0.8", loaded.ImageTag);
        Assert.Equal(120, loaded.Dpi);
        Assert.Equal(12, loaded.Concurrency);
    }

    [Fact]
    public void Load_CorruptJson_ReturnsDefaultsWithoutThrowing()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "corrupt.json");
        File.WriteAllText(path, "{ not valid json");

        var loaded = new JsonSettingsStore(path).Load();

        Assert.Equal("v1.0.8", loaded.ImageTag);
    }

    [Fact]
    public void AppDataPaths_UsesProvidedRootForSettingsFile()
    {
        Assert.Equal(
            Path.Combine(_root, "turboocr.desktop.json"),
            AppDataPaths.SettingsFilePath(_root));
        Assert.False(string.IsNullOrWhiteSpace(AppDataPaths.UserDataRoot()));
        Assert.Contains("turboocr", AppDataPaths.SettingsFilePath(_root), StringComparison.OrdinalIgnoreCase);
    }
}
