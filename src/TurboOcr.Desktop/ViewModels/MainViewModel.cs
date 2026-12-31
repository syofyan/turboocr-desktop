using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TurboOcr.Desktop.Application;
using TurboOcr.Desktop.Application.Ports;
using TurboOcr.Desktop.Domain;

namespace TurboOcr.Desktop.ViewModels;

public enum AppPage
{
    Extract,
    Provider,
    Image,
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
    public string Title => Option.Title;
    public string VramText => Option.VramGb > 0 ? $"{Option.VramGb} GB VRAM" : Option.Subtitle;
    public string PriceText => $"≈ ${Option.PricePerHour.ToString("0.00", CultureInfo.InvariantCulture)}/jam";
    public string Badge => Option.IsRecommended ? "Rekomendasi" : "";
    public bool HasBadge => Option.IsRecommended;
    public IRelayCommand SelectCommand { get; }

    [ObservableProperty] private bool _isSelected;

    public GpuOptionItem(ComputeOption option, Action<GpuOptionItem> onSelect)
    {
        Option = option;
        SelectCommand = new RelayCommand(() => onSelect(this));
    }
}

public sealed class GpuFamilyGroup
{
    public string Title { get; init; } = "";
    public IReadOnlyList<GpuOptionItem> Options { get; init; } = Array.Empty<GpuOptionItem>();
}

public sealed partial class MainViewModel : ObservableObject
{
    readonly ISettingsStore _settingsStore;
    readonly IImageTagService _imageTagService;
    readonly IFolderPicker _folderPicker;
    readonly OcrJobService _jobService;

    AppSettings _settings;
    OutputFormat _format;
    string _preferredImageTag;
    string _preferredComputeKey;
    CancellationTokenSource? _cts;
    Task<OcrJobSummary>? _jobTask;
    bool _suppressComputePreferred;
    bool _suppressTagPreferred;
    string _lastAutoOutput = "";

    public IReadOnlyList<ProviderItem> Providers { get; }
    public IReadOnlyList<string> Priorities { get; } = new[] { "low", "medium", "high", "batch" };

    [ObservableProperty] private AppPage _currentPage = AppPage.Extract;
    [ObservableProperty] private ProviderItem _selectedProvider;

    [ObservableProperty] private string _saladApiKey = "";
    [ObservableProperty] private string _saladOrganization = "";
    [ObservableProperty] private string _saladProject = "default";
    [ObservableProperty] private string _saladCountryCodes = CountryCodeList.Default;
    [ObservableProperty] private string _saladPriority = "low";

    [ObservableProperty] private string _runPodApiKey = "";

    public ObservableCollection<ComputeOption> ComputeOptions { get; } = new();
    public ObservableCollection<GpuFamilyGroup> GpuFamilies { get; } = new();
    [ObservableProperty] private ComputeOption? _selectedComputeOption;
    [ObservableProperty] private string _computePriceText = "";

    [ObservableProperty] private bool _isTestingConnection;
    [ObservableProperty] private string _connectionTestMessage = "";
    [ObservableProperty] private bool _hasConnectionTestError;
    [ObservableProperty] private bool _hasConnectionTestSuccess;

    public ObservableCollection<ImageTagInfo> ImageTags { get; } = new();
    [ObservableProperty] private ImageTagInfo? _selectedImageTag;
    [ObservableProperty] private string _imageTagStatus = "";
    [ObservableProperty] private string _imageTagWarning = "";
    [ObservableProperty] private bool _hasImageTagWarning;
    [ObservableProperty] private bool _isRefreshingTags;

