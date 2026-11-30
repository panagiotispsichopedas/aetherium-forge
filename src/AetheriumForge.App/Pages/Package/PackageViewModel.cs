using System.Globalization;
using System.Text.RegularExpressions;
using AetheriumForge.App.Controls;
using AetheriumForge.App.Pages.Models;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Packaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Package;

/// <summary>The fix the blocked-Build banner offers.</summary>
public enum BuildBlockedFix
{
    /// <summary>No fix button.</summary>
    None,

    /// <summary>A run is active or nothing is forged yet: open Forge.</summary>
    OpenForge,

    /// <summary>No project is open: open step 1 (Project).</summary>
    OpenProject,
}

/// <summary>
/// The Package step (IMPLEMENTATION_GUIDE §13 and §14 "4 · Package"): the archive plan (stat tiles, plugins with their archives, warnings),
/// the mod name, version and archive size limit, the output zip, then the build with its progress, Cancel and the result. The plan is made
/// again when the page opens, the project changes, a forge run ends and the inputs change. Building is locked while forging; while a build
/// runs, Forge Start is locked and closing the window asks first (<see cref="IPackageBuildState"/>).
/// </summary>
public sealed partial class PackageViewModel : ObservableObject, IPackageBuildState, IPageShortcuts, IDisposable
{
    /// <summary>The smallest archive size limit offered, in MiB.</summary>
    public const int MinArchiveLimitMiB = 64;

    /// <summary>The largest archive size limit offered, in MiB (Skyrim SE archives must stay under 2 GiB).</summary>
    public const int MaxArchiveLimitMiB = 2000;

    /// <summary>The reason shown when building is locked by a forge run.</summary>
    public const string ForgingLockReason = "Building is locked while forging. Stop the run or let it finish, then build.";

    /// <summary>How long a close waits for a cancelled build to clean up.</summary>
    internal static readonly TimeSpan CloseWaitLimit = TimeSpan.FromSeconds(30);

    private const long BytesPerMiB = 1024L * 1024;

    private readonly IPackageBuilder? _builder;
    private readonly IProjectSession? _session;
    private readonly IForgeRunner? _runner;
    private readonly INavigationService _navigation;
    private readonly IPackagePageServices? _services;
    private readonly Action<Action> _postToUi;
    private readonly TimeSpan _replanDelay;
    private readonly ILogger _logger;
    private CancellationTokenSource? _planCts;
    private CancellationTokenSource? _debounceCts;
    private CancellationTokenSource? _buildCts;
    private Task _buildTask = Task.CompletedTask;
    private DateTimeOffset? _lastDoneAt;
    private int _planVersion;
    private bool _loadingSettings;
    private bool _reloadAfterBuild;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="PackageViewModel"/> class.</summary>
    /// <param name="builder">Plans and builds the package; <see langword="null"/> when packaging is not available (the page says so).</param>
    /// <param name="session">The open project, or <see langword="null"/>.</param>
    /// <param name="runner">The forge runner; building is locked while it runs. <see langword="null"/> never locks.</param>
    /// <param name="navigation">Navigation: the plan is made when the page opens; the fixes open Forge or Project.</param>
    /// <param name="services">Explorer and the close question; <see langword="null"/> hides the folder actions and closes without asking.</param>
    /// <param name="postToUi">Runs an action on the UI thread; <see langword="null"/> uses <see cref="Dispatcher.UIThread"/>. Tests pass an inline runner.</param>
    /// <param name="replanDelay">How long input changes wait before planning again; <see langword="null"/> uses 400 ms.</param>
    /// <param name="logger">Logger.</param>
    public PackageViewModel(
        IPackageBuilder? builder,
        IProjectSession? session,
        IForgeRunner? runner,
        INavigationService navigation,
        IPackagePageServices? services = null,
        Action<Action>? postToUi = null,
        TimeSpan? replanDelay = null,
        ILogger<PackageViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(navigation);

        _builder = builder;
        _session = session;
        _runner = runner;
        _navigation = navigation;
        _services = services;
        _postToUi = postToUi ?? (action => Dispatcher.UIThread.Post(action));
        _replanDelay = replanDelay ?? TimeSpan.FromMilliseconds(400);
        _logger = logger ?? (ILogger)NullLogger.Instance;

        IsForging = runner is not null && runner.State != PipelineState.Idle;
        HasProject = session?.Current is not null;
        navigation.Navigated += OnNavigated;
        if (session is not null)
        {
            session.Changed += OnSessionChanged;
        }

        if (runner is not null)
        {
            runner.RunStateChanged += OnRunStateChanged;
        }

        if (HasProject && builder is not null)
        {
            // The rail's "built" status needs a plan even before the page is opened.
            LoadingTask = LoadAsync();
        }
    }

