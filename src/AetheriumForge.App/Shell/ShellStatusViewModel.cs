using System.Globalization;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Shell;

/// <summary>
/// What the shell shows on every page: the project card (name, folder, queued and done counts), the run mini-progress and the status bar
/// (project, GPU memory, run state). Counts are re-read from the job store when the project or its jobs change; progress snapshots are
/// coalesced so at most one UI update is queued at a time; GPU memory is polled on the thread pool.
/// </summary>
public sealed partial class ShellStatusViewModel : ObservableObject, IDisposable
{
    /// <summary>The GPU memory polling interval of the status bar.</summary>
    public static readonly TimeSpan GpuPollInterval = TimeSpan.FromSeconds(5);

    private const double BytesPerGiB = 1024d * 1024 * 1024;

    private readonly IProjectSession? _session;
    private readonly IForgeRunner? _runner;
    private readonly IGpuAdapterProvider? _adapters;
    private readonly Action<Action> _postToUi;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _disposing = new();
    private readonly CancellationToken _stopping;
    private PipelineProgress? _pendingProgress;
    private int _progressPosted;
    private int _countsRefreshing;
    private int _countsPending;
    private bool _disposed;
    private readonly Func<IReadOnlyList<GpuAdapterInfo>, GpuAdapterInfo?> _selectAdapter;

    /// <summary>Initializes a new instance of the <see cref="ShellStatusViewModel"/> class.</summary>
    /// <param name="session">The project session, or <see langword="null"/>.</param>
    /// <param name="runner">The forge runner, or <see langword="null"/>.</param>
    /// <param name="adapters">GPU adapters for the memory readout, or <see langword="null"/>.</param>
    /// <param name="postToUi">Runs an action on the UI thread; <see langword="null"/> uses <see cref="Dispatcher.UIThread"/>. Tests pass an inline runner.</param>
    /// <param name="timeProvider">Clock for GPU polling; <see langword="null"/> uses the system clock.</param>
    /// <param name="gpuPollInterval">The GPU polling interval; <see langword="null"/> disables polling.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="selectAdapter">Picks the adapter to show (the preferred one of Models &amp; GPU → Settings); <see langword="null"/> shows the first hardware adapter.</param>
    public ShellStatusViewModel(
        IProjectSession? session,
        IForgeRunner? runner,
        IGpuAdapterProvider? adapters,
        Action<Action>? postToUi = null,
        TimeProvider? timeProvider = null,
        TimeSpan? gpuPollInterval = null,
        ILogger<ShellStatusViewModel>? logger = null,
        Func<IReadOnlyList<GpuAdapterInfo>, GpuAdapterInfo?>? selectAdapter = null)
    {
        _selectAdapter = selectAdapter ?? (list => list.FirstOrDefault(a => !a.IsSoftware));
        _session = session;
        _runner = runner;
        _adapters = adapters;
        _postToUi = postToUi ?? (action => Dispatcher.UIThread.Post(action));
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _stopping = _disposing.Token;

        RunState = runner?.State ?? PipelineState.Idle;
        if (runner?.LastProgress is { } last && RunState != PipelineState.Idle)
        {
            ApplyProgress(last);
        }

        UpdateRunText();
        if (session is not null)
        {
            session.Changed += OnSessionChanged;
            session.JobsChanged += OnJobsChanged;
            ApplyProject(session.Current);
        }

        if (runner is not null)
        {
            runner.ProgressChanged += OnProgress;
            runner.RunStateChanged += OnRunStateChanged;
        }

        if (adapters is not null && gpuPollInterval is { } interval)
        {
            _ = Task.Run(() => PollGpuAsync(timeProvider ?? TimeProvider.System, interval, _stopping));
        }
    }

    /// <summary>Raised on the UI thread when anything the step statuses read changed (project, counts, run state, progress).</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Gets a value indicating whether a project is open.</summary>
    [ObservableProperty]
    public partial bool HasProject { get; private set; }

    /// <summary>Gets the project's name (its folder name).</summary>
    [ObservableProperty]
    public partial string ProjectName { get; private set; } = "No project";

