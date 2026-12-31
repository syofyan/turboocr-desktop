using TurboOcr.Desktop.Application;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class CostEstimatorTests
{
    [Fact]
    public void EstimateUsd_UsesHourlyRateTimesBillingDuration()
    {
        var cost = CostEstimator.EstimateUsd(0.37, TimeSpan.FromMinutes(5));
        Assert.Equal(0.37 * 5.0 / 60.0, cost, 6);
    }

    [Fact]
    public void EstimateUsd_BenchmarkProcessingTime_IsFractionOfCent()
    {
        var cost = CostEstimator.EstimateUsd(0.37, TimeSpan.FromSeconds(44));
        Assert.InRange(cost, 0.004, 0.005);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(0.37, 0)]
    [InlineData(0.37, -5)]
    public void EstimateUsd_NonPositiveInputs_ReturnZero(double price, double seconds)
    {
        Assert.Equal(0, CostEstimator.EstimateUsd(price, TimeSpan.FromSeconds(seconds)));
    }

    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(0.0045, "$0.0045")]
    [InlineData(0.05, "$0.05")]
    [InlineData(1.234, "$1.23")]
    public void FormatUsd_ShowsFourDecimalsForSubCentAmounts(double usd, string expected)
    {
        Assert.Equal(expected, CostEstimator.FormatUsd(usd));
    }
}