    /// <summary>Gets the latest load started by the constructor or a project change (tests await it).</summary>
    internal Task LoadingTask { get; private set; } = Task.CompletedTask;

    /// <summary>Gets a value indicating whether packaging is available (a builder is registered).</summary>
    public bool IsAvailable => _builder is not null;

    /// <summary>Gets a value indicating whether the folder actions are available.</summary>
    public bool CanRevealFiles => _services is not null;

    /// <summary>Gets the load-order note.</summary>
    public string LoadOrderNote { get; } = PackageText.LoadOrderNote;

    /// <summary>Gets the PGPatcher/ParallaxGen and TexGen/DynDOLOD reminder.</summary>
    public string AfterwardsNote { get; } = PackageText.AfterwardsNote;

    /// <summary>Gets the Vortex note: check that the plugins are enabled after installing.</summary>
    public string VortexNote { get; } = PackageDocuments.VortexPluginGuidance;

    /// <summary>Gets the licensing note.</summary>
    public string LicensingNote { get; } = PackageText.LicensingNote;

    /// <summary>Gets a value indicating whether a project is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoProject), nameof(ShowContent))]
    public partial bool HasProject { get; private set; }

    /// <summary>Gets a value indicating whether the "no project" empty state is shown.</summary>
    public bool ShowNoProject => IsAvailable && !HasProject;

    /// <summary>Gets a value indicating whether the plan and build are shown.</summary>
    public bool ShowContent => IsAvailable && HasProject;

    /// <summary>Gets a value indicating whether a forge run is active (running, paused or stopping).</summary>
    [ObservableProperty]
    public partial bool IsForging { get; private set; }

    /// <summary>Gets a value indicating whether a plan is being made.</summary>
    [ObservableProperty]
    public partial bool IsPlanning { get; private set; }

    /// <summary>Gets the current plan, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan), nameof(TexturesText), nameof(ArchivesText), nameof(PluginsText), nameof(TotalSizeText), nameof(FreeSpaceText), nameof(OutputZipPath))]
    public partial PackagePlan? Plan { get; private set; }

    /// <summary>Gets a value indicating whether a plan is shown.</summary>
    public bool HasPlan => Plan is not null;

    /// <summary>Gets why planning failed, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? PlanError { get; private set; }

    /// <summary>Gets the planned plugins with their archives.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PackagePluginRow> Plugins { get; private set; } = [];

    /// <summary>Gets the plan's warnings.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>Gets the Textures tile.</summary>
    public string TexturesText => Plan is { } plan ? plan.TextureCount.ToString("N0", CultureInfo.CurrentCulture) : "—";

    /// <summary>Gets the Archives tile.</summary>
    public string ArchivesText => Plan is { } plan ? plan.Plugins.Sum(p => p.Archives.Count).ToString("N0", CultureInfo.CurrentCulture) : "—";

    /// <summary>Gets the Plugins tile.</summary>
    public string PluginsText => Plan is { } plan ? plan.Plugins.Count.ToString("N0", CultureInfo.CurrentCulture) : "—";

    /// <summary>Gets the Total size tile.</summary>
    public string TotalSizeText => Plan is { } plan ? ModelFormatting.Bytes(plan.TotalBytes) : "—";

    /// <summary>Gets the Free space tile.</summary>
    public string FreeSpaceText => Plan is { } plan ? ModelFormatting.Bytes(plan.FreeBytesAtOutput) : "—";

    /// <summary>Gets the zip the build writes, or <see langword="null"/>.</summary>
    public string? OutputZipPath => Plan?.OutputZipPath;

    /// <summary>Gets or sets the mod name (FOMOD name and zip file name).</summary>
    [ObservableProperty]
    public partial string ModName { get; set; } = new PackageOptions().ModName;

