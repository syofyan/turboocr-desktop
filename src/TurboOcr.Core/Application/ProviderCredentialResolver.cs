using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;

namespace TurboOcr.Core.Application;

/// <summary>Membangun ProviderCredential dari settings/field UI dengan validasi yang sama untuk Desktop dan MCP.</summary>
public static class ProviderCredentialResolver
{
    public static bool TryBuild(
        ICloudProvider provider,
        AppSettings settings,
        out ProviderCredential credential,
        out string error) =>
        TryBuild(
            provider,
            settings.SaladApiKey,
            settings.SaladOrganization,
            settings.SaladProject,
            settings.SaladCountryCodes,
            settings.SaladPriority,
            settings.RunPodApiKey,
            settings.GpuTwApiKey,
            out credential,
            out error);

    public static bool TryBuild(
        ICloudProvider provider,
        string saladApiKey,
        string saladOrganization,
        string saladProject,
        string saladCountryCodes,
        string saladPriority,
        string runPodApiKey,
        out ProviderCredential credential,
        out string error) =>
        TryBuild(
            provider,
            saladApiKey,
            saladOrganization,
            saladProject,
            saladCountryCodes,
            saladPriority,
            runPodApiKey,
            "",
            out credential,
            out error);

    public static bool TryBuild(
        ICloudProvider provider,
        string saladApiKey,
        string saladOrganization,
        string saladProject,
        string saladCountryCodes,
        string saladPriority,
        string runPodApiKey,
        string gpuTwApiKey,
        out ProviderCredential credential,
        out string error)
    {
        credential = new ProviderCredential();
        error = "";
        if (provider.Key.Equals("salad", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(saladApiKey)) { error = "API key SaladCloud belum diisi."; return false; }
            if (string.IsNullOrWhiteSpace(saladOrganization)) { error = "Organisasi SaladCloud belum diisi."; return false; }
            if (string.IsNullOrWhiteSpace(saladProject)) { error = "Proyek SaladCloud belum diisi."; return false; }
            var (codes, codeError) = CountryCodeList.Parse(saladCountryCodes);
            if (codeError != null) { error = codeError; return false; }
            credential = new ProviderCredential
            {
                ApiKey = saladApiKey.Trim(),
                Organization = saladOrganization.Trim(),
                Project = saladProject.Trim(),
                CountryCodes = codes,
                Priority = string.IsNullOrWhiteSpace(saladPriority) ? "medium" : saladPriority.Trim(),
            };
            return true;
        }
        if (provider.Key.Equals("runpod", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(runPodApiKey)) { error = "API key RunPod belum diisi."; return false; }
            credential = new ProviderCredential { ApiKey = runPodApiKey.Trim() };
            return true;
        }
        if (provider.Key.Equals("gputw", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(gpuTwApiKey)) { error = "API key GPUtw belum diisi."; return false; }
            credential = new ProviderCredential { ApiKey = gpuTwApiKey.Trim() };
            return true;
        }
        error = $"Provider tidak dikenali: {provider.Key}";
        return false;
    }
}