    /// <summary>Gets the project folder.</summary>
    [ObservableProperty]
    public partial string? ProjectFolder { get; private set; }

    /// <summary>Gets the queued textures.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsText))]
    public partial int Queued { get; private set; }

    /// <summary>Gets the finished textures.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsText))]
    public partial int Done { get; private set; }

    /// <summary>Gets the failed textures.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsText))]
    public partial int Failed { get; private set; }

    /// <summary>Gets the project card's counts line.</summary>
    public string CountsText => Failed > 0
        ? string.Create(CultureInfo.CurrentCulture, $"{Queued:N0} queued · {Done:N0} done · {Failed:N0} failed")
        : string.Create(CultureInfo.CurrentCulture, $"{Queued:N0} queued · {Done:N0} done");

    /// <summary>Gets the pipeline state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsForging))]
    public partial PipelineState RunState { get; private set; }

    /// <summary>Gets a value indicating whether a run is active (running, paused or stopping).</summary>
    public bool IsForging => RunState != PipelineState.Idle;

    /// <summary>Gets the run's progress (0 to 100), or <see langword="null"/> before its first snapshot.</summary>
    [ObservableProperty]
    public partial double? RunPercent { get; private set; }

    /// <summary>Gets the mini-progress line (state, percent, ETA).</summary>
    [ObservableProperty]
    public partial string RunText { get; private set; } = "Idle";

    /// <summary>Gets the status bar's GPU memory text.</summary>
    [ObservableProperty]
    public partial string GpuMemoryText { get; private set; } = "GPU: —";

    /// <summary>Gets the step statuses' input.</summary>
    /// <param name="styleUnsaved">Whether Rules or Compare has unsaved changes.</param>
    /// <returns>The snapshot.</returns>
    public ShellSnapshot Snapshot(bool styleUnsaved) => new(HasProject, Queued, Done, Failed, RunState, RunPercent, styleUnsaved);

    /// <summary>Re-reads the open project's job counts. Calls that arrive during a read are coalesced into one more read.</summary>
    /// <returns>A task that completes when the counts are shown.</returns>
    public async Task RefreshCountsAsync()
    {
        Interlocked.Exchange(ref _countsPending, 1);

        // A request that arrives after the loop's last check but before the flag is released would be lost: re-check after releasing.
        while (Volatile.Read(ref _countsPending) == 1 && !_disposed && Interlocked.CompareExchange(ref _countsRefreshing, 1, 0) == 0)
        {
            await RefreshCountsLoopAsync().ConfigureAwait(false);
        }
    }

