using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Infrastructure.DockerHub;
using TurboOcr.Core.Infrastructure.GpuTw;
using TurboOcr.Core.Infrastructure.Ocr;
using TurboOcr.Desktop.Infrastructure.Platform;
using TurboOcr.Core.Infrastructure.RunPod;
using TurboOcr.Core.Infrastructure.Salad;
using TurboOcr.Core.Infrastructure.Storage;
using TurboOcr.Desktop.ViewModels;
using TurboOcr.Desktop.Views;
using AvaloniaApplication = Avalonia.Application;

namespace TurboOcr.Desktop;

public partial class App : AvaloniaApplication
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var apiHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
            var dockerHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var ocrHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

            ICloudProvider[] providers =
            {
                new SaladCloudProvider(apiHttp),
                new RunPodProvider(apiHttp),
                new GpuTwProvider(apiHttp),
            };
            var settingsStore = new JsonSettingsStore(JsonSettingsStore.DefaultPath());
            var tagService = new DockerHubTagService(dockerHttp);
            var folderPicker = new AvaloniaFolderPicker();
            var clientFactory = new TurboOcrClientFactory(ocrHttp, new TurboOcrClientOptions());
            var jobService = new OcrJobService(clientFactory);
            var confirmDialog = new AvaloniaConfirmDialog();
            var folderOpener = new ShellFolderOpener();

            var vm = new MainViewModel(settingsStore, providers, tagService, folderPicker, jobService, confirmDialog, folderOpener);
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            // Ambil tag terbaru dari Docker Hub saat startup agar image terbaru otomatis terpilih.
            vm.RefreshTagsCommand.Execute(null);
            // Jika kredensial provider sudah tersimpan, langsung ambil harga & stok live.
            vm.RefreshPricingIfCredentialsAvailable();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
