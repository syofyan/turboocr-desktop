using System.Net;
using TurboOcr.Desktop.Infrastructure.DockerHub;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class ImageTagServiceTests
{
    const string HubJson = """
    {"count":8,"next":null,"results":[
      {"name":"latest","last_updated":"2026-12-30T20:00:00Z","digest":"sha256:latest"},
      {"name":"v1.0.3","last_updated":"2026-12-30T13:34:11Z","digest":"sha256:aaa","images":[{"digest":"sha256:bbb"}]},
      {"name":"v1.0.4","last_updated":"2026-12-30T15:48:25Z","digest":"sha256:ccc"},
      {"name":"v1.0.5","last_updated":"2026-12-31T12:30:12Z","digest":"sha256:eee"},
      {"name":"v1.0.5-beta","last_updated":"2026-12-30T18:00:00Z","digest":"sha256:beta"},
      {"name":"v1.0.0","last_updated":"2026-12-20T00:00:00Z","digest":"sha256:old"},
      {"name":"v1.0.2","last_updated":"2026-12-30T09:36:40Z","digest":"sha256:ddd"}
    ]}
    """;

    [Fact]
    public async Task GetTags_FiltersSemverSortsDescendingLimitsToThreeAndMarksRecommended()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json(HubJson));
        var service = new DockerHubTagService(new HttpClient(http));

        var catalog = await service.GetTagsAsync();

        Assert.False(catalog.UsedFallback);
        Assert.Equal(new[] { "v1.0.5", "v1.0.4", "v1.0.3" }, catalog.Tags.Select(t => t.Name));
        Assert.Equal(3, catalog.Tags.Count);
        var rec = catalog.Tags.Single(t => t.Name == "v1.0.4");
        Assert.True(rec.IsRecommended);
        Assert.Equal("v1.0.4 (direkomendasikan)", rec.DisplayName);
        Assert.Equal("sha256:ccc", rec.Digest);
        Assert.Equal(DateTimeOffset.Parse("2026-12-30T15:48:25Z"), rec.LastUpdatedUtc);
        Assert.Equal("", catalog.Tags.Single(t => t.Name == "v1.0.3").Warning);
        Assert.Equal(
            "https://hub.docker.com/v2/repositories/kapteng/dtractor-turboocr/tags?page_size=100&ordering=last_updated",
            http.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task GetTags_OldTagWarningStillAppliesWhenTagIsInTopThree()
    {
        const string json = """
        {"results":[
          {"name":"v1.0.1","digest":"sha256:a"},
          {"name":"v1.0.0","digest":"sha256:b"},
          {"name":"v1.0.2","digest":"sha256:c"}
        ]}
        """;
        var http = new FakeHttp((_, _) => FakeHttp.Json(json));
        var service = new DockerHubTagService(new HttpClient(http));

        var catalog = await service.GetTagsAsync();

        Assert.Equal(new[] { "v1.0.2", "v1.0.1", "v1.0.0" }, catalog.Tags.Select(t => t.Name));
        Assert.Contains("v1.0.0", catalog.Tags.Single(t => t.Name == "v1.0.0").Warning);
    }

    [Fact]
    public async Task GetTags_SmallerVersionWithNewerUpdate_StillSortedBySemver()
    {
        const string json = """
        {"results":[
          {"name":"v1.0.4","last_updated":"2026-12-31T00:00:00Z"},
          {"name":"v1.0.10","last_updated":"2026-01-01T00:00:00Z"}
        ]}
        """;
        var http = new FakeHttp((_, _) => FakeHttp.Json(json));
        var service = new DockerHubTagService(new HttpClient(http));

        var catalog = await service.GetTagsAsync();

        Assert.Equal(new[] { "v1.0.10", "v1.0.4" }, catalog.Tags.Select(t => t.Name));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task GetTags_HttpFailure_ReturnsFallbackCatalog(HttpStatusCode status)
    {
        var http = new FakeHttp((_, _) => FakeHttp.Text("err", status));
        var service = new DockerHubTagService(new HttpClient(http));

        var catalog = await service.GetTagsAsync();

        Assert.True(catalog.UsedFallback);
        Assert.Contains("v1.0.4", catalog.Tags.Select(t => t.Name));
        Assert.Contains(catalog.Tags, t => t.IsRecommended);
        Assert.False(string.IsNullOrWhiteSpace(catalog.Error));
    }

    [Fact]
    public async Task GetTags_NetworkFailure_ReturnsFallbackCatalog()
    {
        var http = new FakeHttp((_, _) => throw new HttpRequestException("offline"));
        var service = new DockerHubTagService(new HttpClient(http));

        var catalog = await service.GetTagsAsync();

        Assert.True(catalog.UsedFallback);
        Assert.Contains(catalog.Tags, t => t.Name == "v1.0.4" && t.IsRecommended);
    }

    [Fact]
    public async Task GetTags_EmptyOrNoSemver_ReturnsFallbackCatalog()
    {
        var http = new FakeHttp((_, _) => FakeHttp.Json("{\"results\":[{\"name\":\"latest\"}]}"));
        var service = new DockerHubTagService(new HttpClient(http));

        var catalog = await service.GetTagsAsync();

        Assert.True(catalog.UsedFallback);
        Assert.Contains("v1.0.4", catalog.Tags.Select(t => t.Name));
    }
}
