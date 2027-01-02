using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.Storage;
using TurboOcr.Desktop.Application.Ports;
using TurboOcr.Desktop.ViewModels;
using TurboOcr.TestSupport;
using Xunit;

namespace TurboOcr.Desktop.Tests;

public class MainViewModelTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), $"turbo-ocr-vm-{Guid.NewGuid():N}");
    readonly string _input;
    readonly string _output;

    public MainViewModelTests()
    {
        _input = Path.Combine(_root, "in");
        _output = Path.Combine(_root, "out");
        Directory.CreateDirectory(_input);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    void AddPdf(string name = "a.pdf", string content = "%PDF-1.4\n<< /Type /Page >>\n") =>
        File.WriteAllText(Path.Combine(_input, name), content);

    sealed class VmFakeProvider : ICloudProvider
    {
        public VmFakeProvider(string key, string display, params ComputeOption[] options)
        {
            Key = key;
            DisplayName = display;
            ComputeOptions = options.Length > 0 ? options : new[]
            {
                new ComputeOption { Key = "sm120-5060ti", Title = "RTX 5060 Ti", Subtitle = "16 GB VRAM", VramGb = 16, PricePerHour = 0.10, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm120-5070ti", Title = "RTX 5070 Ti", Subtitle = "16 GB VRAM", VramGb = 16, PricePerHour = 0.16, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm120-5080", Title = "RTX 5080", Subtitle = "16 GB VRAM", VramGb = 16, PricePerHour = 0.21, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm120-5090", Title = "RTX 5090", Subtitle = "32 GB VRAM", VramGb = 32, PricePerHour = 0.37, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm89-4060ti", Title = "RTX 4060 Ti", Subtitle = "16 GB VRAM", VramGb = 16, PricePerHour = 0.10, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm89-4070ti-super", Title = "RTX 4070 Ti Super", Subtitle = "16 GB VRAM", VramGb = 16, PricePerHour = 0.14, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm89-4080", Title = "RTX 4080", Subtitle = "16 GB VRAM", VramGb = 16, PricePerHour = 0.16, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
                new ComputeOption { Key = "sm89-4090", Title = "RTX 4090", Subtitle = "24 GB VRAM", VramGb = 24, PricePerHour = 0.25, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
            };
        }
        public string Key { get; }
        public string DisplayName { get; }
        public bool BillsFromRequestStart => true;
        public Task<DateTimeOffset?> GetContainerStartedAtUtcAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task<bool?> HasActiveInstanceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<bool?>(true);
        public IReadOnlyList<ComputeOption> ComputeOptions { get; }
        public int CreateCalls { get; private set; }
        public int ValidateCalls { get; private set; }
        public WorkspaceBilling? ActualBilling { get; set; }
        public Task<WorkspaceBilling?> GetBillingAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult(ActualBilling);
        public Exception? ValidateException { get; set; }
        public int PricingCalls { get; private set; }
        public IReadOnlyList<ComputePriceQuote> PricingQuotes { get; set; } = Array.Empty<ComputePriceQuote>();
        public Exception? PricingException { get; set; }
        public Task<IReadOnlyList<ComputePriceQuote>> GetLivePricingAsync(ProviderCredential credential, CancellationToken ct = default)
        {
            PricingCalls++;
            if (PricingException != null) throw PricingException;
            return Task.FromResult(PricingQuotes);
        }
        public List<WorkspaceSpec> Specs { get; } = new();
        public List<string> Terminated { get; } = new();
        public List<string> Stopped { get; } = new();

        public Task ValidateCredentialsAsync(ProviderCredential credential, CancellationToken ct = default)
        {
            ValidateCalls++;
            if (ValidateException != null) throw ValidateException;
            return Task.CompletedTask;
        }

        public Task<CloudWorkspace> CreateWorkspaceAsync(ProviderCredential credential, WorkspaceSpec spec, CancellationToken ct = default)
        {
            CreateCalls++;
            Specs.Add(spec);
            return Task.FromResult(new CloudWorkspace
            {
                Id = "box-1",
                Name = spec.Name,
                ProviderKey = Key,
                Status = WorkspaceStatus.Running,
                ProxyBaseUrl = "https://box.example",
                Image = spec.Image,
                ComputeOptionKey = spec.ComputeOptionKey,
            });
        }

        public Task<CloudWorkspace?> GetWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<CloudWorkspace?>(new CloudWorkspace
            {
                Id = workspaceId,
                ProviderKey = Key,
                Status = WorkspaceStatus.Running,
                ProxyBaseUrl = "https://box.example",
            });
        public Task StartWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            Stopped.Add(workspaceId);
            return Task.CompletedTask;
        }
        public Task TerminateWorkspaceAsync(ProviderCredential credential, string workspaceId, CancellationToken ct = default)
        {
            Terminated.Add(workspaceId);
            return Task.CompletedTask;
        }
        public Dictionary<string, string> BuildEnvironment(string boxApiKey) => new() { ["TURBOOCR_API_KEY"] = boxApiKey };
        public Dictionary<string, string> BuildProxyHeaders(ProviderCredential credential) => new();
    }

    sealed class VmFakeClient : ITurboOcrClient
    {
        public Func<CancellationToken, Task<bool>>? ReadyHandler { get; set; }
        public TaskCompletionSource ReadyCalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<string, int, CancellationToken, Task<OcrJsonResult>>? JsonHandler { get; set; }
        public Func<string, int, CancellationToken, Task<OcrMarkdownResult>>? MarkdownHandler { get; set; }

        public Task<bool> CheckLiveAsync(CancellationToken ct = default) => Task.FromResult(true);

        public async Task<bool> CheckReadyAsync(CancellationToken ct = default)
        {
            ReadyCalled.TrySetResult();
            if (ReadyHandler != null) return await ReadyHandler(ct);
            return true;
        }

        public Task<OcrJsonResult> RecognizeJsonAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
            JsonHandler != null
                ? JsonHandler(pdfPath, dpi, ct)
                : Task.FromResult(new OcrJsonResult("{\"pages\":[{\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1));

        public Task<OcrMarkdownResult> RecognizeMarkdownAsync(string pdfPath, int dpi, CancellationToken ct = default) =>
            MarkdownHandler != null
                ? MarkdownHandler(pdfPath, dpi, ct)
                : Task.FromResult(new OcrMarkdownResult("<table></table>\n", new[] { "<table></table>" }, 1, 1));

        public Task<OcrJsonResult> RecognizeImageJsonAsync(string imagePath, CancellationToken ct = default) =>
            RecognizeJsonAsync(imagePath, 0, ct);

        public Task<OcrMarkdownResult> RecognizeImageMarkdownAsync(string imagePath, CancellationToken ct = default) =>
            RecognizeMarkdownAsync(imagePath, 0, ct);
    }

    sealed class VmFakeFactory : ITurboOcrClientFactory
    {
        public VmFakeClient Client { get; } = new();
        public List<(string BaseUrl, string ApiKey)> Created { get; } = new();
        public ITurboOcrClient Create(string baseUrl, string apiKey, IReadOnlyDictionary<string, string>? extraHeaders = null)
        {
            Created.Add((baseUrl, apiKey));
            return Client;
        }
    }

    sealed class VmFakePicker : IFolderPicker
    {
        public Queue<string?> Results { get; } = new();
        public Task<string?> PickFolderAsync(string title, string? initialDirectory = null) =>
            Task.FromResult(Results.Count > 0 ? Results.Dequeue() : null);
    }

    sealed class VmFakeTagService : IImageTagService
    {
        public Func<Task<ImageTagCatalog>> Handler { get; set; } = () => Task.FromResult(new ImageTagCatalog
        {
            Tags = new[]
            {
                new ImageTagInfo { Name = "v1.0.5" },
                new ImageTagInfo { Name = "v1.0.4" },
                new ImageTagInfo { Name = "v1.0.3" },
            },
        });
        public int Calls { get; private set; }
        public Task<ImageTagCatalog> GetTagsAsync(CancellationToken ct = default)
        {
            Calls++;
            return Handler();
        }
    }

    sealed class VmFakeStore : ISettingsStore
    {
        public AppSettings Initial { get; set; } = new();
        public AppSettings? Saved { get; private set; }
        public AppSettings Load() => Initial;
        public void Save(AppSettings settings) => Saved = settings;
    }

    sealed class VmFakeConfirmDialog : IConfirmDialog
    {
        public bool Result { get; set; } = true;
        public int Calls { get; private set; }
        public string LastTitle { get; private set; } = "";
        public string LastMessage { get; private set; } = "";
        public Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText)
        {
            Calls++;
            LastTitle = title;
            LastMessage = message;
            return Task.FromResult(Result);
        }
    }

    sealed class VmFakeFolderOpener : IFolderOpener
    {
        public int Calls { get; private set; }
        public string LastPath { get; private set; } = "";
        public Exception? Exception { get; set; }
        public void OpenFolder(string path)
        {
            Calls++;
            LastPath = path;
            if (Exception != null) throw Exception;
        }
    }

    static (MainViewModel Vm, VmFakeProvider Salad, VmFakeProvider RunPod, VmFakeFactory Factory, VmFakePicker Picker, VmFakeTagService Tags, VmFakeStore Store) CreateVm(
        AppSettings? settings = null, Action<VmFakeClient>? configureClient = null, IConfirmDialog? confirmDialog = null,
        ComputeOption[]? runpodOptions = null, IFolderOpener? folderOpener = null, string? jobLockPath = null,
        ComputeOption[]? gputwOptions = null, TimeProvider? timeProvider = null)
    {
        var salad = new VmFakeProvider("salad", "SaladCloud");
        var runpod = runpodOptions is { Length: > 0 }
            ? new VmFakeProvider("runpod", "RunPod", runpodOptions)
            : new VmFakeProvider("runpod", "RunPod");
        var gputw = gputwOptions is { Length: > 0 }
            ? new VmFakeProvider("gputw", "GPUtw", gputwOptions)
            : new VmFakeProvider("gputw", "GPUtw");
        var factory = new VmFakeFactory();
        configureClient?.Invoke(factory.Client);
        var picker = new VmFakePicker();
        var tags = new VmFakeTagService();
        var store = new VmFakeStore { Initial = settings ?? new AppSettings() };
        var jobService = new OcrJobService(factory, (_, _) => Task.CompletedTask);
        var vm = new MainViewModel(store, new ICloudProvider[] { salad, runpod, gputw }, tags, picker, jobService,
            confirmDialog ?? new VmFakeConfirmDialog(), folderOpener ?? new VmFakeFolderOpener(),
            jobLockPath ?? Path.Combine(Path.GetTempPath(), $"turbo-ocr-test-{Guid.NewGuid():N}.lock"),
            timeProvider);
        return (vm, salad, runpod, factory, picker, tags, store);
    }

    static void FillValidSalad(MainViewModel vm, string input, string output)
    {
        vm.SaladApiKey = "salad-key";
        vm.SaladOrganization = "my-org";
        vm.SaladProject = "default";
        vm.InputDirectory = input;
        vm.OutputDirectory = output;
    }

    [Fact]
    public void Constructor_LoadsSettingsAndFallbackTags()
    {
        var settings = new AppSettings
        {
            ProviderKey = "runpod",
            RunPodApiKey = "rp-key",
            ImageTag = "v1.0.3",
            ComputeOptionKey = "sm89-4090",
            InputDirectory = _input,
            OutputDirectory = _output,
            IncludeSubfolders = true,
            OutputFormat = "markdown",
            Dpi = 150,
            Concurrency = 8,
        };

        var (vm, _, _, _, _, _, _) = CreateVm(settings);

        Assert.Equal("runpod", vm.SelectedProvider.Provider.Key);
        Assert.True(vm.IsRunPodSelected);
        Assert.False(vm.IsSaladSelected);
        Assert.Equal("rp-key", vm.RunPodApiKey);
        Assert.Equal("sm89-4090", vm.SelectedComputeOption!.Key);
        Assert.Equal("v1.0.8", vm.ImageTags[0].Name);
        Assert.Equal("v1.0.8", vm.SelectedImageTag!.Name);
        Assert.Equal("v1.0.8", vm.ActiveImageText);
        Assert.Contains("bawaan", vm.ImageTagStatus);
        Assert.Equal(OutputFormat.Markdown, vm.SelectedFormat);
        Assert.True(vm.IsFormatMarkdown);
        Assert.False(vm.IsFormatJson);
        Assert.False(vm.IsFormatBoth);
        Assert.Equal(_input, vm.InputDirectory);
        Assert.Equal(_output, vm.OutputDirectory);
        Assert.True(vm.IncludeSubfolders);
        Assert.Equal("150", vm.DpiText);
        Assert.Equal("8", vm.ConcurrencyText);
        Assert.Equal("medium", vm.SaladPriority);
        Assert.Matches(@"^\d+\.\d+\.\d+([.-].+)?$", vm.AppVersion);
        Assert.Equal($"Versi {vm.AppVersion}", vm.AppVersionLabel);
        Assert.Contains($".NET 10", vm.AppVersionLine);
    }

    [Fact]
    public void ProviderSwitch_UpdatesVisibilityAndComputeOptions()
    {
        var (vm, _, runpod, _, _, _, _) = CreateVm();
        Assert.True(vm.IsSaladSelected);

        vm.SelectedProvider = vm.Providers.Single(p => p.Provider.Key == "runpod");

        Assert.False(vm.IsSaladSelected);
        Assert.True(vm.IsRunPodSelected);
        Assert.Same(runpod, vm.SelectedProvider.Provider);
        Assert.Contains(vm.ComputeOptions, o => o.Key == "sm89-4090");
        Assert.Contains("$0.37/jam", vm.ComputePriceText);
    }

    [Fact]
    public void Constructor_WithGpuTwSettings_LoadsGpuTwProviderAndKey()
    {
        var settings = new AppSettings
        {
            ProviderKey = "gputw",
            GpuTwApiKey = "gt-key",
            ComputeOptionKey = "sm120-5090",
        };

        var (vm, _, _, _, _, _, _) = CreateVm(settings);

        Assert.Equal("gputw", vm.SelectedProvider.Provider.Key);
        Assert.True(vm.IsGpuTwSelected);
        Assert.False(vm.IsSaladSelected);
        Assert.False(vm.IsRunPodSelected);
        Assert.Equal("gt-key", vm.GpuTwApiKey);
        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
    }

    [Fact]
    public void GpuTw_PresetsSelect4090StandarAnd5090Cepat()
    {
        var gputwOptions = new[]
        {
            new ComputeOption { Key = "sm89-4090", Title = "RTX 4090", Subtitle = "24 GB VRAM", VramGb = 24, PricePerHour = 0.70, FamilyKey = "sm_89", FamilyTitle = "Ada · sm_89", DefaultConcurrency = 12 },
            new ComputeOption { Key = "sm120-5090", Title = "RTX 5090", Subtitle = "32 GB VRAM", VramGb = 32, PricePerHour = 0.875, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
            new ComputeOption { Key = "sm120-pro6000", Title = "RTX PRO 6000", Subtitle = "96 GB VRAM", VramGb = 96, PricePerHour = 2.52, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
        };
        var (vm, _, _, _, _, _, _) = CreateVm(gputwOptions: gputwOptions);

        vm.SelectGpuTwCommand.Execute(null);

        Assert.True(vm.IsGpuTwSelected);
        Assert.Equal(
            new[] { "sm89-4090", "sm120-5090", "sm120-pro6000" },
            vm.ComputeOptions.Select(o => o.Key).ToArray());
        Assert.Contains("$0.70/jam", vm.StandarPresetSubtitle);
        Assert.Contains("RTX 4090", vm.StandarPresetSubtitle);
        Assert.Contains("$0.88/jam", vm.CepatPresetSubtitle);
        Assert.Contains("RTX 5090", vm.CepatPresetSubtitle);

        vm.SelectStandarCommand.Execute(null);
        Assert.Equal("sm89-4090", vm.SelectedComputeOption!.Key);
        Assert.True(vm.IsStandarPresetSelected);
        Assert.False(vm.IsCepatPresetSelected);

        vm.SelectCepatCommand.Execute(null);
        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
        Assert.True(vm.IsCepatPresetSelected);
        Assert.False(vm.IsStandarPresetSelected);
    }

    [Fact]
    public async Task GpuTw_TestConnectionAndSaveSettings_UseAndPersistApiKey()
    {
        var (vm, _, _, _, _, _, store) = CreateVm();
        vm.SelectGpuTwCommand.Execute(null);
        vm.GpuTwApiKey = "gt-key";
        var gputw = Assert.IsType<VmFakeProvider>(vm.Providers.Single(p => p.Provider.Key == "gputw").Provider);

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.Equal(1, gputw.ValidateCalls);
        Assert.True(vm.HasConnectionTestSuccess);
        Assert.False(vm.HasConnectionTestError);

        vm.SaveSettings();

        Assert.Equal("gputw", store.Saved!.ProviderKey);
        Assert.Equal("gt-key", store.Saved.GpuTwApiKey);
    }

    [Fact]
    public async Task BrowseCommands_UseFolderPicker()
    {
        var (vm, _, _, _, picker, _, _) = CreateVm();
        picker.Results.Enqueue(_input);
        picker.Results.Enqueue(_output);

        await vm.BrowseInputCommand.ExecuteAsync(null);
        await vm.BrowseOutputCommand.ExecuteAsync(null);

        Assert.Equal(_input, vm.InputDirectory);
        Assert.Equal(_output, vm.OutputDirectory);
    }

    [Fact]
    public async Task RefreshTags_UpdatesListAndSelectsLatestTag()
    {
        var settings = new AppSettings { ImageTag = "v1.0.3" };
        var (vm, _, _, _, _, tags, _) = CreateVm(settings);
        tags.Handler = () => Task.FromResult(new ImageTagCatalog
        {
            Tags = new[]
            {
                new ImageTagInfo { Name = "v1.0.6" },
                new ImageTagInfo { Name = "v1.0.5" },
                new ImageTagInfo { Name = "v1.0.3" },
            },
        });

        await vm.RefreshTagsCommand.ExecuteAsync(null);

        Assert.Equal(3, vm.ImageTags.Count);
        Assert.Equal("v1.0.6", vm.SelectedImageTag!.Name);
        Assert.Contains("diperbarui", vm.ImageTagStatus);
    }

    [Fact]
    public void SwitchingProvider_AutoRefreshesPriceListAndActiveGpuPrice()
    {
        var (vm, salad, runpod, _, _, _, _) = CreateVm();
        vm.SaladApiKey = "salad-key";
        vm.SaladOrganization = "my-org";
        vm.SaladProject = "default";
        vm.RunPodApiKey = "runpod-key";
        runpod.PricingQuotes = new[]
        {
            new ComputePriceQuote { ComputeOptionKey = "sm120-5090", PricePerHour = 1.55, Availability = "HIGH", Available = true },
        };

        vm.SelectRunPodCommand.Execute(null);

        Assert.Equal(0, salad.PricingCalls);
        Assert.Equal(1, runpod.PricingCalls);
        var rtx5090 = vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm120-5090");
        Assert.Equal("$1.55/jam", rtx5090.PriceText);
        Assert.Equal("LIVE", rtx5090.PriceTagLabel);
        Assert.Equal("$1.55/jam", vm.ActiveGpuPriceText);
        Assert.Contains("diperbarui", vm.PricingStatusMessage);
    }

    [Fact]
    public async Task RefreshPricing_SelectedGpuUnavailable_AutoSwitchesToAvailablePreset()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();
        vm.SaladApiKey = "salad-key";
        vm.SaladOrganization = "my-org";
        vm.SaladProject = "default";
        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
        salad.PricingQuotes = new[]
        {
            new ComputePriceQuote { ComputeOptionKey = "sm120-5090", PricePerHour = 0.37, Availability = "NONE", Available = false },
            new ComputePriceQuote { ComputeOptionKey = "sm120-5080", PricePerHour = 0.21, Availability = "HIGH", Available = true },
        };

        await vm.RefreshPricingCommand.ExecuteAsync(null);

        Assert.Equal("sm120-5080", vm.SelectedComputeOption!.Key);
        Assert.Contains("stok habis", vm.PricingStatusMessage);
        Assert.Contains("RTX 5080", vm.PricingStatusMessage);
    }

    [Fact]
    public void RefreshPricingIfCredentialsAvailable_WithoutCredentials_DoesNotCallProvider()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();

        vm.RefreshPricingIfCredentialsAvailable();

        Assert.Equal(0, salad.PricingCalls);
        Assert.False(vm.PricingStatusIsError);
    }

    [Fact]
    public async Task StartCommand_AutoRefreshesTagsAndUsesLatestImage()
    {
        AddPdf();
        var (vm, salad, _, _, _, tags, store) = CreateVm();
        tags.Handler = () => Task.FromResult(new ImageTagCatalog
        {
            Tags = new[]
            {
                new ImageTagInfo { Name = "v1.0.6" },
                new ImageTagInfo { Name = "v1.0.5" },
            },
        });
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.False(vm.HasError);
        Assert.True(tags.Calls >= 1);
        Assert.Equal("v1.0.6", vm.SelectedImageTag!.Name);
        Assert.Equal("v1.0.6", vm.ActiveImageText);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.6", salad.Specs.Single().Image);
        Assert.Equal("v1.0.6", store.Saved!.ImageTag);
    }

    [Fact]
    public async Task RefreshTags_Failure_ShowsFallbackStatus()
    {
        var (vm, _, _, _, _, tags, _) = CreateVm();
        tags.Handler = () => throw new HttpRequestException("offline");

        await vm.RefreshTagsCommand.ExecuteAsync(null);

        Assert.Contains("Gagal", vm.ImageTagStatus);
        Assert.Contains("v1.0.8", vm.ImageTags.Select(t => t.Name));
        Assert.Equal("v1.0.8", vm.SelectedImageTag!.Name);
    }

    [Fact]
    public async Task RefreshTags_FallbackCatalog_ShowsErrorStatus()
    {
        var (vm, _, _, _, _, tags, _) = CreateVm();
        tags.Handler = () => Task.FromResult(new ImageTagCatalog
        {
            Tags = ImageCatalog.FallbackTags,
            UsedFallback = true,
            Error = "Docker Hub HTTP 429",
        });

        await vm.RefreshTagsCommand.ExecuteAsync(null);

        Assert.Contains("Gagal", vm.ImageTagStatus);
        Assert.Contains("429", vm.ImageTagStatus);
    }

    [Fact]
    public async Task FormatRadioProperties_AreMutuallyExclusive()
    {
        var (vm, _, _, _, _, _, _) = CreateVm();
        Assert.True(vm.IsFormatMarkdown);

        vm.IsFormatJson = true;
        Assert.Equal(OutputFormat.Json, vm.SelectedFormat);
        Assert.True(vm.IsFormatJson);
        Assert.False(vm.IsFormatMarkdown);
        Assert.False(vm.IsFormatBoth);

        vm.IsFormatMarkdown = true;
        Assert.Equal(OutputFormat.Markdown, vm.SelectedFormat);
        Assert.False(vm.IsFormatJson);
        Assert.True(vm.IsFormatMarkdown);
        Assert.False(vm.IsFormatBoth);

        vm.IsFormatBoth = true;
        Assert.Equal(OutputFormat.Both, vm.SelectedFormat);
        Assert.True(vm.IsFormatBoth);
    }

    [Fact]
    public async Task StartCommand_MissingApiKey_SetsErrorAndDoesNotCreateBox()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();
        vm.InputDirectory = _input;
        vm.OutputDirectory = _output;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.True(vm.HasError);
        Assert.Contains("API key", vm.ErrorMessage);
        Assert.Equal(0, salad.CreateCalls);
    }

    [Fact]
    public async Task StartCommand_MissingFoldersAndInvalidNumbers_SetErrors()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();
        vm.SaladApiKey = "k";
        vm.SaladOrganization = "org";

        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.Contains("Folder input", vm.ErrorMessage);

        vm.InputDirectory = _input;
        Assert.Equal(Path.Combine(_input, "ocr-output"), vm.OutputDirectory); // auto-suggest
        vm.OutputDirectory = "";
        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.Contains("Folder hasil", vm.ErrorMessage);

        vm.OutputDirectory = _output;
        vm.DpiText = "abc";
        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.Contains("DPI", vm.ErrorMessage);

        vm.DpiText = "120";
        vm.ConcurrencyText = "99";
        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.Contains("Concurrency", vm.ErrorMessage);

        vm.ConcurrencyText = "12";
        vm.SaladCountryCodes = "USA";
        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.Contains("tidak valid", vm.ErrorMessage);

        Assert.Equal(0, salad.CreateCalls);
    }

    [Fact]
    public async Task StartCommand_MissingSaladOrganization_SetsError()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();
        vm.SaladApiKey = "k";
        vm.InputDirectory = _input;
        vm.OutputDirectory = _output;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.Contains("Organisasi", vm.ErrorMessage);
        Assert.Equal(0, salad.CreateCalls);
    }

    [Fact]
    public async Task StartCommand_Success_UpdatesSummaryProgressSavesSettingsAndAutoStops()
    {
        AddPdf();
        var (vm, salad, _, factory, _, _, store) = CreateVm();
        FillValidSalad(vm, _input, _output);
        vm.ConcurrencyText = "4";
        vm.DpiText = "150";
        vm.IsFormatJson = true;
        vm.SelectedImageTag = vm.ImageTags[0];

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.False(vm.IsRunning);
        Assert.False(vm.HasError);
        Assert.Equal("box-1", Assert.Single(salad.Terminated));
        Assert.Equal("https://box.example", factory.Created.Single().BaseUrl);
        Assert.Equal(64, salad.Specs.Single().Environment["TURBOOCR_API_KEY"].Length);
        Assert.Equal(OutputFormat.Json, vm.SelectedFormat);
        Assert.Equal("Hasil: 1 file · 1 berhasil · 0 gagal · 1 halaman · 1 halaman bertabel", vm.SummaryText);
        Assert.Equal("1", vm.SummarySucceededText);
        Assert.Equal("0", vm.SummaryFailedText);
        Assert.Equal("1/1", vm.SummaryTablePagesText);
        Assert.Contains("Estimasi biaya", vm.SummaryDetailText);
        Assert.Contains("Durasi proses:", vm.SummaryDetailText);
        Assert.Contains("Durasi tertagih:", vm.SummaryDetailText);
        Assert.Contains("Selesai", vm.PhaseText);
        Assert.StartsWith("1/1 file · 1/1 halaman", vm.ProgressText);
        Assert.True(vm.HasSummary);
        Assert.False(vm.HasWarnings);
        Assert.True(File.Exists(Path.Combine(_output, "json", "a.json")));
        Assert.NotNull(store.Saved);
        Assert.Equal("salad-key", store.Saved!.SaladApiKey);
        Assert.Equal("json", store.Saved.OutputFormat);
        Assert.Equal(150, store.Saved.Dpi);
        Assert.Equal(4, store.Saved.Concurrency);
        Assert.Equal("v1.0.5", store.Saved.ImageTag);
    }

    [Fact]
    public async Task StartCommand_WhenJobLockHeld_ShowsBusyErrorWithoutCreatingBox()
    {
        AddPdf();
        var lockPath = Path.Combine(Path.GetTempPath(), $"turbo-ocr-held-{Guid.NewGuid():N}.lock");
        using var held = JobLock.TryAcquire(lockPath);
        Assert.NotNull(held);
        var (vm, salad, _, _, _, _, _) = CreateVm(jobLockPath: lockPath);
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.True(vm.HasError);
        Assert.Contains("sedang berjalan", vm.ErrorMessage);
        Assert.Equal(0, salad.CreateCalls);
    }

    [Fact]
    public async Task StartCommand_AfterCompletion_ShowsAndOpensOutputFolderButton()
    {
        AddPdf();
        var opener = new VmFakeFolderOpener();
        var (vm, _, _, _, _, _, _) = CreateVm(folderOpener: opener);
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;
        Assert.False(vm.HasOutputFolder);
        Assert.False(vm.OpenOutputFolderCommand.CanExecute(null));

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.True(vm.HasOutputFolder);
        Assert.True(vm.OpenOutputFolderCommand.CanExecute(null));
        vm.OpenOutputFolderCommand.Execute(null);
        Assert.Equal(1, opener.Calls);
        Assert.Equal(_output, opener.LastPath);
    }

    [Fact]
    public async Task OpenOutputFolder_WhenOpenerFails_ShowsErrorMessage()
    {
        AddPdf();
        var opener = new VmFakeFolderOpener { Exception = new InvalidOperationException("no file manager") };
        var (vm, _, _, _, _, _, _) = CreateVm(folderOpener: opener);
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;
        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.False(vm.HasError);

        vm.OpenOutputFolderCommand.Execute(null);

        Assert.True(vm.HasError);
        Assert.Contains("Gagal membuka folder hasil", vm.ErrorMessage);
        Assert.Contains("no file manager", vm.ErrorMessage);
    }

    [Fact]
    public async Task StartCommand_Completed_ProgressPagesUseActualNotEstimatedPages()
    {
        // Estimasi heuristik 2 halaman, tetapi server melaporkan 1 halaman aktual.
        AddPdf("a.pdf", "%PDF-1.4\n<< /Type /Page >>\n<< /Type /Page >>\n");
        var (vm, _, _, factory, _, _, _) = CreateVm();
        factory.Client.JsonHandler = (_, _, _) =>
            Task.FromResult(new OcrJsonResult("{\"pages\":[{\"tables\":[{\"html\":\"<table></table>\"}]}]}", 1, 1, 1));
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.False(vm.HasError);
        Assert.Equal("1/1", vm.ProgressPagesText);
        Assert.Contains("1/1 halaman", vm.ProgressText);
        Assert.Equal("1/1", vm.SummaryTablePagesText);
        Assert.Equal("Hasil: 1 file · 1 berhasil · 0 gagal · 1 halaman · 1 halaman bertabel", vm.SummaryText);
    }

    [Fact]
    public async Task StartCommand_ZeroTableFile_ShowsWarning()
    {
        AddPdf();
        var (vm, _, _, factory, _, _, _) = CreateVm();
        factory.Client.JsonHandler = (_, _, _) => Task.FromResult(new OcrJsonResult("{\"pages\":[{\"tables\":[]}]}", 1, 0, 0));
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.Equal("Hasil: 1 file · 1 berhasil · 0 gagal · 1 halaman · 0 halaman bertabel", vm.SummaryText);
        Assert.True(vm.HasWarnings);
        Assert.Contains(vm.Warnings, w => w.Contains("0 tabel") && w.Contains("a.pdf"));
    }

    [Fact]
    public async Task StartCommand_FileFailure_ShowsFailureWarning()
    {
        AddPdf();
        var (vm, _, _, factory, _, _, _) = CreateVm();
        factory.Client.JsonHandler = (_, _, _) => throw new OcrBoxException(500, "boom");
        FillValidSalad(vm, _input, _output);
        vm.IsFormatJson = true;

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.Equal("Hasil: 1 file · 0 berhasil · 1 gagal · 0 halaman · 0 halaman bertabel", vm.SummaryText);
        Assert.Equal("0", vm.SummarySucceededText);
        Assert.Equal("1", vm.SummaryFailedText);
        Assert.True(vm.HasWarnings);
        Assert.Contains(vm.Warnings, w => w.Contains("Gagal") && w.Contains("a.pdf"));
    }

    [Fact]
    public async Task CancelCommand_CancelsRunningJobAndWaitsForAutoStop()
    {
        AddPdf();
        var readyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, salad, _, _, _, _, _) = CreateVm(configureClient: client =>
        {
            client.ReadyHandler = async ct =>
            {
                readyStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            };
        });
        FillValidSalad(vm, _input, _output);

        var startTask = vm.StartOcrCommand.ExecuteAsync(null);
        await readyStarted.Task;
        Assert.True(vm.IsRunning);

        vm.CancelCommand.Execute(null);
        await startTask;

        Assert.False(vm.IsRunning);
        Assert.Equal("box-1", Assert.Single(salad.Terminated));
        Assert.Contains("Dibatalkan", vm.PhaseText);
        Assert.Contains(vm.Warnings, w => w.Contains("dibatalkan", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CancelCommand_RequiresConfirmationAndDeclineKeepsJobRunning()
    {
        AddPdf();
        var readyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirm = new VmFakeConfirmDialog { Result = false };
        var (vm, salad, _, _, _, _, _) = CreateVm(confirmDialog: confirm, configureClient: client =>
        {
            client.ReadyHandler = async ct =>
            {
                readyStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            };
        });
        FillValidSalad(vm, _input, _output);
        var startTask = vm.StartOcrCommand.ExecuteAsync(null);
        await readyStarted.Task;

        vm.CancelCommand.Execute(null);

        Assert.Equal(1, confirm.Calls);
        Assert.Contains("Batalkan", confirm.LastTitle);
        Assert.True(vm.IsRunning);
        Assert.Empty(salad.Terminated);

        // Konfirmasi diterima -> baru proses benar-benar dibatalkan.
        confirm.Result = true;
        vm.CancelCommand.Execute(null);
        await startTask;

        Assert.Equal(2, confirm.Calls);
        Assert.False(vm.IsRunning);
        Assert.Equal("box-1", Assert.Single(salad.Terminated));
        Assert.Contains("Dibatalkan", vm.PhaseText);
    }

    [Fact]
    public async Task GpuAndProviderSelection_AreLockedWhileJobIsRunning()
    {
        AddPdf();
        var readyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, salad, _, _, _, _, _) = CreateVm(configureClient: client =>
        {
            client.ReadyHandler = async ct =>
            {
                readyStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            };
        });
        FillValidSalad(vm, _input, _output);
        var startTask = vm.StartOcrCommand.ExecuteAsync(null);
        await readyStarted.Task;

        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
        Assert.All(vm.GpuFamilies.SelectMany(f => f.Options), o => Assert.False(o.CanSelect));

        // Klik/command langsung saat running tidak boleh mengubah GPU atau provider.
        var rtx4090 = vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm89-4090");
        rtx4090.SelectCommand.Execute(null);
        vm.SelectStandarCommand.Execute(null);
        vm.SelectCepatCommand.Execute(null);
        vm.SelectRunPodCommand.Execute(null);

        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
        Assert.True(vm.IsSaladSelected);
        Assert.Same(salad, vm.SelectedProvider.Provider);

        await vm.ShutdownAsync(TimeSpan.FromSeconds(5));
        await startTask;

        Assert.All(vm.GpuFamilies.SelectMany(f => f.Options), o => Assert.True(o.CanSelect));
    }

    [Fact]
    public async Task StartCommand_WithProviderBilling_ShowsActualBillingSourceAndCost()
    {
        AddPdf();
        var (vm, salad, _, _, _, _, _) = CreateVm();
        salad.ActualBilling = new WorkspaceBilling
        {
            Runs = new[]
            {
                new WorkspaceBillingRun { DurationSeconds = 14, HourlyRate = 0.5, EndStatus = "TERMINATED" },
            },
        };
        FillValidSalad(vm, _input, _output);

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.False(vm.HasError);
        Assert.Contains("Durasi tertagih (API): 00:14", vm.SummaryDetailText);
        Assert.Contains("Biaya box (API): $0.0019", vm.SummaryDetailText);
        Assert.Contains("$0.50/jam", vm.SummaryDetailText);
    }

    [Fact]
    public async Task StartJob_AfterLivePricing_SummaryUsesEffectiveLivePrice()
    {
        AddPdf();
        var (vm, salad, _, _, _, _, _) = CreateVm();
        FillValidSalad(vm, _input, _output);
        salad.PricingQuotes = new[]
        {
            new ComputePriceQuote { ComputeOptionKey = "sm120-5090", PricePerHour = 0.52, Availability = "HIGH", Available = true },
        };
        await vm.RefreshPricingCommand.ExecuteAsync(null);
        Assert.Contains("$0.52/jam", vm.ActiveGpuPriceText);

        await vm.StartOcrCommand.ExecuteAsync(null);

        Assert.False(vm.HasError);
        Assert.Contains("$0.52/jam", vm.SummaryDetailText);
        Assert.Contains("RTX 5090", vm.SummaryDetailText);
    }

    [Fact]
    public async Task ProgressElapsed_TicksEverySecondWhileJobIsRunning()
    {
        AddPdf();
        var time = new ManualTimeProvider();
        var readyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, _, _, _, _, _, _) = CreateVm(configureClient: client =>
        {
            client.ReadyHandler = async ct =>
            {
                readyStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            };
        }, timeProvider: time);
        FillValidSalad(vm, _input, _output);
        var startTask = vm.StartOcrCommand.ExecuteAsync(null);
        await readyStarted.Task;
        var initial = vm.ProgressText;
        Assert.StartsWith("0/1 file · 0/1 halaman", initial);

        time.Advance(TimeSpan.FromSeconds(1));
        var deadline = DateTime.UtcNow.AddSeconds(1);
        while (DateTime.UtcNow < deadline && vm.ProgressText == initial)
            await Task.Delay(10);

        var later = vm.ProgressText;
        Assert.NotEqual(initial, later);
        Assert.StartsWith("0/1 file · 0/1 halaman", later);
        Assert.Contains("00:01", later);

        await vm.ShutdownAsync(TimeSpan.FromSeconds(5));
        await startTask;
    }

    [Fact]
    public async Task ShutdownAsync_CancelsActiveJobAndSavesSettings()
    {
        AddPdf();
        var readyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, salad, _, _, _, _, store) = CreateVm(configureClient: client =>
        {
            client.ReadyHandler = async ct =>
            {
                readyStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            };
        });
        FillValidSalad(vm, _input, _output);
        var startTask = vm.StartOcrCommand.ExecuteAsync(null);
        await readyStarted.Task;

        var clean = await vm.ShutdownAsync(TimeSpan.FromSeconds(5));
        await startTask;

        Assert.True(clean);
        Assert.False(vm.IsRunning);
        Assert.Equal("box-1", Assert.Single(salad.Terminated));
        Assert.NotNull(store.Saved);
        Assert.Equal("salad-key", store.Saved!.SaladApiKey);
    }

    [Fact]
    public async Task ShutdownAsync_WhenIdle_SavesSettingsAndReturnsTrue()
    {
        var (vm, _, _, _, _, _, store) = CreateVm();

        var clean = await vm.ShutdownAsync(TimeSpan.FromSeconds(1));

        Assert.True(clean);
        Assert.NotNull(store.Saved);
        Assert.Equal("v1.0.8", store.Saved!.ImageTag);
    }

    [Fact]
    public void NavigationCommands_SwitchPagesAndUpdateTitles()
    {
        var (vm, _, _, _, _, _, _) = CreateVm();
        Assert.Equal(AppPage.Extract, vm.CurrentPage);
        Assert.True(vm.IsExtractPage);
        Assert.False(vm.IsProviderPage);
        Assert.Contains("Proses OCR", vm.CurrentPageTitle);

        vm.GoProviderCommand.Execute(null);
        Assert.True(vm.IsProviderPage);
        Assert.False(vm.IsExtractPage);
        Assert.Contains("Provider", vm.CurrentPageTitle);

        vm.GoAboutCommand.Execute(null);
        Assert.True(vm.IsAboutPage);
        Assert.Contains("Informasi", vm.CurrentPageTitle);

        vm.GoExtractCommand.Execute(null);
        Assert.True(vm.IsExtractPage);
        Assert.False(vm.IsAboutPage);
    }

    [Fact]
    public void GpuFamilies_GroupByArchitectureAndSelectionUpdatesComputeOptionAndPrice()
    {
        var (vm, _, _, _, _, _, _) = CreateVm();

        Assert.Equal(2, vm.GpuFamilies.Count);
        Assert.Equal("Blackwell · sm_120", vm.GpuFamilies[0].Title);
        Assert.Equal("Ada · sm_89", vm.GpuFamilies[1].Title);
        Assert.Equal("sm_120", vm.GpuFamilies[0].BadgeText);
        Assert.Equal("sm_89", vm.GpuFamilies[1].BadgeText);
        Assert.Equal(4, vm.GpuFamilies[0].Options.Count);
        Assert.Equal(4, vm.GpuFamilies[1].Options.Count);
        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
        Assert.Contains("RTX 5090", vm.ActiveGpuStatusText);
        Assert.Contains("Siap digunakan", vm.ActiveGpuStatusText);
        Assert.Contains("$0.37/jam", vm.ActiveGpuPriceText);
        var selected = vm.GpuFamilies[0].Options.Single(o => o.Option.Key == "sm120-5090");
        Assert.True(selected.IsSelected);
        Assert.Contains("32 GB", selected.VramText);
        Assert.Contains("$0.37/jam", selected.PriceText);
        Assert.Equal("ESTIMASI", selected.PriceTagLabel);
        Assert.False(selected.HasAvailability);

        var rtx4090 = vm.GpuFamilies[1].Options.Single(o => o.Option.Key == "sm89-4090");
        rtx4090.SelectCommand.Execute(null);

        Assert.Equal("sm89-4090", vm.SelectedComputeOption!.Key);
        Assert.True(rtx4090.IsSelected);
        Assert.False(selected.IsSelected);
        Assert.Contains("$0.25/jam", vm.ComputePriceText);
        Assert.Contains("RTX 4090", vm.ActiveGpuStatusText);
        Assert.Contains("$0.25/jam", vm.ActiveGpuPriceText);

        // Ganti provider: pilihan GPU yang sama tetap dipertahankan bila tersedia.
        vm.SelectRunPodCommand.Execute(null);
        Assert.True(vm.IsRunPodSelected);
        Assert.Equal("sm89-4090", vm.SelectedComputeOption!.Key);
        Assert.True(vm.GpuFamilies[1].Options.Single(o => o.Option.Key == "sm89-4090").IsSelected);

        vm.SelectSaladCommand.Execute(null);
        Assert.True(vm.IsSaladSelected);
        Assert.Equal("sm89-4090", vm.SelectedComputeOption!.Key);
    }

    [Fact]
    public async Task AutoOutput_SuggestsDefaultAndTracksInputUntilUserPicksOutput()
    {
        var (vm, _, _, _, picker, _, _) = CreateVm();
        var secondInput = Path.Combine(_root, "in2");
        var thirdInput = Path.Combine(_root, "in3");
        picker.Results.Enqueue(_input);
        picker.Results.Enqueue(secondInput);
        picker.Results.Enqueue(_output);
        picker.Results.Enqueue(thirdInput);

        await vm.BrowseInputCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(_input, "ocr-output"), vm.OutputDirectory);

        await vm.BrowseInputCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(secondInput, "ocr-output"), vm.OutputDirectory);

        await vm.BrowseOutputCommand.ExecuteAsync(null);
        Assert.Equal(_output, vm.OutputDirectory);

        await vm.BrowseInputCommand.ExecuteAsync(null);
        Assert.Equal(_output, vm.OutputDirectory);
    }

    [Fact]
    public void Constructor_WithInputButNoOutput_AutoSuggestsOutput()
    {
        var settings = new AppSettings { InputDirectory = _input, OutputDirectory = "" };
        var (vm, _, _, _, _, _, _) = CreateVm(settings);

        Assert.Equal(Path.Combine(_input, "ocr-output"), vm.OutputDirectory);
    }

    [Fact]
    public async Task TestConnection_ValidatesSelectedProviderAndReportsSuccessOrFailure()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();
        vm.SaladOrganization = "my-org";
        vm.SaladProject = "default";

        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal(0, salad.ValidateCalls);
        Assert.True(vm.HasConnectionTestError);
        Assert.Contains("API key", vm.ConnectionTestMessage);

        vm.SaladApiKey = "salad-key";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal(1, salad.ValidateCalls);
        Assert.True(vm.HasConnectionTestSuccess);
        Assert.False(vm.HasConnectionTestError);
        Assert.Contains("berhasil", vm.ConnectionTestMessage);

        salad.ValidateException = new CloudProviderException(401, "SaladCloud HTTP 401: bad key");
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal(2, salad.ValidateCalls);
        Assert.True(vm.HasConnectionTestError);
        Assert.False(vm.HasConnectionTestSuccess);
        Assert.Contains("401", vm.ConnectionTestMessage);
    }

    [Fact]
    public void Presets_SelectStandarAndCepatOptions()
    {
        var (vm, _, _, _, _, _, _) = CreateVm();
        vm.SaladPriority = "high"; // pastikan preset mengubah priority Salad ke medium

        Assert.Contains("$0.21/jam", vm.StandarPresetSubtitle);
        Assert.Contains("$0.37/jam", vm.CepatPresetSubtitle);
        Assert.False(vm.IsStandarPresetSelected);
        Assert.True(vm.IsCepatPresetSelected);

        vm.SelectStandarCommand.Execute(null);
        Assert.Equal("sm120-5080", vm.SelectedComputeOption!.Key);
        Assert.Equal("medium", vm.SaladPriority);
        Assert.True(vm.IsStandarPresetSelected);
        Assert.False(vm.IsCepatPresetSelected);

        vm.SaladPriority = "high";
        vm.SelectCepatCommand.Execute(null);
        Assert.Equal("sm120-5090", vm.SelectedComputeOption!.Key);
        Assert.Equal("medium", vm.SaladPriority);
        Assert.True(vm.IsCepatPresetSelected);
    }

    [Fact]
    public void Presets_OnRunPod_SelectPro4000AndPro4500()
    {
        var runpodOptions = new[]
        {
            new ComputeOption { Key = "sm120-pro4000", Title = "RTX PRO 4000 Blackwell", Subtitle = "24 GB VRAM", VramGb = 24, PricePerHour = 0.57, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
            new ComputeOption { Key = "sm120-pro4500", Title = "RTX PRO 4500 Blackwell", Subtitle = "32 GB VRAM", VramGb = 32, PricePerHour = 0.72, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
            new ComputeOption { Key = "sm120-5090", Title = "GeForce RTX 5090", Subtitle = "32 GB VRAM", VramGb = 32, PricePerHour = 1.39, FamilyKey = "sm_120", FamilyTitle = "Blackwell · sm_120", DefaultConcurrency = 12 },
        };
        var (vm, _, _, _, _, _, _) = CreateVm(runpodOptions: runpodOptions);
        vm.SelectRunPodCommand.Execute(null);

        Assert.Contains("$0.57/jam", vm.StandarPresetSubtitle);
        Assert.Contains("RTX PRO 4000 Blackwell", vm.StandarPresetSubtitle);
        Assert.Contains("$0.72/jam", vm.CepatPresetSubtitle);
        Assert.Contains("RTX PRO 4500 Blackwell", vm.CepatPresetSubtitle);

        vm.SelectStandarCommand.Execute(null);
        Assert.Equal("sm120-pro4000", vm.SelectedComputeOption!.Key);
        Assert.True(vm.IsStandarPresetSelected);
        Assert.False(vm.IsCepatPresetSelected);

        vm.SelectCepatCommand.Execute(null);
        Assert.Equal("sm120-pro4500", vm.SelectedComputeOption!.Key);
        Assert.True(vm.IsCepatPresetSelected);
        Assert.False(vm.IsStandarPresetSelected);

        // Kembali ke SaladCloud: preset kembali ke RTX 5080 / RTX 5090.
        vm.SelectSaladCommand.Execute(null);
        Assert.Contains("$0.21/jam", vm.StandarPresetSubtitle);
        Assert.Contains("$0.37/jam", vm.CepatPresetSubtitle);
        vm.SelectStandarCommand.Execute(null);
        Assert.Equal("sm120-5080", vm.SelectedComputeOption!.Key);
    }

    [Fact]
    public async Task RefreshPricing_UpdatesLivePricesAvailabilityAndBlocksUnavailableGpu()
    {
        AddPdf();
        var (vm, salad, _, _, _, _, _) = CreateVm();
        salad.PricingQuotes = new[]
        {
            new ComputePriceQuote { ComputeOptionKey = "sm120-5090", PricePerHour = 0.41, Availability = "HIGH", Available = true },
            new ComputePriceQuote { ComputeOptionKey = "sm89-4090", PricePerHour = 0.27, Availability = "NONE", Available = false },
        };
        vm.SaladApiKey = "key";
        vm.SaladOrganization = "org";
        vm.SaladProject = "default";
        vm.InputDirectory = _input;
        vm.OutputDirectory = _output;

        await vm.RefreshPricingCommand.ExecuteAsync(null);

        Assert.Equal(1, salad.PricingCalls);
        var rtx5090 = vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm120-5090");
        Assert.Equal(0.41, rtx5090.LivePricePerHour);
        Assert.Contains("$0.41/jam", rtx5090.PriceText);
        Assert.Contains("$0.41/jam", vm.ActiveGpuPriceText);
        Assert.Equal("LIVE", rtx5090.PriceTagLabel);
        Assert.Equal("Stok tinggi", rtx5090.AvailabilityText);
        Assert.True(rtx5090.HasAvailability);
        Assert.True(rtx5090.CanSelect);
        Assert.False(vm.PricingStatusIsError);
        Assert.Contains("diperbarui", vm.PricingStatusMessage);

        var rtx4090 = vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm89-4090");
        Assert.Equal("Stok habis", rtx4090.AvailabilityText);
        Assert.False(rtx4090.CanSelect);
        rtx4090.SelectCommand.Execute(null);
        Assert.Equal("sm89-4090", vm.SelectedComputeOption!.Key);

        await vm.StartOcrCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.Contains("tidak tersedia", vm.ErrorMessage);
        Assert.Equal(0, salad.CreateCalls);
    }

    [Fact]
    public async Task RefreshPricing_InvalidCredentialsOrProviderError_ShowsFootnoteError()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();

        await vm.RefreshPricingCommand.ExecuteAsync(null);
        Assert.Equal(0, salad.PricingCalls);
        Assert.True(vm.PricingStatusIsError);
        Assert.Contains("API key", vm.PricingStatusMessage);

        vm.SaladApiKey = "key";
        vm.SaladOrganization = "org";
        vm.SaladProject = "default";
        salad.PricingException = new CloudProviderException(503, "provider down");
        await vm.RefreshPricingCommand.ExecuteAsync(null);
        Assert.Equal(1, salad.PricingCalls);
        Assert.True(vm.PricingStatusIsError);
        Assert.Contains("provider down", vm.PricingStatusMessage);
        // Harga estimasi statis tetap tampil.
        var rtx5090 = vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm120-5090");
        Assert.Equal("ESTIMASI", rtx5090.PriceTagLabel);
        Assert.Contains("$0.37/jam", rtx5090.PriceText);
    }

    [Fact]
    public void ChangingSaladPriority_AutoRefreshesPricingIncludingSelectedGpuPrice()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();
        vm.SaladApiKey = "key";
        vm.SaladOrganization = "org";
        vm.SaladProject = "default";
        salad.PricingQuotes = new[]
        {
            new ComputePriceQuote { ComputeOptionKey = "sm120-5090", PricePerHour = 0.52, Availability = "HIGH", Available = true },
            new ComputePriceQuote { ComputeOptionKey = "sm89-4090", PricePerHour = 0.31, Availability = "LOW", Available = true },
        };
        // Pilih RTX 4090 dulu supaya terlihat harga GPU terpilih ikut ter-update.
        vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm89-4090").SelectCommand.Execute(null);
        Assert.Equal("$0.25/jam", vm.ActiveGpuPriceText);
        var activePriceNotifications = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ActiveGpuPriceText)) activePriceNotifications++;
        };

        vm.SaladPriority = "high"; // default sekarang "medium", ubah ke nilai lain agar memicu refresh

        Assert.Equal(1, salad.PricingCalls);
        Assert.Equal("$0.52/jam", vm.GpuFamilies.SelectMany(f => f.Options).Single(o => o.Option.Key == "sm120-5090").PriceText);
        Assert.Equal("$0.31/jam", vm.ActiveGpuPriceText);
        Assert.True(activePriceNotifications > 0);
        Assert.Contains("diperbarui", vm.PricingStatusMessage);
    }

    [Fact]
    public void ChangingSaladPriority_WithoutCredentials_DoesNotCallProvider()
    {
        var (vm, salad, _, _, _, _, _) = CreateVm();

        vm.SaladPriority = "high";

        Assert.Equal(0, salad.PricingCalls);
    }

    [Fact]
    public async Task SelectedImageTagDetails_ShowsDateAndDigestWhenAvailable()
    {
        var (vm, _, _, _, _, tags, _) = CreateVm();
        Assert.False(vm.HasSelectedImageTagDetails);
        Assert.Equal("", vm.SelectedImageTagDetails);

        tags.Handler = () => Task.FromResult(new ImageTagCatalog
        {
            Tags = new[]
            {
                new ImageTagInfo
                {
                    Name = "v1.0.5",
                    LastUpdatedUtc = new DateTimeOffset(2026, 12, 30, 15, 48, 0, TimeSpan.Zero),
                    Digest = "sha256:ccc",
                },
                new ImageTagInfo { Name = "v1.0.3" },
            },
        });
        await vm.RefreshTagsCommand.ExecuteAsync(null);

        Assert.True(vm.HasSelectedImageTagDetails);
        Assert.Contains("2026-12-30", vm.SelectedImageTagDetails);
        Assert.Contains("sha256:ccc", vm.SelectedImageTagDetails);

        vm.SelectedImageTag = vm.ImageTags.Single(t => t.Name == "v1.0.3");
        Assert.False(vm.HasSelectedImageTagDetails);
    }

    [Fact]
    public async Task SelectingImageTag_UpdatesWarningAndImageRef()
    {
        var (vm, _, _, _, _, tags, _) = CreateVm();
        tags.Handler = () => Task.FromResult(new ImageTagCatalog
        {
            Tags = new[]
            {
                new ImageTagInfo { Name = "v1.0.4" },
                new ImageTagInfo { Name = "v1.0.0", Warning = "Tag v1.0.0 dikenal bermasalah." },
            },
        });
        await vm.RefreshTagsCommand.ExecuteAsync(null);

        vm.SelectedImageTag = vm.ImageTags.Single(t => t.Name == "v1.0.0");

        Assert.True(vm.HasImageTagWarning);
        Assert.Contains("v1.0.0", vm.ImageTagWarning);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.0", vm.SelectedImageRef);

        vm.SelectedImageTag = vm.ImageTags.Single(t => t.Name == "v1.0.4");
        Assert.False(vm.HasImageTagWarning);
        Assert.Equal("kapteng/dtractor-turboocr:v1.0.4", vm.SelectedImageRef);
    }
}