    [ObservableProperty] private string _inputDirectory = "";
    [ObservableProperty] private string _outputDirectory = "";
    [ObservableProperty] private bool _includeSubfolders;
    [ObservableProperty] private string _dpiText = "120";
    [ObservableProperty] private string _concurrencyText = "12";

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _phaseText = "Siap.";
    [ObservableProperty] private string _progressText = "0/0 file · 0/0 halaman · 00:00";
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _summaryText = "Belum ada hasil.";
    [ObservableProperty] private string _summaryDetailText = "";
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
        OcrJobService jobService)
    {
        _settingsStore = settingsStore;
        _imageTagService = imageTagService;
        _folderPicker = folderPicker;
        _jobService = jobService;
        _settings = settingsStore.Load();

        Providers = providers.Select(p => new ProviderItem(p)).ToList();
        if (Providers.Count == 0)
            throw new ArgumentException("Minimal satu provider diperlukan.", nameof(providers));

        _format = OutputFormats.Parse(_settings.OutputFormat);
        _preferredImageTag = _settings.ImageTag;
        _preferredComputeKey = _settings.ComputeOptionKey;

        _selectedProvider = Providers.FirstOrDefault(p =>
            p.Provider.Key.Equals(_settings.ProviderKey, StringComparison.OrdinalIgnoreCase)) ?? Providers[0];
        _saladApiKey = _settings.SaladApiKey;
        _saladOrganization = _settings.SaladOrganization;
        _saladProject = string.IsNullOrWhiteSpace(_settings.SaladProject) ? "default" : _settings.SaladProject;
        _saladCountryCodes = _settings.SaladCountryCodes;
        _saladPriority = string.IsNullOrWhiteSpace(_settings.SaladPriority) ? "low" : _settings.SaladPriority;
        _runPodApiKey = _settings.RunPodApiKey;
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
        ImageTagStatus = "Daftar tag bawaan. Klik Refresh untuk mengambil daftar terbaru dari Docker Hub.";
    }

    public bool IsSaladSelected => string.Equals(SelectedProvider?.Provider.Key, "salad", StringComparison.OrdinalIgnoreCase);
    public bool IsRunPodSelected => string.Equals(SelectedProvider?.Provider.Key, "runpod", StringComparison.OrdinalIgnoreCase);
    public bool IsNotRunning => !IsRunning;

    public bool IsExtractPage => CurrentPage == AppPage.Extract;
    public bool IsProviderPage => CurrentPage == AppPage.Provider;
    public bool IsImagePage => CurrentPage == AppPage.Image;
    public bool IsAboutPage => CurrentPage == AppPage.About;

    public string CurrentPageTitle => CurrentPage switch
    {
        AppPage.Provider => "Provider & GPU",
        AppPage.Image => "Image TurboOCR",
        AppPage.About => "Tentang & Kredit",
        _ => "Ekstraksi PDF",
    };

    public string CurrentPageSubtitle => CurrentPage switch
    {
        AppPage.Provider => "Pilih provider cloud, isi kredensial, dan tentukan GPU yang dipakai.",
        AppPage.Image => "Pilih versi image TurboOCR yang akan dijalankan di box.",
        AppPage.About => "Kredit, privasi, auto-stop, dan lisensi aplikasi.",
        _ => "Pilih folder PDF, tentukan format hasil, lalu mulai OCR.",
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
            var name = SelectedImageTag?.Name ?? _preferredImageTag;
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
        OnPropertyChanged(nameof(IsImagePage));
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
        HasConnectionTestError = false;
        HasConnectionTestSuccess = false;
        ConnectionTestMessage = "";
        PopulateComputeOptions();
    }

    partial void OnSelectedComputeOptionChanged(ComputeOption? value)
    {
        if (!_suppressComputePreferred && value != null) _preferredComputeKey = value.Key;
        SyncGpuSelection(value?.Key);
        UpdateComputePriceText();
    }

    partial void OnSelectedImageTagChanged(ImageTagInfo? value)
    {
        if (!_suppressTagPreferred && value != null) _preferredImageTag = value.Name;
        ImageTagWarning = value?.Warning ?? "";
        HasImageTagWarning = !string.IsNullOrWhiteSpace(ImageTagWarning);
        OnPropertyChanged(nameof(SelectedImageRef));
        OnPropertyChanged(nameof(SelectedImageTagDetails));
        OnPropertyChanged(nameof(HasSelectedImageTagDetails));
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotRunning));
        StartOcrCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        TestConnectionCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsTestingConnectionChanged(bool value) => TestConnectionCommand.NotifyCanExecuteChanged();

    void SyncGpuSelection(string? selectedKey)
    {
        foreach (var item in GpuFamilies.SelectMany(f => f.Options))
            item.IsSelected = string.Equals(item.Option.Key, selectedKey, StringComparison.OrdinalIgnoreCase);
    }

    void SelectGpuOption(GpuOptionItem item)
    {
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
    void GoImage()
    {
        SaveSettings();
        CurrentPage = AppPage.Image;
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

    void SelectProviderByKey(string key)
    {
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
        try
        {
            await provider.ValidateCredentialsAsync(credential).ConfigureAwait(true);
            ConnectionTestMessage = $"Koneksi {provider.DisplayName} berhasil. Kredensial valid.";
            HasConnectionTestSuccess = true;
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
                var title = group.First().FamilyTitle;
                if (string.IsNullOrWhiteSpace(title))
                    title = group.Key;
                GpuFamilies.Add(new GpuFamilyGroup
                {
                    Title = title,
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

        var chosen = ImageTags.FirstOrDefault(t => t.Name.Equals(_preferredImageTag, StringComparison.OrdinalIgnoreCase))
                     ?? ImageTags.FirstOrDefault(t => t.IsRecommended)
                     ?? ImageTags.FirstOrDefault();
        SetSelectedImageTagProgrammatic(chosen);

        if (fromRefresh)
        {
            ImageTagStatus = catalog.UsedFallback
                ? $"Gagal memperbarui daftar tag: {catalog.Error}. Memakai daftar bawaan."
                : $"Daftar tag diperbarui dari Docker Hub ({ImageTags.Count} tag).";
        }
    }

    void SetSelectedImageTagProgrammatic(ImageTagInfo? tag)
    {
        _suppressTagPreferred = true;
        try { SelectedImageTag = tag; }
        finally { _suppressTagPreferred = false; }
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

    bool CanRefreshTags => !IsRefreshingTags;

    [RelayCommand]
    async Task BrowseInputAsync()
    {
        var picked = await _folderPicker.PickFolderAsync("Pilih folder PDF", InputDirectory).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(picked))
            InputDirectory = picked;
    }

    [RelayCommand]
    async Task BrowseOutputAsync()
    {
        var picked = await _folderPicker.PickFolderAsync("Pilih folder hasil", OutputDirectory).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(picked))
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
            SetError("Folder input PDF belum dipilih atau tidak ditemukan.");
            return;
        }
        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            SetError("Folder hasil belum dipilih.");
            return;
        }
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
            SetError("DPI harus berupa angka 50–300.");
            return;
        }
        if (!int.TryParse(ConcurrencyText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var concurrency) || concurrency < 1 || concurrency > 16)
        {
            SetError("Concurrency harus berupa angka 1–16.");
            return;
        }
        if (SelectedComputeOption is null)
        {
            SetError("Opsi GPU belum dipilih.");
            return;
        }

        SaveSettings();

        Warnings.Clear();
        HasWarnings = false;
        HasSummary = false;
        SummaryText = "Belum ada hasil.";
        SummaryDetailText = "";
        ProgressPercent = 0;
        ProgressText = "0/0 file · 0/0 halaman · 00:00";
        PhaseText = "Menyiapkan…";

        _cts = new CancellationTokenSource();
        var request = new OcrJobRequest
        {
            Provider = provider,
            Credential = credential,
            ComputeOption = SelectedComputeOption,
            ImageRef = imageRef,
            InputDirectory = InputDirectory.Trim(),
            OutputDirectory = OutputDirectory.Trim(),
            IncludeSubfolders = IncludeSubfolders,
            Format = SelectedFormat,
            Dpi = dpi,
            Concurrency = concurrency,
            Progress = CreateProgress(),
        };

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
            _cts?.Dispose();
            _cts = null;
        }
    }

    bool CanStart => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    void Cancel()
    {
        try { _cts?.Cancel(); }
        catch { /* already disposed */ }
        PhaseText = "Membatalkan… menghentikan box…";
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
        ProgressText =
            $"{progress.CompletedFiles}/{progress.TotalFiles} file · " +
            $"{progress.ProcessedPageUnits}/{progress.TotalPageUnits} halaman · " +
            $"{CostEstimator.FormatDuration(progress.Elapsed)}";
        PhaseText = string.IsNullOrWhiteSpace(progress.CurrentFile)
            ? progress.Phase
            : $"{progress.Phase} ({progress.CurrentFile})";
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

        SummaryText =
            $"Hasil: {summary.Files.Count} file · {summary.TotalPages} halaman · " +
            $"{summary.TablePages} halaman bertabel · {summary.FailedFiles} gagal";
        SummaryDetailText =
            $"Durasi: {CostEstimator.FormatDuration(summary.Duration)} · " +
            $"Estimasi biaya box: {CostEstimator.FormatUsd(summary.EstimatedCostUsd)} " +
            $"({summary.ComputeOptionTitle}, ${summary.PricePerHour.ToString("0.00", CultureInfo.InvariantCulture)}/jam)";

        if (!string.IsNullOrWhiteSpace(summary.CleanupWarning))
            Warnings.Add("Auto-stop: " + summary.CleanupWarning);
        if (summary.Cancelled)
        {
            PhaseText = "Dibatalkan — box dihentikan otomatis.";
            Warnings.Add("Proses dibatalkan; hasil parsial tetap disimpan.");
        }
        else if (string.IsNullOrWhiteSpace(summary.FatalError))
        {
            PhaseText = "Selesai — box dihentikan otomatis.";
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
                Warnings.Add($"0 tabel: {file.RelativePath} — kemungkinan bukan dokumen bertabel atau OCR gagal mendeteksi.");
        }
        HasWarnings = Warnings.Count > 0;
    }

    bool TryBuildCredential(ICloudProvider provider, out ProviderCredential credential, out string error)
    {
        credential = new ProviderCredential();
        error = "";
        if (provider.Key.Equals("salad", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(SaladApiKey)) { error = "SaladCloud API key belum diisi."; return false; }
            if (string.IsNullOrWhiteSpace(SaladOrganization)) { error = "Organization Name SaladCloud belum diisi."; return false; }
            if (string.IsNullOrWhiteSpace(SaladProject)) { error = "Project Name SaladCloud belum diisi."; return false; }
            var (codes, codeError) = CountryCodeList.Parse(SaladCountryCodes);
            if (codeError != null) { error = codeError; return false; }
            credential = new ProviderCredential
            {
                ApiKey = SaladApiKey.Trim(),
                Organization = SaladOrganization.Trim(),
                Project = SaladProject.Trim(),
                CountryCodes = codes,
                Priority = string.IsNullOrWhiteSpace(SaladPriority) ? "low" : SaladPriority.Trim(),
            };
            return true;
        }
        if (provider.Key.Equals("runpod", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(RunPodApiKey)) { error = "RunPod API key belum diisi."; return false; }
            credential = new ProviderCredential { ApiKey = RunPodApiKey.Trim() };
            return true;
        }
        error = $"Provider tidak dikenal: {provider.Key}";
        return false;
    }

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
            SaladApiKey = SaladApiKey,
            SaladOrganization = SaladOrganization,
            SaladProject = SaladProject,
            SaladCountryCodes = SaladCountryCodes,
            SaladPriority = SaladPriority,
            ImageTag = SelectedImageTag?.Name ?? _preferredImageTag,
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
}
