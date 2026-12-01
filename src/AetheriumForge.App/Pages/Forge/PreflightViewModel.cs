using System.Globalization;
using AetheriumForge.App.Controls;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Jobs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Forge;

/// <summary>The pre-flight checks, in display order.</summary>
public enum PreflightCheckKind
{
    /// <summary>A project is open and has textures to forge.</summary>
    Project,

    /// <summary>Every model the queued textures need is installed.</summary>
    Models,

    /// <summary>The GPU is calibrated for those models (optional: without a profile the run uses safe defaults and has no ETA seed).</summary>
    Gpu,

    /// <summary>texconv (the DDS encoder) is found.</summary>
    Texconv,

    /// <summary>The output drive has room for the estimated output.</summary>
    Disk,
}

/// <summary>The fix a failed or warning check offers.</summary>
public enum PreflightFix
{
    /// <summary>No fix button.</summary>
    None,

    /// <summary>Open step 1 (Project).</summary>
    OpenProject,

    /// <summary>Open the Models &amp; GPU tool.</summary>
    OpenModels,

    /// <summary>Open step 2 (Style), for example to lower the largest size.</summary>
    OpenStyle,

    /// <summary>Check again (after the user fixed it outside the app).</summary>
    Recheck,

    /// <summary>Open Models &amp; GPU → Settings (texconv path, GPU adapter and calibration).</summary>
    OpenSettings,

    /// <summary>Calibrate the listed model families in place (the app frees its own GPU use first).</summary>
    Recalibrate,
}

/// <summary>One row of the pre-flight checklist.</summary>
public sealed partial class PreflightCheckViewModel : ObservableObject
{
    /// <summary>Initializes a new instance of the <see cref="PreflightCheckViewModel"/> class.</summary>
    /// <param name="kind">The check.</param>
    /// <param name="title">Its text.</param>
    /// <param name="isRequired">Whether Start waits for it.</param>
    /// <param name="fixCommand">Runs a fix.</param>
    public PreflightCheckViewModel(PreflightCheckKind kind, string title, bool isRequired, IRelayCommand<PreflightFix> fixCommand)
    {
        ArgumentNullException.ThrowIfNull(fixCommand);
        Kind = kind;
        Title = title;
        IsRequired = isRequired;
        FixCommand = fixCommand;
    }

    /// <summary>Gets the check.</summary>
    public PreflightCheckKind Kind { get; }

    /// <summary>Gets the check's text.</summary>
    public string Title { get; }

    /// <summary>Gets a value indicating whether Start waits for this check to pass.</summary>
    public bool IsRequired { get; }

    /// <summary>Gets the title with "(optional)" for checks Start does not wait for.</summary>
    public string DisplayTitle => IsRequired ? Title : $"{Title} (optional)";

    /// <summary>Gets the command behind the fix button.</summary>
    public IRelayCommand<PreflightFix> FixCommand { get; }

    /// <summary>Gets the state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFix), nameof(IsBlocking))]
    public partial ChecklistState State { get; internal set; } = ChecklistState.Pending;

    /// <summary>Gets the detail line.</summary>
    [ObservableProperty]
    public partial string? Detail { get; internal set; }

    /// <summary>Gets the fix this check offers now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFix), nameof(FixLabel))]
    public partial PreflightFix Fix { get; internal set; }

    /// <summary>Gets the fix button's text.</summary>
    public string FixLabel => Fix switch
    {
        PreflightFix.OpenProject => "Go to Project",
        PreflightFix.OpenModels => "Open Models & GPU",
        PreflightFix.OpenStyle => "Open Style",
        PreflightFix.Recheck => "Check again",
        PreflightFix.OpenSettings => "Open Settings",
        PreflightFix.Recalibrate => "Recalibrate",
        _ => string.Empty,
    };

    /// <summary>Gets a value indicating whether the fix button is shown (a fix exists and the check did not pass).</summary>
    public bool ShowFix => Fix != PreflightFix.None && State is ChecklistState.Failed or ChecklistState.Warning;

    /// <summary>Gets a value indicating whether this check keeps Start disabled.</summary>
    public bool IsBlocking => IsRequired && State is ChecklistState.Failed or ChecklistState.Pending;

    internal void Set(ChecklistState state, string? detail, PreflightFix fix = PreflightFix.None)
    {
        State = state;
        Detail = detail;
        Fix = fix;
    }
}

