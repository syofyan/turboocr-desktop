using TurboOcr.Core.Domain;
using Xunit;

namespace TurboOcr.Core.Tests;

public class DomainTests
{
    [Fact]
    public void CountryCodeList_Parse_NormalizesDeduplicatesAndValidates()
    {
        var (codes, error) = CountryCodeList.Parse(" us, jp; US \n de ");

        Assert.Null(error);
        Assert.Equal(new[] { "US", "JP", "DE" }, codes);
    }

    [Fact]
    public void CountryCodeList_Parse_RejectsInvalidCode()
    {
        var (codes, error) = CountryCodeList.Parse("US, USA");

        Assert.Empty(codes);
        Assert.NotNull(error);
        Assert.Contains("USA", error);
    }

    [Fact]
    public void AppSettings_Defaults_MatchProductDecisions()
    {
        var s = new AppSettings();

        Assert.Equal("salad", s.ProviderKey);
        Assert.Equal("v1.0.7", s.ImageTag);
        Assert.Equal(120, s.Dpi);
        Assert.Equal(12, s.Concurrency);
        Assert.Equal("markdown", s.OutputFormat);
        Assert.False(s.IncludeSubfolders);
        Assert.Equal("default", s.SaladProject);
        Assert.Equal("medium", s.SaladPriority);
        Assert.Equal("", s.GpuTwApiKey);
    }

    [Fact]
    public void GpuPresets_GpuTw_Uses4090StandarAnd5090Cepat()
    {
        Assert.Equal("sm89-4090", GpuPresets.StandarKey("gputw"));
        Assert.Equal("sm120-5090", GpuPresets.CepatKey("gputw"));
        Assert.Equal("sm120-5080", GpuPresets.StandarKey("salad"));
        Assert.Equal("sm120-5090", GpuPresets.CepatKey("salad"));
        Assert.Equal("sm120-pro4000", GpuPresets.StandarKey("runpod"));
        Assert.Equal("sm120-pro4500", GpuPresets.CepatKey("runpod"));
    }

    [Theory]
    [InlineData("json", OutputFormat.Json)]
    [InlineData("markdown", OutputFormat.Markdown)]
    [InlineData("BOTH", OutputFormat.Both)]
    [InlineData("unknown", OutputFormat.Markdown)]
    [InlineData(null, OutputFormat.Markdown)]
    public void OutputFormats_Parse_FallsBackToMarkdown(string? raw, OutputFormat expected)
    {
        Assert.Equal(expected, OutputFormats.Parse(raw));
    }

    [Fact]
    public void AppSettings_DefaultOutputFormat_ParsesToMarkdown()
    {
        Assert.Equal(OutputFormat.Markdown, OutputFormats.Parse(new AppSettings().OutputFormat));
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(12, 2)]
    [InlineData(16, 2)]
    [InlineData(24, 3)]
    [InlineData(32, 4)]
    [InlineData(48, 4)]
    public void PipelinePool_MapsVramToPoolSize(int vramGb, int expectedPool)
    {
        Assert.Equal(expectedPool, PipelinePool.ForVramGb(vramGb));
        Assert.Equal(expectedPool, new ComputeOption { VramGb = vramGb }.PipelinePoolSize);
    }

    [Fact]
    public void ImageCatalog_Default_RecommendsV106WithBuildRef()
    {
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.7", ImageCatalog.BuildImageRef("v1.0.7"));
        Assert.NotEmpty(ImageCatalog.FallbackTags);
        Assert.Contains(ImageCatalog.FallbackTags, t => t.Name == ImageCatalog.FallbackTag);
    }

    [Fact]
    public void ImageCatalog_BuildImageRef_RejectsUnsafeTag()
    {
        Assert.Throws<ArgumentException>(() => ImageCatalog.BuildImageRef("v1.0.4; rm -rf /"));
    }
}