    /// <summary>Gets or sets the FOMOD version.</summary>
    [ObservableProperty]
    public partial string Version { get; set; } = new PackageOptions().Version;

    /// <summary>Gets or sets the archive size limit in MiB.</summary>
    [ObservableProperty]
    public partial decimal? ArchiveLimitMiB { get; set; } = PackageOptions.DefaultMaxArchiveBytes / BytesPerMiB;

    /// <summary>Gets why the inputs cannot be used, starting with ✖, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? InputError { get; private set; }

    /// <summary>Gets a value indicating whether a build is running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBuilding { get; private set; }

    /// <summary>Gets a value indicating whether no build is running (the inputs are editable).</summary>
    public bool IsIdle => !IsBuilding;

    /// <summary>Gets the progress line's step text, for example <c>Step 2 of 5 · Writing and validating archives</c>.</summary>
    [ObservableProperty]
    public partial string BuildStepText { get; private set; } = string.Empty;

    /// <summary>Gets the progress line's detail (the current item).</summary>
    [ObservableProperty]
    public partial string BuildDetail { get; private set; } = string.Empty;

    /// <summary>Gets the build's progress, 0 to 100.</summary>
    [ObservableProperty]
    public partial double BuildPercent { get; private set; }

    /// <summary>Gets a value indicating whether Cancel was pressed and the build is stopping.</summary>
    [ObservableProperty]
    public partial bool IsCancelling { get; private set; }

    /// <summary>Gets the last build's result, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(ResultSizeText), nameof(ResultElapsedText))]
    public partial PackageResult? Result { get; private set; }

    /// <summary>Gets a value indicating whether a result is shown.</summary>
    public bool HasResult => Result is not null;

    /// <summary>Gets the result's zip size.</summary>
    public string ResultSizeText => Result is { } result ? ModelFormatting.Bytes(result.ZipLength) : string.Empty;

    /// <summary>Gets the result's build duration.</summary>
    public string ResultElapsedText => Result is { } result ? PackageText.Duration(result.Elapsed) : string.Empty;

    /// <summary>Gets the last build's outcome message, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; private set; }

    /// <summary>Gets the severity of <see cref="StatusMessage"/>.</summary>
    [ObservableProperty]
    public partial BannerKind StatusKind { get; private set; }

    /// <summary>Gets a value indicating whether the planned zip exists and is newer than the last finished texture.</summary>
    [ObservableProperty]
    public partial bool IsBuilt { get; private set; }

    /// <summary>Gets why Build is unavailable, or <see langword="null"/>.</summary>
    public string? BuildBlockedReason =>
        !IsAvailable || IsBuilding ? null
        : !HasProject ? "Open or scan a project first."
        : IsForging ? ForgingLockReason
        : InputError is { } input ? input
        : Plan is null ? (PlanError is null ? null : "The package could not be planned.")
        : Plan.TextureCount == 0 ? "Nothing is forged yet. Forge some textures first."
        : null;

    /// <summary>Gets the fix the blocked-Build banner offers.</summary>
    public BuildBlockedFix BuildFix =>
        BuildBlockedReason is null ? BuildBlockedFix.None
        : !HasProject ? BuildBlockedFix.OpenProject
        : IsForging || (InputError is null && Plan is { TextureCount: 0 }) ? BuildBlockedFix.OpenForge
        : BuildBlockedFix.None;

    /// <summary>Gets the text of the blocked-Build fix button.</summary>
    public string BuildFixLabel => BuildFix switch
    {
        BuildBlockedFix.OpenForge => "Go to Forge",
        BuildBlockedFix.OpenProject => "Go to Project",
        _ => string.Empty,
    };

    /// <summary>Gets a value indicating whether the blocked-Build banner shows a fix button.</summary>
    public bool HasBuildFix => BuildFix != BuildBlockedFix.None;

    /// <summary>Loads the project's remembered mod name and version, then plans.</summary>
    /// <returns>A task that completes when the plan is shown.</returns>
    public async Task LoadAsync()
    {
        await LoadSettingsAsync().ConfigureAwait(true);
        await RefreshPlanAsync().ConfigureAwait(true);
    }

