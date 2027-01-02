using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TurboOcr.Core.Application;
using TurboOcr.Core.Application.Ports;
using TurboOcr.Core.Domain;
using TurboOcr.Core.Infrastructure.Storage;
using TurboOcr.Desktop.Application.Ports;

namespace TurboOcr.Desktop.ViewModels;

public enum AppPage
{
    Extract,
    Provider,
    About,
}

public sealed class ProviderItem
{
    public ICloudProvider Provider { get; }

    public ProviderItem(ICloudProvider provider) => Provider = provider;

    public string DisplayName => Provider.DisplayName;

    public override string ToString() => DisplayName;
}

public sealed partial class GpuOptionItem : ObservableObject
{
    public ComputeOption Option { get; }

    public GpuOptionItem(ComputeOption option, Action<GpuOptionItem> onSelect)
    {
        Option = option;
        SelectCommand = new RelayCommand(() => onSelect(this));
    }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private double? _livePricePerHour;
    [ObservableProperty] private string _availability = "";
    [ObservableProperty] private bool _hasAvailability;
    [ObservableProperty] private bool _isAvailable = true;
    [ObservableProperty] private bool _isLocked;

    public bool CanSelect => IsAvailable && !IsLocked;

    partial void OnIsAvailableChanged(bool value) => OnPropertyChanged(nameof(CanSelect));
    partial void OnIsLockedChanged(bool value) => OnPropertyChanged(nameof(CanSelect));

    public IRelayCommand SelectCommand { get; }

    public string Title => Option.Title;
    public string VramText => Option.VramGb > 0 ? $"{Option.VramGb} GB VRAM" : Option.Subtitle;
    public double EffectivePricePerHour => LivePricePerHour ?? Option.PricePerHour;
    public string PriceText => "$" + EffectivePricePerHour.ToString("0.00", CultureInfo.InvariantCulture) + "/jam";
    public string PriceTagLabel => LivePricePerHour.HasValue ? "LIVE" : "ESTIMASI";

    public string AvailabilityText => (Availability ?? "").ToUpperInvariant() switch
    {
        "HIGH" => "Stok tinggi",
        "MEDIUM" => "Stok sedang",
        "LOW" => "Stok rendah",
        "NONE" => "Stok habis",
        "" => "",
        _ => Availability ?? "",
    };

    public IBrush AvailabilityBackground => (Availability ?? "").ToUpperInvariant() switch
    {
        "HIGH" => UiPalette.SuccessSoft,
        "MEDIUM" => UiPalette.PrimarySoft,
        "LOW" => UiPalette.WarningSoft,
        "NONE" => UiPalette.DangerSoft,
        _ => UiPalette.Slate100,
    };

    public IBrush AvailabilityForeground => (Availability ?? "").ToUpperInvariant() switch
    {
        "HIGH" => UiPalette.Success,
        "MEDIUM" => UiPalette.PrimaryHover,
        "LOW" => UiPalette.Warning,
        "NONE" => UiPalette.Danger,
        _ => UiPalette.Slate600,
    };

    public IBrush PriceTagBackground => LivePricePerHour.HasValue ? UiPalette.SuccessSoft : UiPalette.Slate100;
    public IBrush PriceTagForeground => LivePricePerHour.HasValue ? UiPalette.Success : UiPalette.Slate500;

    public IBrush CardBackground => IsSelected ? UiPalette.PrimarySoft : UiPalette.White;
    public IBrush CardBorder => IsSelected ? UiPalette.Primary : UiPalette.Slate200;
    public IBrush TitleColor => IsSelected ? UiPalette.PrimaryHover : UiPalette.Slate900;
    public IBrush DotBorder => IsSelected ? UiPalette.Primary : UiPalette.Slate300;
    public IBrush DotFill => IsSelected ? UiPalette.Primary : UiPalette.White;

    public void ApplyLiveQuote(ComputePriceQuote quote)
    {
        LivePricePerHour = quote.PricePerHour;
        Availability = quote.Availability ?? "";
        HasAvailability = !string.IsNullOrWhiteSpace(quote.Availability);
        IsAvailable = quote.Available;
    }

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CardBackground));
        OnPropertyChanged(nameof(CardBorder));
        OnPropertyChanged(nameof(TitleColor));
        OnPropertyChanged(nameof(DotBorder));
        OnPropertyChanged(nameof(DotFill));
    }

    partial void OnLivePricePerHourChanged(double? value)
    {
        OnPropertyChanged(nameof(PriceText));
        OnPropertyChanged(nameof(PriceTagLabel));
        OnPropertyChanged(nameof(EffectivePricePerHour));
        OnPropertyChanged(nameof(PriceTagBackground));
        OnPropertyChanged(nameof(PriceTagForeground));
    }

    partial void OnAvailabilityChanged(string value)
    {
        OnPropertyChanged(nameof(AvailabilityText));
        OnPropertyChanged(nameof(AvailabilityBackground));
        OnPropertyChanged(nameof(AvailabilityForeground));
    }
}