    private async Task RefreshCountsLoopAsync()
    {
        try
        {
            while (Interlocked.Exchange(ref _countsPending, 0) == 1 && !_disposed)
            {
                var store = _session?.Store;
                IReadOnlyDictionary<JobState, int>? counts = null;
                if (store is not null)
                {
                    try
                    {
                        counts = await store.CountByStateAsync(_stopping).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is SqliteException or IOException or ObjectDisposedException)
                    {
                        // The project closed or the store is busy: keep the last counts; the next change reads again.
                        LogCountsFailed(_logger, ex);
                        continue;
                    }
                }

                _postToUi(() => ApplyCounts(counts));
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Shutting down.
        }
        finally
        {
            Interlocked.Exchange(ref _countsRefreshing, 0);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposing.Cancel();
        _disposing.Dispose();
        if (_session is not null)
        {
            _session.Changed -= OnSessionChanged;
            _session.JobsChanged -= OnJobsChanged;
        }

        if (_runner is not null)
        {
            _runner.ProgressChanged -= OnProgress;
            _runner.RunStateChanged -= OnRunStateChanged;
        }
    }

    /// <summary>Shows a GPU memory reading (tests call it directly).</summary>
    /// <param name="memory">The reading, or <see langword="null"/> when unavailable.</param>
    internal void ApplyGpuMemory(VideoMemoryInfo? memory) => GpuMemoryText = memory is null || memory.Budget == 0
        ? "GPU: —"
        : string.Create(CultureInfo.CurrentCulture, $"GPU {memory.CurrentUsage / BytesPerGiB:F1} / {memory.Budget / BytesPerGiB:F1} GiB");

    /// <summary>Shows a progress snapshot (tests call it directly).</summary>
    /// <param name="progress">The snapshot.</param>
    internal void ApplyProgress(PipelineProgress progress)
    {
        RunState = progress.State;
        RunPercent = progress.Total > 0 ? 100.0 * (progress.Done + progress.Failed) / progress.Total : 0;
        UpdateRunText(progress.Eta);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyProject(ProjectInfo? project)
    {
        HasProject = project is not null;
        ProjectFolder = project?.Root;
        ProjectName = project is null ? "No project" : Path.GetFileName(Path.TrimEndingDirectorySeparator(project.Root)) is { Length: > 0 } name ? name : project.Root;
        if (project is null)
        {
            ApplyCounts(null);
        }
        else
        {
            _ = RefreshCountsAsync();
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyCounts(IReadOnlyDictionary<JobState, int>? counts)
    {
        Queued = counts?.GetValueOrDefault(JobState.Queued) ?? 0;
        Done = counts?.GetValueOrDefault(JobState.Done) ?? 0;
        Failed = counts?.GetValueOrDefault(JobState.Failed) ?? 0;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateRunText(TimeSpan? eta = null) => RunText = RunState switch
    {
        PipelineState.Running when RunPercent is { } percent => eta is { } left
            ? string.Create(CultureInfo.CurrentCulture, $"Forging {percent:F0}% · ETA {FormatEta(left)}")
            : string.Create(CultureInfo.CurrentCulture, $"Forging {percent:F0}%"),
        PipelineState.Running => "Forging",
        PipelineState.Paused => RunPercent is { } paused ? string.Create(CultureInfo.CurrentCulture, $"Paused at {paused:F0}%") : "Paused",
        PipelineState.Stopping => "Stopping…",
        _ => "Idle",
    };

    private static string FormatEta(TimeSpan eta) => eta.TotalHours >= 1
        ? string.Create(CultureInfo.CurrentCulture, $"{(int)eta.TotalHours}h {eta.Minutes:D2}m")
        : string.Create(CultureInfo.CurrentCulture, $"{eta.Minutes}m {eta.Seconds:D2}s");

    private void OnSessionChanged(object? sender, EventArgs e) => _postToUi(() => ApplyProject(_session?.Current));

    private void OnJobsChanged(object? sender, EventArgs e) => _ = RefreshCountsAsync();

    private void OnProgress(object? sender, PipelineProgress progress)
    {
        Volatile.Write(ref _pendingProgress, progress);
        if (Interlocked.Exchange(ref _progressPosted, 1) == 0)
        {
            _postToUi(() =>
            {
                Volatile.Write(ref _progressPosted, 0);
                if (Interlocked.Exchange(ref _pendingProgress, null) is { } latest)
                {
                    ApplyProgress(latest);
                }
            });
        }
    }

    private void OnRunStateChanged(object? sender, PipelineRunSummary? summary)
    {
        _postToUi(() =>
        {
            RunState = _runner?.State ?? PipelineState.Idle;
            if (RunState == PipelineState.Idle)
            {
                RunPercent = null;
            }

            UpdateRunText();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        });
        _ = RefreshCountsAsync();
    }

    private async Task PollGpuAsync(TimeProvider timeProvider, TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(interval, timeProvider);
            do
            {
                VideoMemoryInfo? memory = null;
                try
                {
                    var adapter = _selectAdapter(_adapters!.GetAdapters());
                    memory = adapter is null ? null : _adapters.QueryVideoMemory(adapter.Luid);
                }
#pragma warning disable CA1031 // A failing native query must not end the app; the status bar shows "—".
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogGpuQueryFailed(_logger, ex);
                }

                _postToUi(() => ApplyGpuMemory(memory));
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    [LoggerMessage(EventId = 470, Level = LogLevel.Debug, Message = "Reading the job counts for the project card failed")]
    private static partial void LogCountsFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 471, Level = LogLevel.Debug, Message = "Reading the GPU memory for the status bar failed")]
    private static partial void LogGpuQueryFailed(ILogger logger, Exception exception);
}