    /// <summary>Makes the plan again with the current inputs.</summary>
    /// <returns>A task that completes when the plan is shown (or a newer request replaced it). Does nothing while a build runs.</returns>
    [RelayCommand]
    public Task RefreshPlanAsync() => IsBuilding ? Task.CompletedTask : PlanCoreAsync();

    private async Task PlanCoreAsync()
    {
        var version = Interlocked.Increment(ref _planVersion);
        CancelAndDispose(ref _planCts);
        var root = _session?.Current?.Root;
        if (_builder is null || root is null || InputError is not null || _disposed)
        {
            if (root is null)
            {
                ApplyPlan(null);
                _lastDoneAt = null;
                PlanError = null;
                UpdateBuilt();
            }

            IsPlanning = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _planCts = cts;
        IsPlanning = true;
        try
        {
            var options = Options();
            var plan = await _builder.PlanAsync(root, options, cts.Token).ConfigureAwait(true);
            var lastDone = await LastDoneAsync(cts.Token).ConfigureAwait(true);
            if (version != Volatile.Read(ref _planVersion))
            {
                return;
            }

            _lastDoneAt = lastDone;
            PlanError = null;
            ApplyPlan(plan);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer plan replaced this one.
        }
#pragma warning disable CA1031 // A failed plan is shown on the page; it must not take the app down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (version == Volatile.Read(ref _planVersion))
            {
                LogPlanFailed(_logger, ex, root);
                ApplyPlan(null);
                PlanError = $"The package could not be planned: {ex.Message}";
            }
        }
        finally
        {
            if (version == Volatile.Read(ref _planVersion))
            {
                IsPlanning = false;
                UpdateBuilt();
                RaiseBuild();
            }
        }
    }

    /// <summary>Plans again with the latest inputs, then builds the package.</summary>
    /// <returns>A task that completes when the build ended (built, cancelled or failed).</returns>
    [RelayCommand(CanExecute = nameof(CanBuild))]
    public async Task BuildAsync()
    {
        if (!CanBuild())
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _buildCts = cts;
        IsBuilding = true;
        IsCancelling = false;
        Result = null;
        StatusMessage = null;
        ApplyProgress(new PackageProgress(PackageStep.Planning, 0, string.Empty));
        RaiseBuild();
        var run = RunBuildAsync(cts);
        _buildTask = run;
        await run.ConfigureAwait(true);
    }