public sealed class GpuFamilyGroup
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string FamilyKey { get; init; } = "";
    public IReadOnlyList<GpuOptionItem> Options { get; init; } = Array.Empty<GpuOptionItem>();

    public bool IsSm120 =>
        string.Equals(FamilyKey, "sm_120", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(FamilyKey, "sm120", StringComparison.OrdinalIgnoreCase);

    public string BadgeText => IsSm120 ? "sm_120" : "sm_89";
    public IBrush BadgeBackground => IsSm120 ? UiPalette.IndigoSoft : UiPalette.TealSoft;
    public IBrush BadgeForeground => IsSm120 ? UiPalette.Indigo : UiPalette.Teal;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    readonly ISettingsStore _settingsStore;
    readonly IImageTagService _imageTagService;
    readonly IFolderPicker _folderPicker;
    readonly OcrJobService _jobService;
    readonly IConfirmDialog _confirmDialog;
    readonly IFolderOpener _folderOpener;
    readonly string? _jobLockPath;
    readonly TimeProvider _timeProvider;

    AppSettings _settings;
    OutputFormat _format;
    string _preferredComputeKey;
    CancellationTokenSource? _cts;
    JobLock? _jobLock;
    Task<OcrJobSummary>? _jobTask;
    long _runStartedTimestamp;
    CancellationTokenSource? _tickerCts;
    Task? _tickerTask;
    int _pCompletedFiles;
    int _pTotalFiles;
    int _pCompletedPages;
    int _pTotalPages;
    int _pProcessedUnits;
    int _pTotalUnits;
    TimeSpan _lastElapsed;
    bool _suppressComputePreferred;
    string _lastAutoOutput = "";

    public IReadOnlyList<ProviderItem> Providers { get; }
    public IReadOnlyList<string> Priorities { get; } = new[] { "low", "medium", "high", "batch" };

    public string AppVersion { get; } = ResolveAppVersion();
    public string AppVersionLabel => $"Versi {AppVersion}";
    public string AppVersionLine => $"Versi {AppVersion} · .NET 10 · Avalonia 12.1.6 · CommunityToolkit.Mvvm 8.4.2";

    static string ResolveAppVersion()
    {
        var assembly = typeof(MainViewModel).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            var clean = (plus >= 0 ? informational[..plus] : informational).Trim();
            if (!string.IsNullOrWhiteSpace(clean)) return clean;
        }
        var version = assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    [ObservableProperty] private AppPage _currentPage = AppPage.Extract;
    [ObservableProperty] private ProviderItem _selectedProvider;

    [ObservableProperty] private string _saladApiKey = "";
    [ObservableProperty] private string _saladOrganization = "";
    [ObservableProperty] private string _saladProject = "default";
    [ObservableProperty] private string _saladCountryCodes = CountryCodeList.Default;
    [ObservableProperty] private string _saladPriority = "medium";

    [ObservableProperty] private string _runPodApiKey = "";
    [ObservableProperty] private string _gpuTwApiKey = "";

    public ObservableCollection<ComputeOption> ComputeOptions { get; } = new();
    public ObservableCollection<GpuFamilyGroup> GpuFamilies { get; } = new();
    [ObservableProperty] private ComputeOption? _selectedComputeOption;
    [ObservableProperty] private string _computePriceText = "";

    [ObservableProperty] private bool _isTestingConnection;
    [ObservableProperty] private string _connectionTestMessage = "";
    [ObservableProperty] private bool _hasConnectionTestError;
    [ObservableProperty] private bool _hasConnectionTestSuccess;

    const string DefaultPricingNote =
        "Harga yang ditampilkan merupakan estimasi statis. Pilih Perbarui Harga dan Stok untuk mengambil harga dan ketersediaan terbaru dari provider.";

    [ObservableProperty] private bool _isRefreshingPricing;
    [ObservableProperty] private string _pricingStatusMessage = DefaultPricingNote;
    [ObservableProperty] private bool _pricingStatusIsError;
    bool _hasLiveQuotes;
    CancellationTokenSource? _pricingCts;

    public ObservableCollection<ImageTagInfo> ImageTags { get; } = new();
    [ObservableProperty] private ImageTagInfo? _selectedImageTag;
    [ObservableProperty] private string _imageTagStatus = "";
    [ObservableProperty] private string _imageTagWarning = "";
    [ObservableProperty] private bool _hasImageTagWarning;
    [ObservableProperty] private bool _isRefreshingTags;

    [ObservableProperty] private string _inputDirectory = "";
    [ObservableProperty] private bool _isInputDragOver;
    [ObservableProperty] private string _outputDirectory = "";
    [ObservableProperty] private bool _includeSubfolders;
    [ObservableProperty] private string _dpiText = "120";
    [ObservableProperty] private string _concurrencyText = "12";

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _hasProgress;
    [ObservableProperty] private string _phaseText = "Siap.";
    [ObservableProperty] private string _currentFileText = "";
    [ObservableProperty] private bool _hasCurrentFile;
    [ObservableProperty] private string _progressText = "0/0 file · 0/0 halaman · 00:00";
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _summaryText = "Belum ada hasil.";
    [ObservableProperty] private string _summaryDetailText = "";
    [ObservableProperty] private string _summarySucceededText = "0";
    [ObservableProperty] private string _summaryFailedText = "0";
    [ObservableProperty] private string _summaryTablePagesText = "0/0";
    [ObservableProperty] private string _lastOutputDirectory = "";
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _hasSummary;
    [ObservableProperty] private bool _hasWarnings;

    public ObservableCollection<string> Warnings { get; } = new();

    public MainViewModel(
        ISettingsStore settingsStore,
        IEnumerable<ICloudProvider> providers,
        IImageTagService imageTagService,
        IFolderPicker folderPicker,
        OcrJobService jobService,
        IConfirmDialog confirmDialog,
        IFolderOpener folderOpener,
        string? jobLockPath = null,
        TimeProvider? timeProvider = null)
    {
        _settingsStore = settingsStore;
        _imageTagService = imageTagService;
        _folderPicker = folderPicker;
        _jobService = jobService;
        _confirmDialog = confirmDialog;
        _folderOpener = folderOpener;
        _jobLockPath = jobLockPath;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _settings = settingsStore.Load();

        Providers = providers.Select(p => new ProviderItem(p)).ToList();
        if (Providers.Count == 0)
            throw new ArgumentException("Minimal satu provider diperlukan.", nameof(providers));

        _format = OutputFormats.Parse(_settings.OutputFormat);
        _preferredComputeKey = _settings.ComputeOptionKey;

        _selectedProvider = Providers.FirstOrDefault(p =>
            p.Provider.Key.Equals(_settings.ProviderKey, StringComparison.OrdinalIgnoreCase)) ?? Providers[0];
        _saladApiKey = _settings.SaladApiKey;
        _saladOrganization = _settings.SaladOrganization;
        _saladProject = string.IsNullOrWhiteSpace(_settings.SaladProject) ? "default" : _settings.SaladProject;
        _saladCountryCodes = _settings.SaladCountryCodes;
        _saladPriority = string.IsNullOrWhiteSpace(_settings.SaladPriority) ? "medium" : _settings.SaladPriority;
        _runPodApiKey = _settings.RunPodApiKey;
        _gpuTwApiKey = _settings.GpuTwApiKey;
        _inputDirectory = _settings.InputDirectory;
        _outputDirectory = _settings.OutputDirectory;
        if (!string.IsNullOrWhiteSpace(_inputDirectory) && string.IsNullOrWhiteSpace(_outputDirectory))
        {
            _lastAutoOutput = Path.Combine(_inputDirectory, "ocr-output");
            _outputDirectory = _lastAutoOutput;
        }
        _includeSubfolders = _settings.IncludeSubfolders;
        _dpiText = _settings.Dpi.ToString(CultureInfo.InvariantCulture);
        _concurrencyText = _settings.Concurrency.ToString(CultureInfo.InvariantCulture);

        PopulateComputeOptions();
        ApplyTagCatalog(new ImageTagCatalog { Tags = ImageCatalog.FallbackTags }, fromRefresh: false);
        ImageTagStatus = "Daftar tag bawaan. Aplikasi memuat daftar terbaru dari Docker Hub secara otomatis.";
    }

    public bool IsSaladSelected => string.Equals(SelectedProvider?.Provider.Key, "salad", StringComparison.OrdinalIgnoreCase);
    public bool IsRunPodSelected => string.Equals(SelectedProvider?.Provider.Key, "runpod", StringComparison.OrdinalIgnoreCase);
    public bool IsGpuTwSelected => string.Equals(SelectedProvider?.Provider.Key, "gputw", StringComparison.OrdinalIgnoreCase);
    public bool IsNotRunning => !IsRunning;

    public bool IsExtractPage => CurrentPage == AppPage.Extract;
    public bool IsProviderPage => CurrentPage == AppPage.Provider;
    public bool IsAboutPage => CurrentPage == AppPage.About;

    public string CurrentPageTitle => CurrentPage switch
    {
        AppPage.Provider => "Provider GPU",
        AppPage.About => "Informasi",
        _ => "Proses OCR",
    };

    public string CurrentPageSubtitle => CurrentPage switch
    {
        AppPage.Provider => "Pilih provider cloud, isi kredensial, dan tentukan GPU yang akan digunakan.",
        AppPage.About => "Informasi aplikasi, kredit, privasi, auto-stop, dan lisensi.",
        _ => "Pilih folder, tentukan format hasil, lalu mulai pemrosesan OCR.",
    };

    public string SelectedImageTagDetails
    {
        get
        {
            if (SelectedImageTag is not { } t) return "";
            var parts = new List<string>();
            if (t.LastUpdatedUtc is { } updated)
                parts.Add($"Diperbarui {updated.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
            if (!string.IsNullOrWhiteSpace(t.Digest))
                parts.Add($"Digest {t.Digest}");
            return string.Join(" · ", parts);
        }
    }

    public bool HasSelectedImageTagDetails => !string.IsNullOrWhiteSpace(SelectedImageTagDetails);

    public string ActiveGpuStatusText =>
        SelectedComputeOption is { } option ? $"{option.Title} · Siap digunakan" : "Siap digunakan";

    public string ProgressFilesText => $"{Volatile.Read(ref _pCompletedFiles)}/{Volatile.Read(ref _pTotalFiles)}";
    public string ProgressPagesText => $"{Volatile.Read(ref _pCompletedPages)}/{Volatile.Read(ref _pTotalPages)}";
    public string ProgressElapsedText => CostEstimator.FormatDuration(_lastElapsed);
    public string ProgressPercentText => $"{ProgressPercent:0}%";

    partial void OnProgressPercentChanged(double value) => OnPropertyChanged(nameof(ProgressPercentText));

    public string ActiveGpuPriceText
    {
        get
        {
            if (SelectedComputeOption is not { } option) return "-";
            var item = FindGpuItem(option.Key);
            return item?.PriceText
                   ?? "$" + option.PricePerHour.ToString("0.00", CultureInfo.InvariantCulture) + "/jam";
        }
    }

    public string ActiveImageText => SelectedImageTag?.Name ?? ImageCatalog.FallbackTag;

    public bool HasOutputFolder => !string.IsNullOrWhiteSpace(LastOutputDirectory);

    partial void OnLastOutputDirectoryChanged(string value)
    {
        OnPropertyChanged(nameof(HasOutputFolder));
        OpenOutputFolderCommand.NotifyCanExecuteChanged();
    }

    bool CanOpenOutputFolder => HasOutputFolder;

    [RelayCommand(CanExecute = nameof(CanOpenOutputFolder))]
    void OpenOutputFolder()
    {
        if (string.IsNullOrWhiteSpace(LastOutputDirectory)) return;
        try
        {
            _folderOpener.OpenFolder(LastOutputDirectory);
        }
        catch (Exception ex)
        {
            SetError($"Gagal membuka folder hasil: {ex.Message}");
        }
    }

    public string PricingRefreshLabel => IsRefreshingPricing ? "Memuat…" : "Perbarui Harga dan Stok";

    public IBrush PricingStatusBrush =>
        PricingStatusIsError ? UiPalette.Danger : _hasLiveQuotes ? UiPalette.Success : UiPalette.Slate500;

    string StandarPresetKey => GpuPresets.StandarKey(SelectedProvider.Provider.Key);
    string CepatPresetKey => GpuPresets.CepatKey(SelectedProvider.Provider.Key);

    public bool IsStandarPresetSelected => string.Equals(SelectedComputeOption?.Key, StandarPresetKey, StringComparison.OrdinalIgnoreCase);
    public bool IsCepatPresetSelected => string.Equals(SelectedComputeOption?.Key, CepatPresetKey, StringComparison.OrdinalIgnoreCase);

    public string StandarPresetSubtitle => PresetSubtitle(StandarPresetKey);
    public string CepatPresetSubtitle => PresetSubtitle(CepatPresetKey);

    string PresetSubtitle(string key)
    {
        var item = FindGpuItem(key);
        if (item != null) return $"{item.PriceText} · {item.Title}";
        var option = ComputeOptions.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (option == null) return "";
        return "$" + option.PricePerHour.ToString("0.00", CultureInfo.InvariantCulture) + "/jam · " + option.Title;
    }

    GpuOptionItem? FindGpuItem(string key) =>
        GpuFamilies.SelectMany(f => f.Options).FirstOrDefault(i => i.Option.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public OutputFormat SelectedFormat => _format;

    public bool IsFormatJson
    {
        get => _format == OutputFormat.Json;
        set { if (value) SetFormat(OutputFormat.Json); }
    }

    public bool IsFormatMarkdown
    {
        get => _format == OutputFormat.Markdown;
        set { if (value) SetFormat(OutputFormat.Markdown); }
    }

    public bool IsFormatBoth
    {
        get => _format == OutputFormat.Both;
        set { if (value) SetFormat(OutputFormat.Both); }
    }

    public string SelectedImageRef
    {
        get
        {
            var name = SelectedImageTag?.Name ?? ImageCatalog.FallbackTag;
            try { return ImageCatalog.BuildImageRef(name); }
            catch { return ""; }
        }
    }

    internal Task? CurrentJobTask => _jobTask;

    void SetFormat(OutputFormat format)
    {
        if (_format == format) return;
        _format = format;
        OnPropertyChanged(nameof(SelectedFormat));
        OnPropertyChanged(nameof(IsFormatJson));
        OnPropertyChanged(nameof(IsFormatMarkdown));
        OnPropertyChanged(nameof(IsFormatBoth));
    }

    partial void OnCurrentPageChanged(AppPage value)
    {
        OnPropertyChanged(nameof(IsExtractPage));
        OnPropertyChanged(nameof(IsProviderPage));
        OnPropertyChanged(nameof(IsAboutPage));
        OnPropertyChanged(nameof(CurrentPageTitle));
        OnPropertyChanged(nameof(CurrentPageSubtitle));
    }

    partial void OnInputDirectoryChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (string.IsNullOrWhiteSpace(OutputDirectory) ||
            string.Equals(OutputDirectory, _lastAutoOutput, StringComparison.Ordinal))
        {
            _lastAutoOutput = Path.Combine(value.Trim(), "ocr-output");
            OutputDirectory = _lastAutoOutput;
        }
    }

    partial void OnSelectedProviderChanged(ProviderItem value)
    {
        OnPropertyChanged(nameof(IsSaladSelected));
        OnPropertyChanged(nameof(IsRunPodSelected));
        OnPropertyChanged(nameof(IsGpuTwSelected));
        HasConnectionTestError = false;
        HasConnectionTestSuccess = false;
        ConnectionTestMessage = "";
        _hasLiveQuotes = false;
        PricingStatusIsError = false;
        PricingStatusMessage = DefaultPricingNote;
        OnPropertyChanged(nameof(PricingStatusBrush));
        PopulateComputeOptions();
        RefreshPricingIfCredentialsAvailable();
    }

    partial void OnSelectedComputeOptionChanged(ComputeOption? value)
    {
        if (!_suppressComputePreferred && value != null) _preferredComputeKey = value.Key;
        SyncGpuSelection(value?.Key);
        UpdateComputePriceText();
        OnPropertyChanged(nameof(ActiveGpuStatusText));
        OnPropertyChanged(nameof(ActiveGpuPriceText));
        OnPropertyChanged(nameof(IsStandarPresetSelected));
        OnPropertyChanged(nameof(IsCepatPresetSelected));
    }

    partial void OnSelectedImageTagChanged(ImageTagInfo? value)
    {
        ImageTagWarning = value?.Warning ?? "";
        HasImageTagWarning = !string.IsNullOrWhiteSpace(ImageTagWarning);
        OnPropertyChanged(nameof(SelectedImageRef));
        OnPropertyChanged(nameof(SelectedImageTagDetails));
        OnPropertyChanged(nameof(HasSelectedImageTagDetails));
        OnPropertyChanged(nameof(ActiveImageText));
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotRunning));
        foreach (var item in GpuFamilies.SelectMany(f => f.Options))
            item.IsLocked = value;
        StartOcrCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        TestConnectionCommand.NotifyCanExecuteChanged();
        RefreshPricingCommand.NotifyCanExecuteChanged();
        RefreshTagsCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsTestingConnectionChanged(bool value) => TestConnectionCommand.NotifyCanExecuteChanged();

    partial void OnIsRefreshingPricingChanged(bool value)
    {
        OnPropertyChanged(nameof(PricingRefreshLabel));
        RefreshPricingCommand.NotifyCanExecuteChanged();
    }

    partial void OnSaladPriorityChanged(string value)
    {
        if (!IsSaladSelected || IsRunning || !HasSaladCredentials) return;
        _ = RefreshPricingAsync();
    }

    bool HasSaladCredentials =>
        !string.IsNullOrWhiteSpace(SaladApiKey) &&
        !string.IsNullOrWhiteSpace(SaladOrganization) &&
        !string.IsNullOrWhiteSpace(SaladProject);

    bool HasRunPodCredential => !string.IsNullOrWhiteSpace(RunPodApiKey);
    bool HasGpuTwCredential => !string.IsNullOrWhiteSpace(GpuTwApiKey);

    bool HasCredentialsFor(string providerKey) =>
        providerKey.ToLowerInvariant() switch
        {
            "salad" => HasSaladCredentials,
            "runpod" => HasRunPodCredential,
            "gputw" => HasGpuTwCredential,
            _ => false,
        };

    /// <summary>Refresh harga/stok otomatis saat startup atau ganti provider jika kredensial sudah lengkap.</summary>
    public void RefreshPricingIfCredentialsAvailable()
    {
        if (IsRunning || IsRefreshingPricing) return;
        var provider = SelectedProvider?.Provider;
        if (provider != null && HasCredentialsFor(provider.Key))
            _ = RefreshPricingAsync();
    }

    partial void OnPricingStatusIsErrorChanged(bool value) => OnPropertyChanged(nameof(PricingStatusBrush));

    [RelayCommand]
    void SelectStandar() => ApplyPreset(StandarPresetKey);

    [RelayCommand]
    void SelectCepat() => ApplyPreset(CepatPresetKey);

    void ApplyPreset(string key)
    {
        if (IsRunning) return;
        SelectComputeKey(key);
        if (IsSaladSelected && !string.Equals(SaladPriority, GpuPresets.SaladPresetPriority, StringComparison.OrdinalIgnoreCase))
            SaladPriority = GpuPresets.SaladPresetPriority;
    }

    void SelectComputeKey(string key)
    {
        if (IsRunning) return;
        var option = ComputeOptions.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (option != null) SelectedComputeOption = option;
    }

    bool CanRefreshPricing => !IsRunning && !IsRefreshingPricing;

    [RelayCommand(CanExecute = nameof(CanRefreshPricing))]
    async Task RefreshPricingAsync()
    {
        var provider = SelectedProvider.Provider;
        if (!TryBuildCredential(provider, out var credential, out var error))
        {
            PricingStatusIsError = true;
            PricingStatusMessage = error;
            return;
        }

        var previous = _pricingCts;
        var cts = new CancellationTokenSource();
        _pricingCts = cts;
        previous?.Cancel();

        IsRefreshingPricing = true;
        PricingStatusIsError = false;
        PricingStatusMessage = $"Mengambil harga dan stok terbaru dari {provider.DisplayName}…";
        try
        {
            var quotes = await provider.GetLivePricingAsync(credential, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested || !ReferenceEquals(SelectedProvider.Provider, provider))
                return;

            var byKey = quotes
                .Where(q => !string.IsNullOrWhiteSpace(q.ComputeOptionKey))
                .GroupBy(q => q.ComputeOptionKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var updated = 0;
            foreach (var item in GpuFamilies.SelectMany(f => f.Options))
            {
                if (!byKey.TryGetValue(item.Option.Key, out var quote)) continue;
                item.ApplyLiveQuote(quote);
                updated++;
            }

            // Jika GPU terpilih ternyata stok habis, pindah otomatis ke GPU tersedia
            // (utamakan preset Standar, lalu Cepat, lalu GPU tersedia pertama).
            string? autoSwitchedTo = null;
            var selectedItem = SelectedComputeOption is { } selected ? FindGpuItem(selected.Key) : null;
            if (selectedItem is { CanSelect: false })
            {
                var replacement =
                    FindGpuItem(StandarPresetKey) is { CanSelect: true } standar ? standar :
                    FindGpuItem(CepatPresetKey) is { CanSelect: true } cepat ? cepat :
                    GpuFamilies.SelectMany(f => f.Options).FirstOrDefault(o => o.CanSelect);
                if (replacement != null)
                {
                    SelectedComputeOption = replacement.Option;
                    autoSwitchedTo = replacement.Option.Title;
                }
            }

            _hasLiveQuotes = updated > 0;
            PricingStatusIsError = false;
            PricingStatusMessage = updated > 0
                ? $"Harga dan stok berhasil diperbarui dari {provider.DisplayName} ({updated} GPU) pada pukul {DateTime.Now:HH:mm}."
                : $"Data harga terbaru tidak tersedia dari {provider.DisplayName}; menggunakan estimasi statis.";
            if (autoSwitchedTo != null)
                PricingStatusMessage += $" GPU sebelumnya stok habis, otomatis beralih ke {autoSwitchedTo}.";
            OnPropertyChanged(nameof(PricingStatusBrush));
            OnPropertyChanged(nameof(StandarPresetSubtitle));
            OnPropertyChanged(nameof(CepatPresetSubtitle));
            OnPropertyChanged(nameof(ActiveGpuPriceText));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Dibatalkan karena ada refresh baru (ganti provider/prioritas).
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(SelectedProvider.Provider, provider))
            {
                PricingStatusIsError = true;
                PricingStatusMessage = $"Gagal memperbarui harga dan stok: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_pricingCts, cts))
            {
                _pricingCts = null;
                IsRefreshingPricing = false;
            }
            cts.Dispose();
        }
    }

    void SyncGpuSelection(string? selectedKey)
    {
        foreach (var item in GpuFamilies.SelectMany(f => f.Options))
            item.IsSelected = string.Equals(item.Option.Key, selectedKey, StringComparison.OrdinalIgnoreCase);
    }

    void SelectGpuOption(GpuOptionItem item)
    {
        if (IsRunning) return;
        SelectedComputeOption = item.Option;
    }

    [RelayCommand]
    void GoExtract()
    {
        SaveSettings();
        CurrentPage = AppPage.Extract;
    }

    [RelayCommand]
    void GoProvider()
    {
        SaveSettings();
        CurrentPage = AppPage.Provider;
    }

    [RelayCommand]
    void GoAbout()
    {
        SaveSettings();
        CurrentPage = AppPage.About;
    }

    [RelayCommand]
    void SelectSalad() => SelectProviderByKey("salad");

    [RelayCommand]
    void SelectRunPod() => SelectProviderByKey("runpod");

    [RelayCommand]
    void SelectGpuTw() => SelectProviderByKey("gputw");

    void SelectProviderByKey(string key)
    {
        if (IsRunning) return;
        var item = Providers.FirstOrDefault(p => p.Provider.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (item != null && !ReferenceEquals(item, SelectedProvider))
            SelectedProvider = item;
    }

    bool CanTestConnection => !IsRunning && !IsTestingConnection;

    [RelayCommand(CanExecute = nameof(CanTestConnection))]
    async Task TestConnectionAsync()
    {
        HasConnectionTestError = false;
        HasConnectionTestSuccess = false;
        ConnectionTestMessage = "";

        var provider = SelectedProvider.Provider;
        if (!TryBuildCredential(provider, out var credential, out var error))
        {
            ConnectionTestMessage = error;
            HasConnectionTestError = true;
            return;
        }

        IsTestingConnection = true;
        ConnectionTestMessage = $"Menguji koneksi {provider.DisplayName}…";
        var connectionOk = false;
        try
        {
            await provider.ValidateCredentialsAsync(credential).ConfigureAwait(true);
            ConnectionTestMessage = $"Koneksi ke {provider.DisplayName} berhasil. Kredensial valid.";
            HasConnectionTestSuccess = true;
            connectionOk = true;
        }
        catch (Exception ex)
        {
            ConnectionTestMessage = $"Tes koneksi gagal: {ex.Message}";
            HasConnectionTestError = true;
        }
        finally
        {
            IsTestingConnection = false;
        }

        // Setelah kredensial valid, langsung ambil harga/stok live supaya
        // daftar GPU tidak tertahan di harga estimasi statis.
        if (connectionOk) RefreshPricingIfCredentialsAvailable();
    }

    partial void OnIsRefreshingTagsChanged(bool value) => RefreshTagsCommand.NotifyCanExecuteChanged();

    void PopulateComputeOptions()
    {
        ComputeOptions.Clear();
        GpuFamilies.Clear();
        var provider = SelectedProvider?.Provider;
        if (provider != null)
        {
            foreach (var option in provider.ComputeOptions)
                ComputeOptions.Add(option);

            foreach (var group in ComputeOptions.GroupBy(o => string.IsNullOrWhiteSpace(o.FamilyKey) ? "gpu" : o.FamilyKey))
            {
                var familyKey = group.Key;
                var title = group.First().FamilyTitle;
                if (string.IsNullOrWhiteSpace(title))
                    title = familyKey;
                var badge = string.Equals(familyKey, "sm_120", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(familyKey, "sm120", StringComparison.OrdinalIgnoreCase)
                    ? "sm_120"
                    : "sm_89";
                GpuFamilies.Add(new GpuFamilyGroup
                {
                    FamilyKey = familyKey,
                    Title = title,
                    Subtitle = $"Arsitektur {badge}",
                    Options = group.Select(o => new GpuOptionItem(o, SelectGpuOption)).ToList(),
                });
            }
        }
        var selected = ComputeOptions.FirstOrDefault(o =>
                           o.Key.Equals(_preferredComputeKey, StringComparison.OrdinalIgnoreCase))
                       ?? ComputeOptions.FirstOrDefault();
        _suppressComputePreferred = true;
        try { SelectedComputeOption = selected; }
        finally { _suppressComputePreferred = false; }
        SyncGpuSelection(selected?.Key);
        UpdateComputePriceText();
        OnPropertyChanged(nameof(ActiveGpuStatusText));
        OnPropertyChanged(nameof(ActiveGpuPriceText));
        OnPropertyChanged(nameof(IsStandarPresetSelected));
        OnPropertyChanged(nameof(IsCepatPresetSelected));
        OnPropertyChanged(nameof(StandarPresetSubtitle));
        OnPropertyChanged(nameof(CepatPresetSubtitle));
    }

    void UpdateComputePriceText()
    {
        ComputePriceText = SelectedComputeOption is { } o
            ? $"{o.Title} · ${o.PricePerHour.ToString("0.00", CultureInfo.InvariantCulture)}/jam"
            : "";
    }

    void ApplyTagCatalog(ImageTagCatalog catalog, bool fromRefresh)
    {
        ImageTags.Clear();
        foreach (var tag in catalog.Tags)
            ImageTags.Add(tag);

        // Tag terbaru (urutan semver descending dari service) selalu dipilih otomatis.
        SelectedImageTag = ImageTags.FirstOrDefault();

        if (fromRefresh)
        {
            ImageTagStatus = catalog.UsedFallback
                ? $"Gagal memperbarui daftar tag: {catalog.Error}. Menggunakan daftar bawaan."
                : $"Daftar tag berhasil diperbarui dari Docker Hub ({ImageTags.Count} tag). Tag terbaru dipilih otomatis.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshTags))]
    async Task RefreshTagsAsync()
    {
        IsRefreshingTags = true;
        try
        {
            var catalog = await _imageTagService.GetTagsAsync().ConfigureAwait(true);
            ApplyTagCatalog(catalog, fromRefresh: true);
        }
        catch (Exception ex)
        {
            ApplyTagCatalog(new ImageTagCatalog
            {
                Tags = ImageCatalog.FallbackTags,
                UsedFallback = true,
                Error = ex.Message,
            }, fromRefresh: true);
        }
        finally
        {
            IsRefreshingTags = false;
        }
    }

    bool CanRefreshTags => !IsRefreshingTags && !IsRunning;

    [RelayCommand]
    async Task BrowseInputAsync()
    {
        if (IsRunning) return;
        var picked = await _folderPicker.PickFolderAsync("Pilih folder input", InputDirectory).ConfigureAwait(true);
        if (!IsRunning && !string.IsNullOrWhiteSpace(picked))
            InputDirectory = picked;
    }

    [RelayCommand]
    async Task BrowseOutputAsync()
    {
        if (IsRunning) return;
        var picked = await _folderPicker.PickFolderAsync("Pilih folder hasil", OutputDirectory).ConfigureAwait(true);
        if (!IsRunning && !string.IsNullOrWhiteSpace(picked))
            OutputDirectory = picked;
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    async Task StartOcrAsync()
    {
        if (IsRunning) return;
        ClearError();

        var provider = SelectedProvider.Provider;
        if (!TryBuildCredential(provider, out var credential, out var credError))
        {
            SetError(credError);
            return;
        }
        if (string.IsNullOrWhiteSpace(InputDirectory) || !Directory.Exists(InputDirectory))
        {
            SetError("Folder input belum dipilih atau tidak ditemukan.");
            return;
        }
        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            SetError("Folder hasil belum dipilih.");
            return;
        }

        // Selalu ambil daftar tag terbaru dari Docker Hub sebelum mulai,
        // agar perubahan image langsung terpakai tanpa perlu restart.
        await RefreshTagsAsync().ConfigureAwait(true);

        if (SelectedImageTag is null)
        {
            SetError("Tag image TurboOCR belum dipilih.");
            return;
        }
        string imageRef;
        try
        {
            imageRef = ImageCatalog.BuildImageRef(SelectedImageTag.Name);
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
            return;
        }
        if (!int.TryParse(DpiText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var dpi) || dpi < 50 || dpi > 300)
        {
            SetError("DPI harus berupa angka antara 50 dan 300.");
            return;
        }
        if (!int.TryParse(ConcurrencyText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var concurrency) || concurrency < 1 || concurrency > 16)
        {
            SetError("Concurrency harus berupa angka antara 1 dan 16.");
            return;
        }
        if (SelectedComputeOption is null)
        {
            SetError("GPU belum dipilih.");
            return;
        }
        var gpuItem = FindGpuItem(SelectedComputeOption.Key);
        if (gpuItem is { CanSelect: false })
        {
            SetError("GPU yang dipilih sedang tidak tersedia (stok habis). Silakan pilih GPU lain terlebih dahulu.");
            return;
        }

        SaveSettings();

        Warnings.Clear();
        HasWarnings = false;
        HasSummary = false;
        SummaryText = "Belum ada hasil.";
        SummaryDetailText = "";
        LastOutputDirectory = "";
        ProgressPercent = 0;
        ProgressText = "0/0 file · 0/0 halaman · 00:00";
        CurrentFileText = "";
        HasCurrentFile = false;
        PhaseText = "Menyiapkan…";

        _cts = new CancellationTokenSource();
        var effectiveComputeOption = gpuItem is null
            ? SelectedComputeOption
            : new ComputeOption
            {
                Key = SelectedComputeOption.Key,
                Title = SelectedComputeOption.Title,
                Subtitle = SelectedComputeOption.Subtitle,
                FamilyKey = SelectedComputeOption.FamilyKey,
                FamilyTitle = SelectedComputeOption.FamilyTitle,
                VramGb = SelectedComputeOption.VramGb,
                PricePerHour = gpuItem.EffectivePricePerHour,
                DefaultConcurrency = SelectedComputeOption.DefaultConcurrency,
            };

        var request = new OcrJobRequest
        {
            Provider = provider,
            Credential = credential,
            ComputeOption = effectiveComputeOption,
            ImageRef = imageRef,
            InputDirectory = InputDirectory.Trim(),
            OutputDirectory = OutputDirectory.Trim(),
            IncludeSubfolders = IncludeSubfolders,
            Format = SelectedFormat,
            Dpi = dpi,
            Concurrency = concurrency,
            Progress = CreateProgress(),
        };

        var jobLock = JobLock.TryAcquire(_jobLockPath);
        if (jobLock is null)
        {
            SetError("Masih ada proses OCR yang sedang berjalan (Desktop atau MCP). Tunggu sampai selesai.");
            return;
        }
        _jobLock = jobLock;

        _pCompletedFiles = 0;
        _pTotalFiles = 0;
        _pCompletedPages = 0;
        _pTotalPages = 0;
        _pProcessedUnits = 0;
        _pTotalUnits = 0;
        _lastElapsed = TimeSpan.Zero;
        HasProgress = true;
        OnPropertyChanged(nameof(ProgressFilesText));
        OnPropertyChanged(nameof(ProgressPagesText));
        OnPropertyChanged(nameof(ProgressElapsedText));
        _runStartedTimestamp = _timeProvider.GetTimestamp();
        _tickerCts = new CancellationTokenSource();
        _tickerTask = RunElapsedTickerAsync(_tickerCts.Token);

        IsRunning = true;
        _jobTask = _jobService.RunAsync(request, _cts.Token);
        try
        {
            var summary = await _jobTask.ConfigureAwait(true);
            ApplySummary(summary);
        }
        catch (OperationCanceledException)
        {
            PhaseText = "Dibatalkan.";
            Warnings.Add("Proses dibatalkan.");
            HasWarnings = true;
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
            PhaseText = "Gagal.";
        }
        finally
        {
            IsRunning = false;
            _tickerCts?.Cancel();
            if (_tickerTask is not null)
            {
                try { await _tickerTask.ConfigureAwait(true); }
                catch { /* ticker berhenti saat dibatalkan */ }
            }
            _tickerTask = null;
            _tickerCts?.Dispose();
            _tickerCts = null;
            _cts?.Dispose();
            _cts = null;
            _jobLock?.Dispose();
            _jobLock = null;
        }
    }

    async Task RunElapsedTickerAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _timeProvider);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(true))
                UpdateProgressText(_timeProvider.GetElapsedTime(_runStartedTimestamp));
        }
        catch (OperationCanceledException)
        {
            // selesai saat job berhenti
        }
    }

    void UpdateProgressText(TimeSpan elapsed)
    {
        _lastElapsed = elapsed;
        ProgressText =
            $"{Volatile.Read(ref _pCompletedFiles)}/{Volatile.Read(ref _pTotalFiles)} file · " +
            $"{Volatile.Read(ref _pCompletedPages)}/{Volatile.Read(ref _pTotalPages)} halaman · " +
            $"{CostEstimator.FormatDuration(elapsed)}";
        OnPropertyChanged(nameof(ProgressFilesText));
        OnPropertyChanged(nameof(ProgressPagesText));
        OnPropertyChanged(nameof(ProgressElapsedText));
    }

    bool CanStart => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    async Task CancelAsync()
    {
        if (!IsRunning) return;

        var confirmed = await _confirmDialog.ConfirmAsync(
            "Batalkan Proses?",
            "Proses OCR sedang berjalan. Jika dibatalkan, box akan dihapus otomatis dan hasil yang belum selesai tidak disimpan.",
            "Ya, Batalkan",
            "Kembali").ConfigureAwait(true);
        if (!confirmed || !IsRunning) return;

        try { _cts?.Cancel(); }
        catch { /* already disposed */ }
        PhaseText = "Membatalkan… menghapus box…";
    }

    bool CanCancel => IsRunning;

    IProgress<JobProgress> CreateProgress()
    {
        var context = SynchronizationContext.Current;
        return context is null
            ? new InlineProgress(OnProgress)
            : new Progress<JobProgress>(OnProgress);
    }

    sealed class InlineProgress : IProgress<JobProgress>
    {
        readonly Action<JobProgress> _handler;
        public InlineProgress(Action<JobProgress> handler) => _handler = handler;
        public void Report(JobProgress value) => _handler(value);
    }

    void OnProgress(JobProgress progress)
    {
        Volatile.Write(ref _pCompletedFiles, progress.CompletedFiles);
        Volatile.Write(ref _pTotalFiles, progress.TotalFiles);
        Volatile.Write(ref _pCompletedPages, progress.CompletedPages);
        Volatile.Write(ref _pTotalPages, progress.TotalPages);
        Volatile.Write(ref _pProcessedUnits, progress.ProcessedPageUnits);
        Volatile.Write(ref _pTotalUnits, progress.TotalPageUnits);
        UpdateProgressText(progress.Elapsed);
        PhaseText = progress.Phase;
        CurrentFileText = progress.CurrentFile ?? "";
        HasCurrentFile = !string.IsNullOrWhiteSpace(CurrentFileText);
        ProgressPercent = progress.TotalPageUnits > 0
            ? Math.Clamp(100.0 * progress.ProcessedPageUnits / progress.TotalPageUnits, 0, 100)
            : 0;
    }

    void ApplySummary(OcrJobSummary summary)
    {
        HasSummary = true;
        Warnings.Clear();

        if (!string.IsNullOrWhiteSpace(summary.FatalError))
            SetError(summary.FatalError);

        // Selesai sukses (atau selesai dengan sebagian file gagal): tampilkan jumlah
        // halaman aktual dari server, bukan estimasi heuristik awal.
        if (!summary.Cancelled && string.IsNullOrWhiteSpace(summary.FatalError))
        {
            Volatile.Write(ref _pCompletedPages, summary.TotalPages);
            Volatile.Write(ref _pTotalPages, summary.TotalPages);
            UpdateProgressText(_lastElapsed);
        }

        SummaryText =
            $"Hasil: {summary.Files.Count} file · {summary.SucceededFiles} berhasil · {summary.FailedFiles} gagal · " +
            $"{summary.TotalPages} halaman · {summary.TablePages} halaman bertabel";
        SummarySucceededText = summary.SucceededFiles.ToString(CultureInfo.InvariantCulture);
        SummaryFailedText = summary.FailedFiles.ToString(CultureInfo.InvariantCulture);
        SummaryTablePagesText = $"{summary.TablePages}/{summary.TotalPages}";
        var outputDir = OutputDirectory.Trim();
        LastOutputDirectory = summary.Files.Count > 0 && Directory.Exists(outputDir) ? outputDir : "";
        var fromProvider = summary.BillingSource == BillingSourceKind.Provider;
        var billingDurationLabel = fromProvider ? "Durasi tertagih (API)" : "Durasi tertagih";
        var costLabel = fromProvider ? "Biaya box (API)" : "Estimasi biaya box";
        SummaryDetailText =
            $"Durasi proses: {CostEstimator.FormatDuration(summary.Duration)} · " +
            $"{billingDurationLabel}: {CostEstimator.FormatDuration(summary.BillingDuration)} · " +
            $"{costLabel}: {CostEstimator.FormatUsd(summary.EstimatedCostUsd)} " +
            $"({summary.ComputeOptionTitle}, ${summary.PricePerHour.ToString("0.00", CultureInfo.InvariantCulture)}/jam)";

        if (!string.IsNullOrWhiteSpace(summary.CleanupWarning))
            Warnings.Add("Penghapusan otomatis: " + summary.CleanupWarning);
        if (summary.Cancelled)
        {
            PhaseText = "Dibatalkan — box telah dihapus secara otomatis.";
            Warnings.Add("Proses dibatalkan; hasil parsial tetap disimpan.");
        }
        else if (string.IsNullOrWhiteSpace(summary.FatalError))
        {
            PhaseText = "Selesai — box telah dihapus secara otomatis.";
        }
        else
        {
            PhaseText = "Gagal.";
        }

        foreach (var file in summary.Files)
        {
            if (!file.Success)
                Warnings.Add($"Gagal: {file.RelativePath} — {file.Error}");
            else if (file.TablePages == 0)
                Warnings.Add($"0 tabel: {file.RelativePath} — dokumen mungkin bukan dokumen bertabel atau OCR gagal mendeteksi tabel.");
        }
        HasWarnings = Warnings.Count > 0;
    }

    bool TryBuildCredential(ICloudProvider provider, out ProviderCredential credential, out string error) =>
        ProviderCredentialResolver.TryBuild(
            provider,
            SaladApiKey,
            SaladOrganization,
            SaladProject,
            SaladCountryCodes,
            SaladPriority,
            RunPodApiKey,
            GpuTwApiKey,
            out credential,
            out error);

    void SetError(string message)
    {
        ErrorMessage = message;
        HasError = !string.IsNullOrWhiteSpace(message);
    }

    void ClearError()
    {
        ErrorMessage = "";
        HasError = false;
    }

    public void SaveSettings()
    {
        int.TryParse(DpiText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var dpi);
        if (dpi < 50 || dpi > 300) dpi = 120;
        int.TryParse(ConcurrencyText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var concurrency);
        if (concurrency < 1 || concurrency > 16) concurrency = 12;

        var settings = new AppSettings
        {
            ProviderKey = SelectedProvider.Provider.Key,
            RunPodApiKey = RunPodApiKey,
            GpuTwApiKey = GpuTwApiKey,
            SaladApiKey = SaladApiKey,
            SaladOrganization = SaladOrganization,
            SaladProject = SaladProject,
            SaladCountryCodes = SaladCountryCodes,
            SaladPriority = SaladPriority,
            ImageTag = SelectedImageTag?.Name ?? ImageCatalog.FallbackTag,
            ComputeOptionKey = SelectedComputeOption?.Key ?? _preferredComputeKey,
            InputDirectory = InputDirectory,
            OutputDirectory = OutputDirectory,
            IncludeSubfolders = IncludeSubfolders,
            OutputFormat = OutputFormats.ToSetting(SelectedFormat),
            Dpi = dpi,
            Concurrency = concurrency,
        };
        _settings = settings;
        try
        {
            _settingsStore.Save(settings);
        }
        catch
        {
            // Kegagalan menulis settings tidak boleh membuat UI crash.
        }
    }

    /// <summary>Batalkan job aktif (jika ada) dan tunggu auto-stop box selesai, maksimal timeout.</summary>
    public async Task<bool> ShutdownAsync(TimeSpan timeout)
    {
        SaveSettings();
        var job = _jobTask;
        if (job is null || job.IsCompleted) return true;
        try { _cts?.Cancel(); }
        catch { /* already disposed */ }
        var completed = await Task.WhenAny(job, Task.Delay(timeout)).ConfigureAwait(false) == job;
        return completed;
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); }
        catch { /* already disposed */ }
        try { _tickerCts?.Cancel(); }
        catch { /* already disposed */ }
        _cts?.Dispose();
        _cts = null;
        _tickerCts?.Dispose();
        _tickerCts = null;
        _jobLock?.Dispose();
        _jobLock = null;
    }
}
