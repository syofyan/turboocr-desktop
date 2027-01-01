using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Infrastructure.DockerHub;
using TurboOcr.Core.Infrastructure.GpuTw;
using TurboOcr.Core.Infrastructure.Ocr;
using TurboOcr.Core.Infrastructure.RunPod;
using TurboOcr.Core.Infrastructure.Salad;
using TurboOcr.Core.Infrastructure.Storage;
using TurboOcr.Mcp;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

var settingsPath = Environment.GetEnvironmentVariable("TURBOOCR_SETTINGS_PATH");
ISettingsStore settingsStore = string.IsNullOrWhiteSpace(settingsPath)
    ? new JsonSettingsStore(JsonSettingsStore.DefaultPath())
    : new JsonSettingsStore(settingsPath);

using var apiHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
using var dockerHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
using var ocrHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
ICloudProvider[] providers =
{
    new SaladCloudProvider(apiHttp),
    new RunPodProvider(apiHttp),
    new GpuTwProvider(apiHttp),
};
var tags = new DockerHubTagService(dockerHttp);
var jobService = new OcrJobService(new TurboOcrClientFactory(ocrHttp, new TurboOcrClientOptions()));
var mcpService = new OcrMcpService(settingsStore, providers, tags, jobService);

builder.Services.AddSingleton(mcpService);
builder.Services.AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<OcrTools>();

var app = builder.Build();
try
{
    using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var cleanupMessage = await mcpService.CleanupOrphanAsync(cleanupCts.Token).ConfigureAwait(false);
    if (!string.IsNullOrWhiteSpace(cleanupMessage))
        Console.Error.WriteLine("[turboocr-mcp] " + cleanupMessage);
}
catch (Exception ex)
{
    Console.Error.WriteLine("[turboocr-mcp] orphan cleanup error: " + ex.Message);
}
await app.RunAsync().ConfigureAwait(false);
