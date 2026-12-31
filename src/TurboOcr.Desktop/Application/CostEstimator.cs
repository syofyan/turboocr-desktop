using System.Globalization;

namespace TurboOcr.Desktop.Application;

/// <summary>Estimasi biaya charging box berdasarkan tarif per jam × durasi billing.</summary>
public static class CostEstimator
{
    public static double EstimateUsd(double pricePerHour, TimeSpan billingDuration)
    {
        if (pricePerHour <= 0 || billingDuration <= TimeSpan.Zero) return 0;
        return pricePerHour * billingDuration.TotalHours;
    }

    public static string FormatUsd(double usd)
    {
        if (usd <= 0) return "$0.00";
        return usd < 0.01
            ? usd.ToString("$0.0000", CultureInfo.InvariantCulture)
            : usd.ToString("$0.00", CultureInfo.InvariantCulture);
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }
}
