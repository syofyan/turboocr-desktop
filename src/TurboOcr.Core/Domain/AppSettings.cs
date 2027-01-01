namespace TurboOcr.Core.Domain;

public sealed class AppSettings
{
    public string ProviderKey { get; set; } = "salad";

    public string RunPodApiKey { get; set; } = "";
    public string GpuTwApiKey { get; set; } = "";

    // SaladCloud: apiKey + org + project + daftar negara yang diizinkan.
    public string SaladApiKey { get; set; } = "";
    public string SaladOrganization { get; set; } = "";
    public string SaladProject { get; set; } = "default";
    public string SaladCountryCodes { get; set; } = CountryCodeList.Default;
    public string SaladPriority { get; set; } = "medium";

    public string ImageTag { get; set; } = ImageCatalog.FallbackTag;
    public string ComputeOptionKey { get; set; } = "sm120-5090";

    public string InputDirectory { get; set; } = "";
    public string OutputDirectory { get; set; } = "";
    public bool IncludeSubfolders { get; set; }
    /// <summary>"json" | "markdown" | "both".</summary>
    public string OutputFormat { get; set; } = "markdown";
    public int Dpi { get; set; } = 120;
    public int Concurrency { get; set; } = 12;
}
