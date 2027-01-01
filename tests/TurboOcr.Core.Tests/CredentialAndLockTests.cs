using TurboOcr.Core.Application;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.GpuTw;
using TurboOcr.Core.Infrastructure.RunPod;
using TurboOcr.Core.Infrastructure.Salad;
using TurboOcr.Core.Infrastructure.Storage;
using Xunit;

namespace TurboOcr.Core.Tests;

public class CredentialAndLockTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-core-{Guid.NewGuid():N}");

    public CredentialAndLockTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void JobLock_IsExclusive_AndReusableAfterDispose()
    {
        var path = Path.Combine(_root, "job.lock");
        var first = JobLock.TryAcquire(path);
        Assert.NotNull(first);
        Assert.Null(JobLock.TryAcquire(path));
        first!.Dispose();
        var second = JobLock.TryAcquire(path);
        Assert.NotNull(second);
        second!.Dispose();
    }

    [Fact]
    public void ProviderCredentialResolver_BuildsSaladAndRunPodCredentials()
    {
        var salad = new SaladCloudProvider(new HttpClient(), "https://api.salad.com/api/public");
        var settings = new AppSettings
        {
            SaladApiKey = "  salad-key  ",
            SaladOrganization = " my-org ",
            SaladProject = "default",
            SaladCountryCodes = "us, jp",
            SaladPriority = "low",
        };
        Assert.True(ProviderCredentialResolver.TryBuild(salad, settings, out var sc, out var err));
        Assert.Equal("", err);
        Assert.Equal("salad-key", sc.ApiKey);
        Assert.Equal("my-org", sc.Organization);
        Assert.Equal(new[] { "US", "JP" }, sc.CountryCodes);
        Assert.Equal("low", sc.Priority);

        var runpod = new RunPodProvider(new HttpClient(), "https://rest.runpod.io/v1");
        var rpSettings = new AppSettings { RunPodApiKey = " rp-key " };
        Assert.True(ProviderCredentialResolver.TryBuild(runpod, rpSettings, out var rc, out _));
        Assert.Equal("rp-key", rc.ApiKey);

        var gputw = new GpuTwProvider(new HttpClient(), "https://gputw.ai/api");
        var gtSettings = new AppSettings { GpuTwApiKey = " gt-key " };
        Assert.True(ProviderCredentialResolver.TryBuild(gputw, gtSettings, out var gc, out var gtErr));
        Assert.Equal("", gtErr);
        Assert.Equal("gt-key", gc.ApiKey);
    }

    [Fact]
    public void ProviderCredentialResolver_RejectsMissingAndInvalidFields()
    {
        var salad = new SaladCloudProvider(new HttpClient(), "https://api.salad.com/api/public");
        Assert.False(ProviderCredentialResolver.TryBuild(salad, new AppSettings(), out _, out var err1));
        Assert.Contains("API key SaladCloud", err1);

        var badCodes = new AppSettings { SaladApiKey = "k", SaladOrganization = "o", SaladCountryCodes = "USA" };
        Assert.False(ProviderCredentialResolver.TryBuild(salad, badCodes, out _, out var err2));
        Assert.Contains("USA", err2);

        var runpod = new RunPodProvider(new HttpClient(), "https://rest.runpod.io/v1");
        Assert.False(ProviderCredentialResolver.TryBuild(runpod, new AppSettings(), out _, out var err3));
        Assert.Contains("API key RunPod", err3);

        var gputw = new GpuTwProvider(new HttpClient(), "https://gputw.ai/api");
        Assert.False(ProviderCredentialResolver.TryBuild(gputw, new AppSettings(), out _, out var err4));
        Assert.Contains("API key GPUtw", err4);
    }
}
