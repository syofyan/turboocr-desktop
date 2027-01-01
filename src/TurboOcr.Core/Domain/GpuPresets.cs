namespace TurboOcr.Core.Domain;

/// <summary>Mapping preset GPU per provider; dipakai bersama Desktop dan MCP.</summary>
public static class GpuPresets
{
    public const string SaladStandarKey = "sm120-5080";
    public const string SaladCepatKey = "sm120-5090";
    public const string RunPodStandarKey = "sm120-pro4000";
    public const string RunPodCepatKey = "sm120-pro4500";
    public const string SaladPresetPriority = "medium";

    public static string StandarKey(string providerKey) =>
        providerKey.Equals("runpod", StringComparison.OrdinalIgnoreCase) ? RunPodStandarKey : SaladStandarKey;

    public static string CepatKey(string providerKey) =>
        providerKey.Equals("runpod", StringComparison.OrdinalIgnoreCase) ? RunPodCepatKey : SaladCepatKey;
}
