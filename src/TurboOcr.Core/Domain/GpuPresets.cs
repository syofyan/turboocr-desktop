namespace TurboOcr.Core.Domain;

/// <summary>Mapping preset GPU per provider; dipakai bersama Desktop dan MCP.</summary>
public static class GpuPresets
{
    public const string SaladStandarKey = "sm120-5080";
    public const string SaladCepatKey = "sm120-5090";
    public const string RunPodStandarKey = "sm120-pro4000";
    public const string RunPodCepatKey = "sm120-pro4500";
    public const string GpuTwStandarKey = "sm89-4090";
    public const string GpuTwCepatKey = "sm120-5090";
    public const string SaladPresetPriority = "medium";

    public static string StandarKey(string providerKey) =>
        providerKey.ToLowerInvariant() switch
        {
            "runpod" => RunPodStandarKey,
            "gputw" => GpuTwStandarKey,
            _ => SaladStandarKey,
        };

    public static string CepatKey(string providerKey) =>
        providerKey.ToLowerInvariant() switch
        {
            "runpod" => RunPodCepatKey,
            "gputw" => GpuTwCepatKey,
            _ => SaladCepatKey,
        };
}
