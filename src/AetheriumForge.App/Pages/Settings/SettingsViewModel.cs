using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using AetheriumForge.App.Pages.Models;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Pipeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog.Events;

namespace AetheriumForge.App.Pages.Settings;

/// <summary>One choice of the adapter list.</summary>
/// <param name="Key">The adapter key (<see cref="ForgeSettingsResolver.AdapterKey"/>), or <see langword="null"/> for automatic.</param>
/// <param name="Label">The text shown.</param>
public sealed record AdapterOption(string? Key, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>One choice of the precision override.</summary>
/// <param name="Value">The precision (<c>fp32</c> or <c>fp16</c>), or <see langword="null"/> for the auto profile.</param>
/// <param name="Label">The text shown.</param>
public sealed record PrecisionOption(string? Value, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>What the next run uses for one installed model family, and where each value comes from.</summary>
/// <param name="Source">The family row of the Models page (calibration and its command).</param>
/// <param name="ProfileText">The stored auto profile.</param>
/// <param name="PrecisionText">The precision the next run uses.</param>
/// <param name="TileText">The tile size the next run uses.</param>
public sealed record EffectiveGpuRow(GpuFamilyRow Source, string ProfileText, string PrecisionText, string TileText)
{
    /// <summary>Gets the model family.</summary>
    public string Family => Source.Family;
}

/// <summary>
/// Models &amp; GPU → Settings (IMPLEMENTATION_GUIDE §14 "Settings", §9 "GPU auto profile"): the GPU adapter and its auto profile with
/// Recalibrate and manual overrides, processing (tile overlap, workers), tools (texconv, models folder), logging and appearance.
/// </summary>
/// <remarks>
/// <para>Edits are a draft until Apply (the <see cref="IUnsavedChangesTracker"/> asks before leaving Models &amp; GPU with unsaved edits). Applied
/// values are read by the next run, never by a run in progress. The log level and the theme apply at once.</para>
/// <para>The calibration itself (with the GPU work lock and the "locked while forging" rule) belongs to <see cref="ModelsViewModel"/>; this
/// page shows its family rows.</para>
/// </remarks>
public sealed partial class SettingsViewModel : ObservableObject, IUnsavedChangesTracker
{
    /// <summary>The note shown next to Apply.</summary>
    public const string NextRunNote = "Applied settings take effect for the next run, never for a run in progress.";

    /// <summary>Why Recalibrate is locked during a run.</summary>
    public const string RecalibrateLockedReason = "A run is forging: Recalibrate is locked until it ends (calibration needs the GPU to itself).";

    private static readonly HashSet<string> _draftProperties = new(StringComparer.Ordinal)
    {
        nameof(SelectedAdapter), nameof(SelectedPrecision), nameof(IsTileOverrideEnabled), nameof(TileSizeOverride), nameof(TileOverlap),
        nameof(DecodeWorkers), nameof(PostProcessWorkers), nameof(EncodeWorkers), nameof(TexconvPath), nameof(ModelsFolder), nameof(SelectedLogLevel),
    };

    private readonly IForgeSettingsService _settings;
    private readonly IGpuAdapterProvider _adapterProvider;
    private readonly ISettingsPageServices _services;
    private readonly IThemeService? _themeService;
    private readonly IForgeRunner? _runner;
    private readonly Func<bool> _hasActiveDownloads;
    private readonly Func<string, bool> _fileExists;
    private readonly string _logFolder;
    private readonly Action<Action> _post;
    private readonly ILogger _logger;
    private ForgeSettings _saved = ForgeSettings.Default;
    private IReadOnlyList<GpuAdapterInfo> _adapters = [];
    private bool _loading;

    /// <summary>Gets or sets the adapter choice.</summary>
    [ObservableProperty]
    private AdapterOption? _selectedAdapter;

    /// <summary>Gets or sets the precision override choice.</summary>
    [ObservableProperty]
    private PrecisionOption? _selectedPrecision;

    /// <summary>Gets or sets a value indicating whether the tile size is overridden.</summary>
    [ObservableProperty]
    private bool _isTileOverrideEnabled;

    /// <summary>Gets or sets the tile size override.</summary>
    [ObservableProperty]
    private decimal? _tileSizeOverride = ForgeSettingLimits.DefaultTileSize;

    /// <summary>Gets or sets the tile overlap; empty uses the default.</summary>
    [ObservableProperty]
    private decimal? _tileOverlap;

    /// <summary>Gets or sets the decode workers; empty uses the default.</summary>
    [ObservableProperty]
    private decimal? _decodeWorkers;

    /// <summary>Gets or sets the post-process workers; empty uses the default.</summary>
    [ObservableProperty]
    private decimal? _postProcessWorkers;

    /// <summary>Gets or sets the encode workers; empty uses the default.</summary>
    [ObservableProperty]
    private decimal? _encodeWorkers;

    /// <summary>Gets or sets the texconv path; empty uses the bundled texconv.</summary>
    [ObservableProperty]
    private string _texconvPath = string.Empty;

    /// <summary>Gets or sets the models folder; empty uses the default folder.</summary>
    [ObservableProperty]
    private string _modelsFolder = string.Empty;

    /// <summary>Gets or sets the log level.</summary>
    [ObservableProperty]
    private LogEventLevel _selectedLogLevel = ForgeSettingLimits.DefaultLogLevel;

    /// <summary>Gets or sets the tile size error, or <see langword="null"/>.</summary>
    [ObservableProperty]
    private string? _tileError;

    /// <summary>Gets or sets the processing error (overlap or workers), or <see langword="null"/>.</summary>
    [ObservableProperty]
    private string? _processingError;

    /// <summary>Gets or sets the texconv error, or <see langword="null"/>.</summary>
    [ObservableProperty]
    private string? _texconvError;

    /// <summary>Gets or sets the models folder error, or <see langword="null"/>.</summary>
    [ObservableProperty]
    private string? _modelsFolderError;

    /// <summary>Gets or sets the result of the last action.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuccessStatus), nameof(HasErrorStatus))]
    private string? _statusMessage;

    /// <summary>Gets or sets a value indicating whether <see cref="StatusMessage"/> is an error.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuccessStatus), nameof(HasErrorStatus))]
    private bool _isStatusError;

    /// <summary>Gets or sets a value indicating whether there are unsaved edits.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand))]
    private bool _hasUnsavedChanges;

    /// <summary>Gets or sets a value indicating whether the settings are being saved.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand))]
    private bool _isSaving;

    /// <summary>Gets or sets a value indicating whether a run is active.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecalibrateLocked))]
    private bool _isRunActive;

    /// <summary>Gets or sets the warning about the preferred adapter, or <see langword="null"/>.</summary>
    [ObservableProperty]
    private string? _adapterWarning;

    private ThemePreference _themeChoice;

    /// <summary>Initializes a new instance of the <see cref="SettingsViewModel"/> class.</summary>
    /// <param name="settings">The settings service.</param>
    /// <param name="adapterProvider">Enumerates GPU adapters.</param>
    /// <param name="gpu">The Models page, which owns the GPU section and calibration.</param>
    /// <param name="services">Pickers and the folder opener.</param>
    /// <param name="logFolder">The log folder.</param>
    /// <param name="theme">The theme switch, or <see langword="null"/> to hide Appearance.</param>
    /// <param name="runner">The forge runner, or <see langword="null"/>.</param>
    /// <param name="navigation">Navigation (reloads the adapters when the tab opens), or <see langword="null"/>.</param>
    /// <param name="hasActiveDownloads">Whether a model download is active (the models folder cannot change meanwhile); <see langword="null"/> for never.</param>
    /// <param name="fileExists">File existence probe; defaults to <see cref="File.Exists(string)"/>.</param>
    /// <param name="post">Runs an action on the UI thread; defaults to inline.</param>
    /// <param name="logger">Logger.</param>
    public SettingsViewModel(
        IForgeSettingsService settings,
        IGpuAdapterProvider adapterProvider,
        ModelsViewModel gpu,
        ISettingsPageServices services,
        string logFolder,
        IThemeService? theme = null,
        IForgeRunner? runner = null,
        INavigationService? navigation = null,
        Func<bool>? hasActiveDownloads = null,
        Func<string, bool>? fileExists = null,
        Action<Action>? post = null,
        ILogger<SettingsViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(adapterProvider);
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(logFolder);

        _settings = settings;
        _adapterProvider = adapterProvider;
        Gpu = gpu;
        _services = services;
        _logFolder = logFolder;
        _themeService = theme;
        _runner = runner;
        _hasActiveDownloads = hasActiveDownloads ?? (() => false);
        _fileExists = fileExists ?? File.Exists;
        _post = post ?? (action => action());
        _logger = logger ?? (ILogger)NullLogger.Instance;

        PrecisionOptions = [new(null, "Auto (from the GPU profile)"), new(GpuProfiler.Fp32, "FP32"), new(GpuProfiler.Fp16, "FP16")];
        _themeChoice = theme?.Current ?? ThemePreference.System;
        if (theme is not null)
        {
            theme.Changed += (_, _) => _post(() => SetThemeSilently(theme.Current));
        }

        if (runner is not null)
        {
            _isRunActive = runner.State != PipelineState.Idle;
            runner.RunStateChanged += (_, _) => _post(() => IsRunActive = runner.State != PipelineState.Idle);
        }

        if (navigation is not null)
        {
            navigation.Navigated += (_, page) =>
            {
                if (page == AppPage.Settings)
                {
                    Track(RefreshAdaptersAsync);
                }
            };
        }

        settings.Changed += (_, _) => _post(() =>
        {
            if (!HasUnsavedChanges && !IsSaving)
            {
                LoadFrom(settings.Current);
            }
        });
        gpu.Families.CollectionChanged += OnFamiliesChanged;
        foreach (var row in gpu.Families)
        {
            row.PropertyChanged += OnFamilyChanged;
        }

        PropertyChanged += OnOwnPropertyChanged;
        LoadFrom(settings.Current);
    }

    /// <summary>Gets the Models page view model: adapters, calibration rows, calibration status and the run lock.</summary>
    public ModelsViewModel Gpu { get; }

    /// <summary>Gets the adapter choices: automatic and every hardware adapter.</summary>
    public ObservableCollection<AdapterOption> AdapterOptions { get; } = [new(null, AutomaticAdapterLabel)];

    /// <summary>Gets the precision choices.</summary>
    public IReadOnlyList<PrecisionOption> PrecisionOptions { get; }

    /// <summary>Gets what the next run uses per installed model family.</summary>
    public ObservableCollection<EffectiveGpuRow> EffectiveRows { get; } = [];

    /// <summary>Gets the log levels.</summary>
    public IReadOnlyList<LogEventLevel> LogLevels { get; } = ForgeSettingLimits.LogLevels;

    /// <summary>Gets the smallest tile size override.</summary>
    public int MinTileSize { get; } = ForgeSettingLimits.MinTileSize;

    /// <summary>Gets the largest tile size override.</summary>
    public int MaxTileSize { get; } = ForgeSettingLimits.MaxTileSize;

    /// <summary>Gets the smallest tile overlap.</summary>
    public int MinTileOverlap { get; } = ForgeSettingLimits.MinTileOverlap;

    /// <summary>Gets the largest tile overlap.</summary>
    public int MaxTileOverlap { get; } = ForgeSettingLimits.MaxTileOverlap;

    /// <summary>Gets the most decode or post-process workers.</summary>
    public int MaxCpuWorkers { get; } = ForgeSettingLimits.MaxCpuWorkers;

    /// <summary>Gets the most encode workers.</summary>
    public int MaxEncodeWorkers { get; } = ForgeSettingLimits.MaxEncodeWorkers;

    /// <summary>Gets the tile overlap explanation.</summary>
    public string TileOverlapHelp { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"Pixels each tile shares with its neighbour, so no seams show. {ForgeSettingLimits.MinTileOverlap}–{ForgeSettingLimits.MaxTileOverlap}; empty uses {ForgeSettingLimits.DefaultTileOverlap}. More overlap hides seams better but costs time; recalibrate after changing it.");

    /// <summary>Gets the decode workers explanation.</summary>
    public string DecodeWorkersHelp { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"CPU threads that extract and decode textures before the GPU. 1–{ForgeSettingLimits.MaxCpuWorkers}; empty uses {ForgeSettingLimits.DefaultCpuWorkers}.");

    /// <summary>Gets the post-process workers explanation.</summary>
    public string PostProcessWorkersHelp { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"CPU threads that resize, apply the look and fix normal maps after the GPU. 1–{ForgeSettingLimits.MaxCpuWorkers}; empty uses {ForgeSettingLimits.DefaultCpuWorkers}.");

    /// <summary>Gets the encode workers explanation.</summary>
    public string EncodeWorkersHelp { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"texconv processes that encode BC7 (they also use the GPU). 1–{ForgeSettingLimits.MaxEncodeWorkers}; empty uses {ForgeSettingLimits.DefaultEncodeWorkers}.");

    /// <summary>Gets the tile size explanation.</summary>
    public string TileSizeHelp { get; } = string.Create(
        CultureInfo.CurrentCulture,
        $"Source pixels per GPU tile, {ForgeSettingLimits.MinTileSize}–{ForgeSettingLimits.MaxTileSize}. Larger is faster until video memory runs out; the run still halves the tile when it does.");

    /// <summary>Gets the bundled texconv, or a note that it is missing.</summary>
    public string BundledTexconvText => _settings.FindBundledTexconv() is { } bundled ? $"Bundled: {bundled}" : "The bundled texconv is missing: pick texconv.exe.";

    /// <summary>Gets the default models folder.</summary>
    public string DefaultModelsFolderText { get; } = $"Default: {ForgeSettingsResolver.ModelsFolder(ForgeSettings.Default)}";

    /// <summary>Gets the warning shown while the models folder differs from the applied one.</summary>
    public string? ModelsFolderWarning => NormalizedPath(ModelsFolder) is var draft && !PathEquals(ForgeSettingsResolver.ModelsFolder(_saved with { ModelsFolder = draft }), _settings.ModelsFolder)
        ? "Existing models are not moved. Copy them to the new folder yourself, or download them again there."
        : null;

    /// <summary>Gets the log folder.</summary>
    public string LogFolder => _logFolder;

    /// <summary>Gets a value indicating whether a success message is shown.</summary>
    public bool HasSuccessStatus => StatusMessage is not null && !IsStatusError;

    /// <summary>Gets a value indicating whether an error message is shown.</summary>
    public bool HasErrorStatus => StatusMessage is not null && IsStatusError;

    /// <summary>Gets a value indicating whether any model family is installed.</summary>
    public bool HasEffectiveRows => EffectiveRows.Count > 0;

    /// <summary>Gets a value indicating whether Recalibrate is locked (a run is forging).</summary>
    public bool IsRecalibrateLocked => IsRunActive;

    /// <summary>Gets a value indicating whether the Appearance section is shown.</summary>
    public bool HasThemeSwitch => _themeService is not null;

    /// <summary>Gets the theme choice (applied at once, not part of Apply).</summary>
    public ThemePreference Theme => _themeChoice;

    /// <summary>Gets or sets a value indicating whether the theme follows the OS.</summary>
    public bool IsThemeSystem
    {
        get => Theme == ThemePreference.System;
        set => SelectTheme(value, ThemePreference.System);
    }

    /// <summary>Gets or sets a value indicating whether the theme is light.</summary>
    public bool IsThemeLight
    {
        get => Theme == ThemePreference.Light;
        set => SelectTheme(value, ThemePreference.Light);
    }

    /// <summary>Gets or sets a value indicating whether the theme is dark.</summary>
    public bool IsThemeDark
    {
        get => Theme == ThemePreference.Dark;
        set => SelectTheme(value, ThemePreference.Dark);
    }

    /// <inheritdoc />
    public string UnsavedChangesDescription => "settings (Models & GPU → Settings)";

    /// <summary>Gets background work started by events; tests await it.</summary>
    internal Task BackgroundWork { get; private set; } = Task.CompletedTask;

    private static string AutomaticAdapterLabel => "Automatic (the discrete GPU with the most video memory)";

    /// <inheritdoc />
    public void DiscardUnsavedChanges() => LoadFrom(_saved);

    /// <summary>Builds the settings the draft describes, without validating it.</summary>
    /// <returns>The draft.</returns>
    internal ForgeSettings BuildDraft() => new()
    {
        AdapterKey = SelectedAdapter?.Key,
        PrecisionOverride = SelectedPrecision?.Value,
        TileSizeOverride = IsTileOverrideEnabled ? ToInt(TileSizeOverride) : null,
        TileOverlap = ToInt(TileOverlap),
        DecodeWorkers = ToInt(DecodeWorkers),
        PostProcessWorkers = ToInt(PostProcessWorkers),
        EncodeWorkers = ToInt(EncodeWorkers),
        TexconvPath = NormalizedPath(TexconvPath),
        ModelsFolder = NormalizedPath(ModelsFolder),
        LogLevel = SelectedLogLevel == ForgeSettingLimits.DefaultLogLevel ? null : SelectedLogLevel,
    };

    /// <summary>Validates the draft and shows each problem next to its field.</summary>
    /// <returns><see langword="true"/> when the draft is valid.</returns>
    internal bool Validate()
    {
        TileError = IsTileOverrideEnabled ? ForgeSettingsValidation.ValidateRange(TileSizeOverride, ForgeSettingLimits.MinTileSize, ForgeSettingLimits.MaxTileSize, "The tile size") : null;
        ProcessingError = Optional(TileOverlap, ForgeSettingLimits.MinTileOverlap, ForgeSettingLimits.MaxTileOverlap, "The tile overlap")
            ?? Optional(DecodeWorkers, ForgeSettingLimits.MinWorkers, ForgeSettingLimits.MaxCpuWorkers, "Decode workers")
            ?? Optional(PostProcessWorkers, ForgeSettingLimits.MinWorkers, ForgeSettingLimits.MaxCpuWorkers, "Post-process workers")
            ?? Optional(EncodeWorkers, ForgeSettingLimits.MinWorkers, ForgeSettingLimits.MaxEncodeWorkers, "Encode workers");
        TexconvError = NormalizedPath(TexconvPath) is { } texconv ? ForgeSettingsValidation.ValidateTexconvPath(texconv, _fileExists) : null;

        var folder = NormalizedPath(ModelsFolder);
        var folderChanged = !PathEquals(ForgeSettingsResolver.ModelsFolder(_saved with { ModelsFolder = folder }), _settings.ModelsFolder);
        ModelsFolderError = folder is not null && ForgeSettingsValidation.ValidateModelsFolder(folder, _fileExists) is { } invalid ? invalid
            : folderChanged && (IsRunActive || IsRunnerBusy) ? "A run is using the models folder: change it after the run ends."
            : folderChanged && _hasActiveDownloads() ? "A model is downloading into the models folder: change it after the download ends."
            : null;

        return TileError is null && ProcessingError is null && TexconvError is null && ModelsFolderError is null;

        static string? Optional(decimal? value, int min, int max, string label) => value is null ? null : ForgeSettingsValidation.ValidateRange(value, min, max, label);
    }

    /// <summary>Validates and stores the draft. The next run reads it; the log level applies at once.</summary>
    /// <returns>A task that completes when saved or rejected.</returns>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (!Validate())
        {
            ShowStatus("Fix the marked settings, then apply.", isError: true);
            return;
        }

        var draft = BuildDraft();
        IsSaving = true;
        try
        {
            await _settings.SaveAsync(draft);
            _saved = draft;
            UpdateUnsaved();
            ShowStatus(IsRunActive || IsRunnerBusy ? "Saved. The run in progress keeps its settings; the next run uses the new ones." : "Saved. The next run uses these settings.", isError: false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(_logger, ex);
            ShowStatus($"The settings could not be saved: {ex.Message}", isError: true);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanApply() => HasUnsavedChanges && !IsSaving;

    /// <summary>Drops the draft and shows the applied settings again.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Revert()
    {
        LoadFrom(_saved);
        ShowStatus("Reverted to the applied settings.", isError: false);
    }

    /// <summary>Clears both GPU overrides (precision and tile size): the auto profile applies again.</summary>
    [RelayCommand]
    private void ResetGpuToAuto()
    {
        SelectedPrecision = PrecisionOptions[0];
        IsTileOverrideEnabled = false;
    }

    /// <summary>Lets the user pick texconv.exe.</summary>
    /// <returns>A task that completes when picked or cancelled.</returns>
    [RelayCommand]
    private async Task BrowseTexconvAsync()
    {
        var start = NormalizedPath(TexconvPath) is { } current ? Path.GetDirectoryName(current) : null;
        if (await _services.PickTexconvAsync(start) is { } picked)
        {
            TexconvPath = picked;
        }
    }

    /// <summary>Goes back to the bundled texconv.</summary>
    [RelayCommand]
    private void ResetTexconv() => TexconvPath = string.Empty;

    /// <summary>Lets the user pick the models folder.</summary>
    /// <returns>A task that completes when picked or cancelled.</returns>
    [RelayCommand]
    private async Task BrowseModelsFolderAsync()
    {
        if (await _services.PickModelsFolderAsync(NormalizedPath(ModelsFolder) ?? _settings.ModelsFolder) is { } picked)
        {
            ModelsFolder = picked;
        }
    }

    /// <summary>Goes back to the default models folder.</summary>
    [RelayCommand]
    private void ResetModelsFolder() => ModelsFolder = string.Empty;

    /// <summary>Opens the log folder in File Explorer.</summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        if (_services.OpenFolder(_logFolder) is { } problem)
        {
            ShowStatus(problem, isError: true);
        }
    }

    /// <summary>Reloads the adapter list (DXGI, off the UI thread).</summary>
    /// <returns>A task that completes when the list is current.</returns>
    [RelayCommand]
    internal async Task RefreshAdaptersAsync()
    {
        var adapters = await Task.Run(_adapterProvider.GetAdapters);
        _adapters = adapters;
        var keep = SelectedAdapter?.Key;
        _loading = true;
        try
        {
            AdapterOptions.Clear();
            AdapterOptions.Add(new(null, AutomaticAdapterLabel));
            // Identical cards share a key (vendor, device, name): list each key once; the first of them is used.
            foreach (var adapter in adapters.Where(a => !a.IsSoftware).DistinctBy(ForgeSettingsResolver.AdapterKey))
            {
                var kind = adapter.IsIntegrated ? "integrated" : "discrete";
                AdapterOptions.Add(new(ForgeSettingsResolver.AdapterKey(adapter), $"{adapter.Name} ({ModelFormatting.Bytes(adapter.DedicatedVideoMemory)}, {kind})"));
            }

            SelectedAdapter = FindOrAddAdapter(keep);
        }
        finally
        {
            _loading = false;
        }

        UpdateAdapterWarning();
    }

    private void LoadFrom(ForgeSettings settings)
    {
        _saved = settings;
        _loading = true;
        try
        {
            SelectedAdapter = FindOrAddAdapter(settings.AdapterKey);
            SelectedPrecision = PrecisionOptions.FirstOrDefault(option => option.Value == settings.PrecisionOverride) ?? PrecisionOptions[0];
            IsTileOverrideEnabled = settings.TileSizeOverride is not null;
            TileSizeOverride = settings.TileSizeOverride ?? ForgeSettingLimits.DefaultTileSize;
            TileOverlap = settings.TileOverlap;
            DecodeWorkers = settings.DecodeWorkers;
            PostProcessWorkers = settings.PostProcessWorkers;
            EncodeWorkers = settings.EncodeWorkers;
            TexconvPath = settings.TexconvPath ?? string.Empty;
            ModelsFolder = settings.ModelsFolder ?? string.Empty;
            SelectedLogLevel = settings.LogLevel ?? ForgeSettingLimits.DefaultLogLevel;
            TileError = ProcessingError = TexconvError = ModelsFolderError = null;
        }
        finally
        {
            _loading = false;
        }

        UpdateUnsaved();
        UpdateAdapterWarning();
        RebuildEffectiveRows();
        OnPropertyChanged(nameof(ModelsFolderWarning));
    }

    private AdapterOption FindOrAddAdapter(string? key)
    {
        if (AdapterOptions.FirstOrDefault(option => option.Key == key) is { } found)
        {
            return found;
        }

        // The preferred adapter is not present (removed, or the list is not loaded yet): keep the choice visible instead of dropping it.
        var name = key is null ? AutomaticAdapterLabel : $"{key[(key.LastIndexOf(':') + 1)..]} (not found)";
        var missing = new AdapterOption(key, name);
        AdapterOptions.Add(missing);
        return missing;
    }

    private void UpdateAdapterWarning() =>
        AdapterWarning = SelectedAdapter?.Key is { } key && _adapters.Count > 0 && !_adapters.Any(a => !a.IsSoftware && ForgeSettingsResolver.AdapterKey(a) == key)
            ? "The preferred GPU is not present: the automatic choice is used until it is back."
            : null;

    private void OnOwnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loading || e.PropertyName is null || !_draftProperties.Contains(e.PropertyName))
        {
            return;
        }

        UpdateUnsaved();
        Validate();
        if (e.PropertyName is nameof(SelectedPrecision) or nameof(IsTileOverrideEnabled) or nameof(TileSizeOverride))
        {
            RebuildEffectiveRows();
        }

        if (e.PropertyName == nameof(SelectedAdapter))
        {
            UpdateAdapterWarning();
        }

        if (e.PropertyName == nameof(ModelsFolder))
        {
            OnPropertyChanged(nameof(ModelsFolderWarning));
        }
    }

    private void UpdateUnsaved() => HasUnsavedChanges = BuildDraft() != _saved;

    private void OnFamiliesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in e.NewItems?.OfType<GpuFamilyRow>() ?? [])
        {
            row.PropertyChanged += OnFamilyChanged;
        }

        foreach (var row in e.OldItems?.OfType<GpuFamilyRow>() ?? [])
        {
            row.PropertyChanged -= OnFamilyChanged;
        }

        RebuildEffectiveRows();
    }

    private void OnFamilyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GpuFamilyRow.Profile) or nameof(GpuFamilyRow.NeedsRecalibration))
        {
            RebuildEffectiveRows();
        }
    }

    private void RebuildEffectiveRows()
    {
        var draft = BuildDraft();
        EffectiveRows.Clear();
        foreach (var row in Gpu.Families)
        {
            EffectiveRows.Add(Describe(row, draft));
        }

        OnPropertyChanged(nameof(HasEffectiveRows));
    }

    /// <summary>Describes what the next run uses for a family under <paramref name="draft"/>, with the same rules as the forge runner.</summary>
    private static EffectiveGpuRow Describe(GpuFamilyRow row, ForgeSettings draft)
    {
        var profile = row.Profile;
        var variant = ForgeRunPlanning.ChooseVariant(row.Family, profile, row.Variants, draft.PrecisionOverride);
        var precision = variant?.Precision ?? ForgeSettingsResolver.ResolvePrecision(draft, profile).Value;
        var source = draft.PrecisionOverride is { } wanted && string.Equals(wanted, precision, StringComparison.OrdinalIgnoreCase) ? SettingSource.Override
            : profile is not null && string.Equals(profile.Precision, precision, StringComparison.OrdinalIgnoreCase) ? SettingSource.AutoProfile
            : SettingSource.Default;
        var precisionText = $"{ModelFormatting.Precision(precision)} ({ForgeSettingsResolver.Describe(source)})";
        if (draft.PrecisionOverride is { } overridden && !string.Equals(overridden, precision, StringComparison.OrdinalIgnoreCase))
        {
            precisionText += $"; {ModelFormatting.Precision(overridden)} is not installed";
        }

        var tile = ForgeSettingsResolver.ResolveTileSize(draft, profile, precision);
        var tileText = string.Create(CultureInfo.CurrentCulture, $"{tile.Value} px ({ForgeSettingsResolver.Describe(tile.Source)})");
        return new EffectiveGpuRow(row, row.ProfileText, precisionText, tileText);
    }

    private void SelectTheme(bool selected, ThemePreference preference)
    {
        if (!selected || _themeService is not { } service || Theme == preference)
        {
            return;
        }

        SetThemeSilently(preference);
        Track(() => service.SetAsync(preference));
    }

    private void SetThemeSilently(ThemePreference preference)
    {
        _themeChoice = preference;
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
    }

    private bool IsRunnerBusy => _runner is not null && _runner.State != PipelineState.Idle;

    private static int? ToInt(decimal? value) => value is { } v ? (int)Math.Round(v, MidpointRounding.AwayFromZero) : null;

    private static string? NormalizedPath(string? path) => string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private void Track(Func<Task> work) => BackgroundWork = Task.WhenAll(BackgroundWork, RunLoggedAsync(work));

    private async Task RunLoggedAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogBackgroundFailed(_logger, ex);
            ShowStatus(ex.Message, isError: true);
        }
    }

    [LoggerMessage(EventId = 471, Level = LogLevel.Error, Message = "Saving the settings failed")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 472, Level = LogLevel.Error, Message = "Settings page background work failed")]
    private static partial void LogBackgroundFailed(ILogger logger, Exception exception);
}