/// <summary>
/// The Forge pre-flight checklist (IMPLEMENTATION_GUIDE §14 "3 · Forge"): project scanned, models installed, GPU calibrated, texconv found and
/// disk space. Each failed check offers a fix. Start waits for the required checks (all but the GPU calibration).
/// </summary>
public sealed partial class PreflightViewModel : ObservableObject
{
    /// <summary>A free-space margin below this factor of the estimate is a warning (the work folder and other programs need room too).</summary>
    public const double DiskWarningFactor = 1.25;

    /// <summary>How long <see cref="RequestRecheck"/> waits for more requests before it checks (navigation, session and model changes come in bursts).</summary>
    public static readonly TimeSpan DefaultRecheckDelay = TimeSpan.FromMilliseconds(300);

    private readonly IProjectSession? _session;
    private readonly IPreflightProbe _probe;
    private readonly INavigationService _navigation;
    private readonly Func<string?> _modelOverride;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _recheckDelay;
    private readonly Func<string, Task<string?>>? _calibrate;
    private CancellationTokenSource? _pendingRecheck;
    private IReadOnlyList<string> _calibrationTargets = [];
    private int _version;

    /// <summary>Initializes a new instance of the <see cref="PreflightViewModel"/> class.</summary>
    /// <param name="session">The open project, or <see langword="null"/> when none is registered.</param>
    /// <param name="probe">Reads models, texconv, GPU profiles and free space.</param>
    /// <param name="navigation">Opens the pages the fixes point to.</param>
    /// <param name="modelOverride">The run's model override (Run options), or <see langword="null"/> for each job's own model.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="timeProvider">Clock of the <see cref="RequestRecheck"/> delay; <see langword="null"/> uses the system clock.</param>
    /// <param name="recheckDelay">The <see cref="RequestRecheck"/> delay; <see langword="null"/> uses <see cref="DefaultRecheckDelay"/>.</param>
    /// <param name="calibrate">
    /// Calibrates one model family in place and returns its status line (<see cref="Models.ModelsViewModel.CalibrateFamilyAsync"/>);
    /// <see langword="null"/> offers Open Settings instead of Recalibrate.
    /// </param>
    public PreflightViewModel(
        IProjectSession? session,
        IPreflightProbe probe,
        INavigationService navigation,
        Func<string?>? modelOverride = null,
        ILogger<PreflightViewModel>? logger = null,
        TimeProvider? timeProvider = null,
        TimeSpan? recheckDelay = null,
        Func<string, Task<string?>>? calibrate = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(navigation);

        _session = session;
        _probe = probe;
        _navigation = navigation;
        _modelOverride = modelOverride ?? (() => null);
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _recheckDelay = recheckDelay ?? DefaultRecheckDelay;
        _calibrate = calibrate;
        Checks =
        [
            new(PreflightCheckKind.Project, "Project scanned", isRequired: true, FixCommand),
            new(PreflightCheckKind.Models, "Models installed", isRequired: true, FixCommand),
            new(PreflightCheckKind.Gpu, "GPU calibrated", isRequired: false, FixCommand),
            new(PreflightCheckKind.Texconv, "texconv found", isRequired: true, FixCommand),
            new(PreflightCheckKind.Disk, "Disk space", isRequired: true, FixCommand),
        ];
    }

    /// <summary>Raised after a check run finished and the result changed what Start may do.</summary>
    public event EventHandler? Checked;

    /// <summary>Gets the checks, in display order.</summary>
    public IReadOnlyList<PreflightCheckViewModel> Checks { get; }

    /// <summary>Gets a value indicating whether an in-place calibration started from the GPU check is running.</summary>
    [ObservableProperty]
    public partial bool IsCalibrating { get; private set; }

    /// <summary>Gets a value indicating whether the checks are running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecheckCommand))]
    public partial bool IsChecking { get; private set; }

    /// <summary>Gets the number of queued textures found by the last check.</summary>
    [ObservableProperty]
    public partial int QueuedCount { get; private set; }

    /// <summary>Gets a value indicating whether every required check passed (warnings allowed).</summary>
    public bool RequiredPassed => Checks.All(check => !check.IsBlocking);

    /// <summary>Gets why Start is disabled, naming the first blocking check, or <see langword="null"/>.</summary>
    public string? BlockedReason =>
        Checks.FirstOrDefault(check => check.IsBlocking) is { } check
            ? check.State == ChecklistState.Pending ? "Checking…" : $"{check.Title}: {check.Detail}"
            : null;

    /// <summary>Gets a check by kind.</summary>
    /// <param name="kind">The check.</param>
    /// <returns>The row.</returns>
    public PreflightCheckViewModel this[PreflightCheckKind kind] => Checks[(int)kind];