    /// <summary>Cancels the running build; it leaves no partial zip.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelBuild))]
    public void CancelBuild()
    {
        if (_buildCts is { IsCancellationRequested: false } cts)
        {
            IsCancelling = true;
            BuildDetail = "Cancelling…";
            cts.Cancel();
            CancelBuildCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Opens the folder the zip is written to.</summary>
    [RelayCommand]
    public void OpenOutputFolder()
    {
        if (_services is not null && (Path.GetDirectoryName(OutputZipPath) ?? _session?.Current?.Root) is { Length: > 0 } folder)
        {
            _services.OpenFolder(folder);
        }
    }

    /// <summary>Shows the built zip in Explorer.</summary>
    [RelayCommand]
    public void ShowResultInFolder()
    {
        if (_services is not null && Result is { } result)
        {
            _services.ShowInFolder(result.ZipPath);
        }
    }

    /// <summary>Runs the blocked-Build banner's fix.</summary>
    [RelayCommand]
    public void FixBuildBlocked()
    {
        switch (BuildFix)
        {
            case BuildBlockedFix.OpenForge:
                _navigation.NavigateTo(AppPage.Forge);
                break;
            case BuildBlockedFix.OpenProject:
                _navigation.NavigateTo(AppPage.Scan);
                break;
        }
    }

    /// <summary>Opens step 1 (Project) from the "no project" empty state.</summary>
    [RelayCommand]
    public void GoToProject() => _navigation.NavigateTo(AppPage.Scan);

    /// <inheritdoc />
    public bool TryInvoke(PageShortcut shortcut)
    {
        if (shortcut == PageShortcut.Start && BuildCommand.CanExecute(null))
        {
            BuildCommand.Execute(null);
            return true;
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!IsBuilding)
        {
            return true;
        }

        if (_services is not null && !await _services.ConfirmCloseDuringBuildAsync().ConfigureAwait(true))
        {
            return false;
        }

        CancelBuild();
        var build = _buildTask;
        if (await Task.WhenAny(build, Task.Delay(CloseWaitLimit)).ConfigureAwait(true) != build)
        {
            // Closing anyway: the builder works in a staging folder and moves the zip into place last, so no partial zip is left in the project.
            LogCloseWaitTimedOut(_logger, CloseWaitLimit);
        }

        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _navigation.Navigated -= OnNavigated;
        if (_session is not null)
        {
            _session.Changed -= OnSessionChanged;
        }

        if (_runner is not null)
        {
            _runner.RunStateChanged -= OnRunStateChanged;
        }

        CancelAndDispose(ref _planCts);
        CancelAndDispose(ref _debounceCts);
        _buildCts?.Cancel();
    }

    /// <summary>Gets the build options from the inputs (valid inputs only).</summary>
    /// <returns>The options.</returns>
    internal PackageOptions Options() => new(ModName.Trim(), Version.Trim(), (long)(ArchiveLimitMiB ?? 0) * BytesPerMiB);

    /// <summary>Checks the inputs.</summary>
    /// <param name="modName">The mod name.</param>
    /// <param name="version">The version.</param>
    /// <param name="limitMiB">The archive size limit in MiB.</param>
    /// <returns>The problem, starting with ✖, or <see langword="null"/>.</returns>
    internal static string? Validate(string? modName, string? version, decimal? limitMiB)
    {
        var name = modName?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return "✖ Enter a mod name.";
        }

        if (name.Length > 80 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
        {
            return "✖ The mod name names the zip file: use at most 80 characters, without \\ / : * ? \" < > | and not ending with a dot.";
        }

        if (!VersionPattern().IsMatch(version?.Trim() ?? string.Empty))
        {
            return "✖ Enter a version such as 1.0.0 (letters, digits, dots, - and +).";
        }

        return limitMiB is not { } limit || limit < MinArchiveLimitMiB || limit > MaxArchiveLimitMiB || limit != decimal.Truncate(limit)
            ? string.Create(CultureInfo.CurrentCulture, $"✖ The archive size limit must be a whole number from {MinArchiveLimitMiB:N0} to {MaxArchiveLimitMiB:N0} MiB.")
            : null;
    }

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z.+-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    partial void OnModNameChanged(string value) => OnInputChanged();

    partial void OnVersionChanged(string value) => OnInputChanged();

    partial void OnArchiveLimitMiBChanged(decimal? value) => OnInputChanged();

    partial void OnIsForgingChanged(bool value) => RaiseBuild();

    partial void OnHasProjectChanged(bool value) => RaiseBuild();

    partial void OnIsBuildingChanged(bool value) => RaiseBuild();

    private bool CanBuild() =>
        IsAvailable && !IsBuilding && HasProject && !IsForging && !IsRunnerActive() && InputError is null && Plan is { TextureCount: > 0 };

    /// <summary>Reads the runner directly: its state changes on its own thread before the posted update reaches <see cref="IsForging"/>.</summary>
    private bool IsRunnerActive() => _runner is not null && _runner.State != PipelineState.Idle;

    private bool CanCancelBuild() => IsBuilding && !IsCancelling;

    private async Task RunBuildAsync(CancellationTokenSource cts)
    {
        var started = false;
        try
        {
            await SaveSettingsAsync().ConfigureAwait(true);
            await PlanCoreAsync().ConfigureAwait(true);
            cts.Token.ThrowIfCancellationRequested();
            var root = _session?.Current?.Root;
            if (Plan is not { TextureCount: > 0 } plan || root is null || _builder is null)
            {
                StatusKind = BannerKind.Warning;
                StatusMessage = PlanError ?? "There is nothing to package.";
                return;
            }

            if (IsForging || IsRunnerActive())
            {
                StatusKind = BannerKind.Warning;
                StatusMessage = ForgingLockReason;
                return;
            }

            started = true;
            LogBuildStarted(_logger, root, plan.TextureCount);
            var result = await _builder.BuildAsync(root, plan, Options(), new UiProgress(this), cts.Token).ConfigureAwait(true);
            Result = result;
            StatusKind = BannerKind.Success;
            StatusMessage = $"Package built: {Path.GetFileName(result.ZipPath)}.";
            LogBuildFinished(_logger, result.ZipPath, result.ZipLength, result.Elapsed);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusKind = BannerKind.Info;
            StatusMessage = "Build cancelled. No package was written.";
            if (started)
            {
                LogBuildCancelled(_logger);
            }
        }
#pragma warning disable CA1031 // A failed build is shown on the page; it must not take the app down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogBuildFailed(_logger, ex);
            StatusKind = BannerKind.Danger;
            StatusMessage = $"The build failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_buildCts, cts))
            {
                _buildCts = null;
            }

            cts.Dispose();
            IsCancelling = false;
            IsBuilding = false;
            UpdateBuilt();
            CancelBuildCommand.NotifyCanExecuteChanged();
            if (_reloadAfterBuild && !_disposed)
            {
                // The project changed during the build: show the new project's inputs and plan now.
                _reloadAfterBuild = false;
                LoadingTask = LoadAsync();
            }
        }
    }

    private void ApplyProgress(PackageProgress progress)
    {
        BuildStepText = string.Create(CultureInfo.CurrentCulture, $"Step {PackageText.NumberOf(progress.Step)} of {PackageText.StepCount} · {PackageText.LabelOf(progress.Step)}");
        if (!IsCancelling)
        {
            BuildDetail = progress.Detail;
        }

        BuildPercent = Math.Clamp(progress.Fraction, 0, 1) * 100;
    }

    private void ApplyPlan(PackagePlan? plan)
    {
        Plan = plan;
        Plugins = plan is null ? [] : [.. plan.Plugins.Select(PackagePluginRow.From)];
        Warnings = plan?.Warnings ?? [];
    }

    private void UpdateBuilt()
    {
        var zip = Plan?.OutputZipPath;
        var built = false;
        if (zip is not null && Plan is { TextureCount: > 0 } && File.Exists(zip))
        {
            built = _lastDoneAt is not { } lastDone || File.GetLastWriteTimeUtc(zip) > lastDone.UtcDateTime;
        }

        IsBuilt = built;
    }

    private async Task<DateTimeOffset?> LastDoneAsync(CancellationToken cancellationToken)
    {
        if (_session?.Store is not { } store)
        {
            return null;
        }

        return await store.GetLastDoneAtAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task LoadSettingsAsync()
    {
        if (_session?.Store is not { } store)
        {
            return;
        }

        string? name = null;
        string? version = null;
        string? limit = null;
        try
        {
            name = await store.GetProjectValueAsync(ProjectKeys.PackageModName).ConfigureAwait(true);
            version = await store.GetProjectValueAsync(ProjectKeys.PackageVersion).ConfigureAwait(true);
            limit = await store.GetProjectValueAsync(ProjectKeys.PackageArchiveLimitMiB).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Unreadable settings fall back to the defaults.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSettingsFailed(_logger, ex);
        }

        var defaults = new PackageOptions();
        _loadingSettings = true;
        try
        {
            ModName = string.IsNullOrWhiteSpace(name) ? defaults.ModName : name;
            Version = string.IsNullOrWhiteSpace(version) ? defaults.Version : version;

            // A stored limit that is unreadable or out of range falls back to the default instead of showing an error on open.
            ArchiveLimitMiB = int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var mib) && mib is >= MinArchiveLimitMiB and <= MaxArchiveLimitMiB
                ? mib
                : defaults.MaxArchiveBytes / BytesPerMiB;
        }
        finally
        {
            _loadingSettings = false;
        }

        InputError = Validate(ModName, Version, ArchiveLimitMiB);
        RaiseBuild();
    }

    private async Task SaveSettingsAsync()
    {
        if (_session?.Store is not { } store)
        {
            return;
        }

        try
        {
            await store.SetProjectValueAsync(ProjectKeys.PackageModName, ModName.Trim()).ConfigureAwait(true);
            await store.SetProjectValueAsync(ProjectKeys.PackageVersion, Version.Trim()).ConfigureAwait(true);
            if (ArchiveLimitMiB is { } limit)
            {
                await store.SetProjectValueAsync(ProjectKeys.PackageArchiveLimitMiB, ((int)limit).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(true);
            }
        }
#pragma warning disable CA1031 // Remembering the inputs is a convenience; a failed write must not stop the build.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSettingsFailed(_logger, ex);
        }
    }

    private void OnInputChanged()
    {
        InputError = Validate(ModName, Version, ArchiveLimitMiB);
        RaiseBuild();
        if (!_loadingSettings && InputError is null)
        {
            RequestReplan();
        }
    }

    private void RequestReplan()
    {
        CancelAndDispose(ref _debounceCts);
        if (_replanDelay <= TimeSpan.Zero)
        {
            _ = RefreshPlanAsync();
            return;
        }

        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebounceAsync(cts.Token);
    }

    private async Task DebounceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_replanDelay, cancellationToken).ConfigureAwait(false);
            _postToUi(() =>
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    _ = RefreshPlanAsync();
                }
            });
        }
        catch (OperationCanceledException)
        {
            // A newer input change replaced this one.
        }
    }

    private void OnNavigated(object? sender, AppPage page)
    {
        if (page == AppPage.Package && !IsBuilding)
        {
            _ = RefreshPlanAsync();
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => _postToUi(() =>
    {
        HasProject = _session?.Current is not null;
        if (IsBuilding)
        {
            // The running build keeps its plan; the outcome stays visible and the new project loads when it ends.
            _reloadAfterBuild = true;
            return;
        }

        Result = null;
        StatusMessage = null;
        LoadingTask = LoadAsync();
    });

    private void OnRunStateChanged(object? sender, PipelineRunSummary? summary) => _postToUi(() =>
    {
        IsForging = _runner is not null && _runner.State != PipelineState.Idle;
        if (summary is not null && !IsBuilding)
        {
            // A run ended: the finished textures changed.
            _ = RefreshPlanAsync();
        }
    });

    private void RaiseBuild()
    {
        OnPropertyChanged(nameof(BuildBlockedReason));
        OnPropertyChanged(nameof(BuildFix));
        OnPropertyChanged(nameof(BuildFixLabel));
        OnPropertyChanged(nameof(HasBuildFix));
        BuildCommand.NotifyCanExecuteChanged();
        CancelBuildCommand.NotifyCanExecuteChanged();
    }

    private static void CancelAndDispose(ref CancellationTokenSource? cts)
    {
        if (Interlocked.Exchange(ref cts, null) is { } old)
        {
            old.Cancel();
            old.Dispose();
        }
    }

    [LoggerMessage(EventId = 500, Level = LogLevel.Warning, Message = "Planning the package for {ProjectRoot} failed")]
    private static partial void LogPlanFailed(ILogger logger, Exception exception, string projectRoot);

    [LoggerMessage(EventId = 501, Level = LogLevel.Information, Message = "Package build started for {ProjectRoot} ({TextureCount} textures)")]
    private static partial void LogBuildStarted(ILogger logger, string projectRoot, int textureCount);

    [LoggerMessage(EventId = 502, Level = LogLevel.Information, Message = "Package built: {ZipPath} ({ZipLength} bytes in {Elapsed})")]
    private static partial void LogBuildFinished(ILogger logger, string zipPath, long zipLength, TimeSpan elapsed);

    [LoggerMessage(EventId = 503, Level = LogLevel.Information, Message = "Package build cancelled")]
    private static partial void LogBuildCancelled(ILogger logger);

    [LoggerMessage(EventId = 504, Level = LogLevel.Error, Message = "Package build failed")]
    private static partial void LogBuildFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 507, Level = LogLevel.Warning, Message = "The cancelled package build did not end within {Limit}; closing anyway")]
    private static partial void LogCloseWaitTimedOut(ILogger logger, TimeSpan limit);

    [LoggerMessage(EventId = 505, Level = LogLevel.Warning, Message = "Reading or writing the remembered package name and version failed")]
    private static partial void LogSettingsFailed(ILogger logger, Exception exception);

    /// <summary>Posts build progress to the UI thread; snapshots that arrive after the build ended are dropped.</summary>
    private sealed class UiProgress(PackageViewModel owner) : IProgress<PackageProgress>
    {
        public void Report(PackageProgress value) => owner._postToUi(() =>
        {
            if (owner.IsBuilding)
            {
                owner.ApplyProgress(value);
            }
        });
    }
}