    /// <summary>Estimates the output size of jobs: BC7 (1 byte per pixel) with mips (×4/3) at each job's target size.</summary>
    /// <param name="jobs">The jobs.</param>
    /// <returns>The bytes.</returns>
    public static long EstimateOutputBytes(IEnumerable<JobRecord> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        long total = 0;
        foreach (var job in jobs)
        {
            var longest = Math.Max(job.SourceWidth, job.SourceHeight);
            if (longest <= 0 || job.Target <= 0)
            {
                continue;
            }

            var scale = (double)job.Target / longest;
            var pixels = Math.Max(1, Math.Round(job.SourceWidth * scale)) * Math.Max(1, Math.Round(job.SourceHeight * scale));
            total += (long)(pixels * 4 / 3);
        }

        return total;
    }

    /// <summary>Formats a byte count, for example <c>12.3 GB</c>.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The text.</returns>
    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 30):0.0} GB"),
        >= 1L << 20 => string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 20):0.0} MB"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0:0} KB"),
    };

    /// <summary>
    /// Asks for a check after a short quiet period (<see cref="DefaultRecheckDelay"/>): a burst of requests (opening Forge, a session change, a
    /// model change) runs the checks once. Fire and forget; a direct <see cref="RecheckAsync"/> cancels a pending request.
    /// </summary>
    public void RequestRecheck()
    {
        _pendingRecheck?.Cancel();
        _pendingRecheck?.Dispose();
        var pending = new CancellationTokenSource();
        _pendingRecheck = pending;
        _ = RecheckAfterDelayAsync(pending);
    }

    /// <summary>Runs every check; a newer run supersedes an older one.</summary>
    /// <returns>A task that completes when the checks are shown.</returns>
    [RelayCommand(CanExecute = nameof(CanRecheck))]
    public async Task RecheckAsync()
    {
        CancelPendingRecheck();
        var version = ++_version;
        IsChecking = true;

        // Read on the UI thread: the model override comes from the Run options.
        var project = _session?.Current;
        var store = _session?.Store;
        var modelOverride = _modelOverride();
        try
        {
            var result = await Task.Run(() => EvaluateAsync(project, store, modelOverride)).ConfigureAwait(true);
            if (version != _version)
            {
                return;
            }

            foreach (var (kind, state, detail, fix) in result.Rows)
            {
                this[kind].Set(state, detail, fix);
            }

            QueuedCount = result.Queued;
            _calibrationTargets = result.CalibrationTargets;
        }
#pragma warning disable CA1031 // A probe fault (DXGI, file system, database) must not leave old "passed" rows enabling Start: fail closed instead.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogCheckFailed(_logger, ex);
            if (version == _version)
            {
                foreach (var check in Checks)
                {
                    check.Set(ChecklistState.Pending, "Not checked: the pre-flight check failed.", PreflightFix.Recheck);
                }

                this[PreflightCheckKind.Project].Set(ChecklistState.Failed, $"The pre-flight check failed: {ex.Message}", PreflightFix.Recheck);
            }
        }
        finally
        {
            if (version == _version)
            {
                IsChecking = false;
            }

            OnPropertyChanged(nameof(RequiredPassed));
            OnPropertyChanged(nameof(BlockedReason));
            Checked?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool CanRecheck() => !IsChecking;

    private async Task RecheckAfterDelayAsync(CancellationTokenSource pending)
    {
        try
        {
            // Back on the caller's context (the UI thread in the app): the checks read the Run options there.
            await Task.Delay(_recheckDelay, _timeProvider, pending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer request or a direct check replaced this one.
            return;
        }

        if (ReferenceEquals(_pendingRecheck, pending))
        {
            await RecheckAsync().ConfigureAwait(true);
        }
    }

    private void CancelPendingRecheck()
    {
        if (_pendingRecheck is { } pending)
        {
            _pendingRecheck = null;
            pending.Cancel();
            pending.Dispose();
        }
    }

    [RelayCommand]
    private void Fix(PreflightFix fix)
    {
        switch (fix)
        {
            case PreflightFix.OpenProject:
                _navigation.NavigateTo(AppPage.Scan);
                break;
            case PreflightFix.OpenModels:
                _navigation.NavigateTo(AppPage.Models);
                break;
            case PreflightFix.OpenSettings:
                _navigation.NavigateTo(AppPage.Settings);
                break;
            case PreflightFix.OpenStyle:
                _navigation.NavigateTo(AppPage.Style);
                break;
            case PreflightFix.Recheck:
                _ = RecheckAsync();
                break;
            case PreflightFix.Recalibrate:
                _ = RecalibrateAsync();
                break;
        }
    }

    /// <summary>
    /// Calibrates the families the GPU check flagged (uncalibrated, or calibrated on low free video memory), then checks again. The
    /// calibration itself frees this app's preview GPU memory first and is refused only while a run is active.
    /// </summary>
    /// <returns>A task that completes when the calibrations and the new check ended.</returns>
    public async Task RecalibrateAsync()
    {
        if (_calibrate is null || IsCalibrating || _calibrationTargets.Count == 0)
        {
            return;
        }

        IsCalibrating = true;
        var gpu = this[PreflightCheckKind.Gpu];
        var notes = new List<string>();
        try
        {
            foreach (var family in _calibrationTargets)
            {
                gpu.Set(ChecklistState.Pending, $"Calibrating {family}… (about a minute; keep games and GPU-heavy apps closed)");
                if (await _calibrate(family).ConfigureAwait(true) is { } note)
                {
                    notes.Add(note);
                }
            }
        }
        finally
        {
            IsCalibrating = false;
        }

        await RecheckAsync().ConfigureAwait(true);
        if (notes.Count > 0 && gpu.State != ChecklistState.Passed)
        {
            gpu.Set(gpu.State, $"{gpu.Detail} {string.Join(" ", notes)}", gpu.Fix);
        }
    }

    private async Task<Evaluation> EvaluateAsync(ProjectInfo? project, JobStore? store, string? modelOverride)
    {
        var rows = new List<(PreflightCheckKind, ChecklistState, string?, PreflightFix)>(Checks.Count);

        // texconv does not depend on the project.
        var texconv = _probe.FindTexconv(out var problem);
        var texconvRow = texconv is not null
            ? (PreflightCheckKind.Texconv, ChecklistState.Passed, (string?)texconv, PreflightFix.None)
            : (PreflightCheckKind.Texconv, ChecklistState.Failed,
                $"{problem ?? "texconv.exe was not found."} It ships with the app in {Path.Combine(AppContext.BaseDirectory, "tools")}: set its path in Models & GPU → Settings, reinstall the app, or copy texconv.exe there.",
                PreflightFix.OpenSettings);

        if (project is null || store is null)
        {
            rows.Add((PreflightCheckKind.Project, ChecklistState.Failed, "No project is open. Open or scan one in step 1.", PreflightFix.OpenProject));
            rows.Add((PreflightCheckKind.Models, ChecklistState.Pending, "Needs a project.", PreflightFix.None));
            rows.Add((PreflightCheckKind.Gpu, ChecklistState.Pending, "Needs a project.", PreflightFix.None));
            rows.Add(texconvRow);
            rows.Add((PreflightCheckKind.Disk, ChecklistState.Pending, "Needs a project.", PreflightFix.None));
            return new Evaluation(rows, 0);
        }

        List<JobRecord> queued;
        try
        {
            queued = [];
            await foreach (var job in store.GetJobsAsync(JobState.Queued).ConfigureAwait(false))
            {
                queued.Add(job);
            }
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException)
        {
            LogReadFailed(_logger, ex);
            rows.Add((PreflightCheckKind.Project, ChecklistState.Failed, $"Could not read the project's jobs: {ex.Message}", PreflightFix.Recheck));
            rows.Add((PreflightCheckKind.Models, ChecklistState.Pending, "Needs the project's jobs.", PreflightFix.None));
            rows.Add((PreflightCheckKind.Gpu, ChecklistState.Pending, "Needs the project's jobs.", PreflightFix.None));
            rows.Add(texconvRow);
            rows.Add((PreflightCheckKind.Disk, ChecklistState.Pending, "Needs the project's jobs.", PreflightFix.None));
            return new Evaluation(rows, 0);
        }

        rows.Add(queued.Count == 0
            ? (PreflightCheckKind.Project, ChecklistState.Failed, "Nothing to forge: no texture is queued. Retry failed ones in the Failed tab, re-queue finished ones in the Done tab, or rescan.", PreflightFix.OpenProject)
            : (PreflightCheckKind.Project, ChecklistState.Passed, string.Create(CultureInfo.CurrentCulture, $"{queued.Count:N0} textures to forge in {project.Root}"), PreflightFix.None));

        // Models: the same lookup the runner does (a family name runs any installed variant; an explicit variant must be installed).
        var required = ForgeRunPlanning.RequiredModels(queued, modelOverride);
        IReadOnlyList<Core.Imaging.ModelInfo> installed;
        try
        {
            installed = _probe.DiscoverModels();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogModelsFailed(_logger, ex);
            installed = [];
        }

        var missing = required.Where(model => ForgeRunPlanning.ChooseVariant(model, null, installed) is null).ToList();
        rows.Add(missing.Count == 0
            ? (PreflightCheckKind.Models, ChecklistState.Passed, required.Count == 0 ? "No model needed." : $"Installed: {string.Join(", ", required)}", PreflightFix.None)
            : (PreflightCheckKind.Models, ChecklistState.Failed, $"Not installed: {string.Join(", ", missing)}", PreflightFix.OpenModels));

        // GPU: optional. Without a profile the run uses the default tile size and has no time estimate to start from.
        var families = required.Select(GpuProfiler.GetModelFamily).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        IReadOnlyList<string> calibrationTargets = [];
        if (families.Count == 0)
        {
            rows.Add((PreflightCheckKind.Gpu, ChecklistState.Passed, "No model runs on the GPU.", PreflightFix.None));
        }
        else
        {
            try
            {
                var gpu = await _probe.GetCalibrationAsync(families, CancellationToken.None).ConfigureAwait(false);
                var concerns = gpu.Concerns ?? [];
                var calibrateFix = _calibrate is null ? PreflightFix.OpenSettings : PreflightFix.Recalibrate;
                rows.Add(gpu switch
                {
                    { AdapterName: null } => (PreflightCheckKind.Gpu, ChecklistState.Warning, "No DirectX 12 GPU was found; the run may fail or be slow.", PreflightFix.OpenSettings),
                    { Uncalibrated.Count: > 0 } => (PreflightCheckKind.Gpu, ChecklistState.Warning,
                        $"Not calibrated on {gpu.AdapterName}: {string.Join(", ", gpu.Uncalibrated)}. The run uses safe defaults and starts without a time estimate.",
                        calibrateFix),
                    _ when concerns.Count > 0 => (PreflightCheckKind.Gpu, ChecklistState.Warning,
                        $"{string.Join(" ", concerns.Select(concern => $"The {concern.Family} profile {concern.Reason}."))} The run will be slower than it should be: recalibrate with games and GPU-heavy apps closed.",
                        calibrateFix),
                    _ => (PreflightCheckKind.Gpu, ChecklistState.Passed, $"Calibrated on {gpu.AdapterName}.", PreflightFix.None),
                });
                calibrationTargets = gpu.AdapterName is null ? [] : [.. gpu.Uncalibrated, .. concerns.Select(concern => concern.Family)];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                LogGpuFailed(_logger, ex);
                rows.Add((PreflightCheckKind.Gpu, ChecklistState.Warning, $"Could not read the GPU profiles: {ex.Message}", PreflightFix.OpenSettings));
            }
        }

        rows.Add(texconvRow);

        var needed = EstimateOutputBytes(queued);
        var free = _probe.GetAvailableFreeSpace(project.OutputRoot);
        rows.Add(free switch
        {
            null => (PreflightCheckKind.Disk, ChecklistState.Warning, $"Could not read the free space of {project.OutputRoot}; about {FormatBytes(needed)} is needed.", PreflightFix.Recheck),
            { } bytes when bytes < needed => (PreflightCheckKind.Disk, ChecklistState.Failed,
                $"About {FormatBytes(needed)} is needed but only {FormatBytes(bytes)} is free on the output drive. Free some space or lower the largest size in Style.", PreflightFix.OpenStyle),
            { } bytes when bytes < needed * DiskWarningFactor => (PreflightCheckKind.Disk, ChecklistState.Warning,
                $"About {FormatBytes(needed)} is needed and {FormatBytes(bytes)} is free: little room to spare.", PreflightFix.OpenStyle),
            { } bytes => (PreflightCheckKind.Disk, ChecklistState.Passed, $"About {FormatBytes(needed)} needed, {FormatBytes(bytes)} free.", PreflightFix.None),
        });

        return new Evaluation(rows, queued.Count, calibrationTargets);
    }

    [LoggerMessage(EventId = 480, Level = LogLevel.Warning, Message = "Pre-flight could not read the project's jobs")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 481, Level = LogLevel.Warning, Message = "Pre-flight could not list the installed models")]
    private static partial void LogModelsFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 482, Level = LogLevel.Warning, Message = "Pre-flight could not read the GPU profiles")]
    private static partial void LogGpuFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 483, Level = LogLevel.Error, Message = "The pre-flight check failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);

    private sealed record Evaluation(IReadOnlyList<(PreflightCheckKind Kind, ChecklistState State, string? Detail, PreflightFix Fix)> Rows, int Queued, IReadOnlyList<string>? Targets = null)
    {
        public IReadOnlyList<string> CalibrationTargets => Targets ?? [];
    }
}
