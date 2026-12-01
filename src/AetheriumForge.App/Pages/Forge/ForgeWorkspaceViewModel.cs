using System.ComponentModel;
using System.Globalization;
using AetheriumForge.App.Pages.Package;
using AetheriumForge.App.Pages.Queue;
using AetheriumForge.App.Pages.Run;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetheriumForge.App.Pages.Forge;

/// <summary>The job tabs of the Forge workspace.</summary>
public enum ForgeTab
{
    /// <summary>Jobs being forged now.</summary>
    InProgress,

    /// <summary>Jobs waiting to be forged.</summary>
    Queued,

    /// <summary>Jobs that failed.</summary>
    Failed,

    /// <summary>Finished jobs.</summary>
    Done,

    /// <summary>Jobs the rules or the user skipped.</summary>
    Skipped,

    /// <summary>The live log tail.</summary>
    Log,
}

/// <summary>One job tab: its title with the number of jobs in it.</summary>
/// <param name="tab">The tab.</param>
public sealed partial class ForgeTabItem(ForgeTab tab) : ObservableObject
{
    /// <summary>Gets the tab.</summary>
    public ForgeTab Tab { get; } = tab;

    /// <summary>Gets the title, for example <c>Failed (3)</c>.</summary>
    [ObservableProperty]
    public partial string Title { get; internal set; } = ForgeWorkspaceViewModel.TitleOf(tab);
}

/// <summary>
/// The Forge workspace (IMPLEMENTATION_GUIDE §14 "3 · Forge"): the pre-flight checklist with Start, then overall progress and ETA, the stage
/// lanes and the job tabs (In progress / Queued / Failed / Done / Skipped / Log). The job tabs hold the filters and the bulk actions (Retry,
/// Skip, Re-queue, Change model), which are locked with a visible reason while forging.
/// </summary>
public sealed partial class ForgeWorkspaceViewModel : ObservableObject, IPageShortcuts, IDisposable
{
    private readonly INavigationService _navigation;
    private readonly IProjectSession? _session;
    private readonly IForgeRunner? _runner;
    private readonly IPackageBuildState? _package;
    private readonly SynchronizationContext? _uiContext;

    /// <summary>Initializes a new instance of the <see cref="ForgeWorkspaceViewModel"/> class.</summary>
    /// <param name="run">Run controls, progress, lanes and log.</param>
    /// <param name="queue">The job list with its filters and actions.</param>
    /// <param name="preflight">The pre-flight checklist.</param>
    /// <param name="navigation">Navigation: the checks run when the workspace is shown; Queue opens the Queued tab.</param>
    /// <param name="session">The open project; a change re-runs the checks.</param>
    /// <param name="runner">The runner; the checks run again when a run ends.</param>
    /// <param name="package">The Package step; Start is locked while it builds. <see langword="null"/> never locks.</param>
    public ForgeWorkspaceViewModel(RunViewModel run, QueueViewModel queue, PreflightViewModel preflight, INavigationService navigation, IProjectSession? session = null, IForgeRunner? runner = null, IPackageBuildState? package = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(preflight);
        ArgumentNullException.ThrowIfNull(navigation);

        Run = run;
        Queue = queue;
        Preflight = preflight;
        _navigation = navigation;
        _session = session;
        _runner = runner;
        _package = package;
        _uiContext = SynchronizationContext.Current;
        Tabs = [.. Enum.GetValues<ForgeTab>().Select(tab => new ForgeTabItem(tab))];

        run.PropertyChanged += OnRunChanged;
        queue.PropertyChanged += OnQueueChanged;
        foreach (var option in queue.StateFilters)
        {
            option.PropertyChanged += OnStateCountChanged;
        }

        preflight.Checked += OnPreflightChecked;
        preflight.PropertyChanged += OnPreflightChanged;
        navigation.Navigated += OnNavigated;
        if (session is not null)
        {
            session.Changed += OnSessionChanged;
        }

        if (runner is not null)
        {
            runner.RunStateChanged += OnRunStateChanged;
        }

        if (package is not null)
        {
            package.PropertyChanged += OnPackageChanged;
        }

        queue.ShowStates(StatesOf(SelectedTab));
        UpdateTabTitles();
    }

    /// <summary>Gets the run controls, progress, lanes and log.</summary>
    public RunViewModel Run { get; }

    /// <summary>Gets the job list.</summary>
    public QueueViewModel Queue { get; }

    /// <summary>Gets the pre-flight checklist.</summary>
    public PreflightViewModel Preflight { get; }

    /// <summary>Gets the job tabs.</summary>
    public IReadOnlyList<ForgeTabItem> Tabs { get; }

    /// <summary>Gets or sets the selected job tab.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTabIndex), nameof(ShowJobs), nameof(ShowLog))]
    public partial ForgeTab SelectedTab { get; set; } = ForgeTab.Queued;

    /// <summary>Gets or sets the selected job tab as an index (the view's tab strip).</summary>
    public int SelectedTabIndex
    {
        get => (int)SelectedTab;
        set => SelectedTab = Enum.IsDefined((ForgeTab)value) ? (ForgeTab)value : ForgeTab.Queued;
    }

    /// <summary>Gets a value indicating whether the job list is shown (every tab but Log).</summary>
    public bool ShowJobs => SelectedTab != ForgeTab.Log;

    /// <summary>Gets a value indicating whether the log is shown.</summary>
    public bool ShowLog => SelectedTab == ForgeTab.Log;

    /// <summary>The reason shown when Start is locked by a package build.</summary>
    public const string PackageBuildingReason = "A package build is running. Wait for it to finish or cancel it in Package.";

    /// <summary>Gets a value indicating whether Start is possible: no run, no package build, a project, and every required check passed.</summary>
    public bool CanStart => Run.StartCommand.CanExecute(null) && Preflight.RequiredPassed && !Preflight.IsChecking && !IsPackageBuilding;

    /// <summary>Gets a value indicating whether a package build is running (Start is locked).</summary>
    public bool IsPackageBuilding => _package?.IsBuilding == true;

    /// <summary>Gets why Start is disabled, or <see langword="null"/> when it is enabled.</summary>
    public string? StartBlockedReason =>
        Run.State != PipelineState.Idle || Run.IsStarting ? "A run is active."
        : IsPackageBuilding ? PackageBuildingReason
        : Preflight.IsChecking ? "Checking…"
        : Preflight.BlockedReason;

    /// <summary>
    /// Gets a value indicating whether the blocked-Start banner shows: only for a failed pre-flight check or a package build. An active run is
    /// already said by "State: Running"; the disabled Start explains itself in its tooltip (<see cref="StartToolTip"/>).
    /// </summary>
    public bool ShowStartBlockedBanner =>
        StartBlockedReason is not null && Run.State == PipelineState.Idle && !Run.IsStarting && !Preflight.IsChecking;

    /// <summary>Gets the Start button's tooltip: what it does, or why it is disabled.</summary>
    public string StartToolTip => StartBlockedReason is { } reason
        ? $"Start is unavailable: {reason}"
        : "Start forging the queued textures (Ctrl+Enter)";

    /// <summary>Gets the Retry button's tooltip (why it is locked during a run).</summary>
    public string RetryToolTip => ActionsLocked ? QueueViewModel.RunLockReason : "Failed → Queued";

    /// <summary>Gets the Skip button's tooltip.</summary>
    public string SkipToolTip => ActionsLocked ? QueueViewModel.RunLockReason : "Queued or Failed → Skipped";

    /// <summary>Gets the Re-queue button's tooltip.</summary>
    public string RequeueToolTip => ActionsLocked ? QueueViewModel.RunLockReason : "Done → Queued; deletes the output file";

    /// <summary>Gets the Change model button's tooltip.</summary>
    public string ChangeModelToolTip => ActionsLocked ? QueueViewModel.RunLockReason : "Use another installed model for the selected jobs";

    /// <summary>Gets the first required check that keeps Start disabled and offers a fix (the fix button of the blocked-Start banner), or <see langword="null"/>.</summary>
    public PreflightCheckViewModel? BlockingCheck =>
        Run.State == PipelineState.Idle && !Run.IsStarting && !Preflight.IsChecking && !IsPackageBuilding
            ? Preflight.Checks.FirstOrDefault(check => check.IsBlocking && check.ShowFix)
            : null;

    /// <summary>Gets a value indicating whether the bulk actions are locked by a run.</summary>
    public bool ActionsLocked => Queue.IsLocked;

    /// <summary>Gets the tab's bulk actions available on it (for example Retry only on Failed).</summary>
    public bool ShowRetry => SelectedTab is ForgeTab.Failed;

    /// <summary>Gets a value indicating whether Skip is offered (Queued and Failed jobs can be skipped).</summary>
    public bool ShowSkip => SelectedTab is ForgeTab.Queued or ForgeTab.Failed;

    /// <summary>Gets a value indicating whether Re-queue is offered (Done jobs).</summary>
    public bool ShowRequeue => SelectedTab is ForgeTab.Done;

    /// <summary>Gets a value indicating whether Change model is offered.</summary>
    public bool ShowChangeModel => SelectedTab is ForgeTab.Queued or ForgeTab.Failed or ForgeTab.Skipped;

    /// <summary>Gets the states a tab shows.</summary>
    /// <param name="tab">The tab.</param>
    /// <returns>The states; empty for Log.</returns>
    public static IReadOnlyCollection<JobState> StatesOf(ForgeTab tab) => tab switch
    {
        ForgeTab.InProgress => [JobState.Running],
        ForgeTab.Queued => [JobState.Queued],
        ForgeTab.Failed => [JobState.Failed],
        ForgeTab.Done => [JobState.Done],
        ForgeTab.Skipped => [JobState.Skipped],
        _ => [],
    };

    /// <summary>Gets a tab's title without its count.</summary>
    /// <param name="tab">The tab.</param>
    /// <returns>The title.</returns>
    public static string TitleOf(ForgeTab tab) => tab switch
    {
        ForgeTab.InProgress => "In progress",
        _ => tab.ToString(),
    };

    /// <summary>Starts a run after checking again; it does nothing when a required check fails.</summary>
    /// <returns>A task that completes once the run has been started (not when it ends).</returns>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public async Task StartAsync()
    {
        await Preflight.RecheckAsync();
        if (!Preflight.RequiredPassed || !Run.StartCommand.CanExecute(null) || IsPackageBuilding)
        {
            return;
        }

        // The run's own command awaits the whole run; Start returns as soon as it began.
        _ = Run.StartCommand.ExecuteAsync(null);
        SelectedTab = ForgeTab.InProgress;
    }

    /// <summary>Pauses a running run or resumes a paused one (Space).</summary>
    [RelayCommand(CanExecute = nameof(CanTogglePause))]
    public void TogglePause()
    {
        if (Run.PauseCommand.CanExecute(null))
        {
            Run.PauseCommand.Execute(null);
        }
        else if (Run.ResumeCommand.CanExecute(null))
        {
            Run.ResumeCommand.Execute(null);
        }
    }

    /// <inheritdoc />
    public bool TryInvoke(PageShortcut shortcut)
    {
        switch (shortcut)
        {
            case PageShortcut.Start when StartCommand.CanExecute(null):
                StartCommand.Execute(null);
                return true;
            case PageShortcut.PauseResume when CanTogglePause():
                TogglePause();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Clears the group, kind and text filters; the tab keeps its state filter.</summary>
    [RelayCommand]
    public void ClearFilters()
    {
        Queue.ClearFiltersCommand.Execute(null);
        Queue.ShowStates(StatesOf(SelectedTab));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Run.PropertyChanged -= OnRunChanged;
        Queue.PropertyChanged -= OnQueueChanged;
        foreach (var option in Queue.StateFilters)
        {
            option.PropertyChanged -= OnStateCountChanged;
        }

        Preflight.Checked -= OnPreflightChecked;
        Preflight.PropertyChanged -= OnPreflightChanged;
        _navigation.Navigated -= OnNavigated;
        if (_session is not null)
        {
            _session.Changed -= OnSessionChanged;
        }

        if (_runner is not null)
        {
            _runner.RunStateChanged -= OnRunStateChanged;
        }

        if (_package is not null)
        {
            _package.PropertyChanged -= OnPackageChanged;
        }
    }

    partial void OnSelectedTabChanged(ForgeTab value)
    {
        if (value != ForgeTab.Log)
        {
            Queue.ShowStates(StatesOf(value));
        }

        OnPropertyChanged(nameof(ShowRetry));
        OnPropertyChanged(nameof(ShowSkip));
        OnPropertyChanged(nameof(ShowRequeue));
        OnPropertyChanged(nameof(ShowChangeModel));
    }

    private bool CanTogglePause() => Run.PauseCommand.CanExecute(null) || Run.ResumeCommand.CanExecute(null);

    private static bool IsShown(AppPage page) => page is AppPage.Forge or AppPage.Run or AppPage.Queue;

    private void RaiseStart()
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(StartBlockedReason));
        OnPropertyChanged(nameof(ShowStartBlockedBanner));
        OnPropertyChanged(nameof(StartToolTip));
        OnPropertyChanged(nameof(BlockingCheck));
        StartCommand.NotifyCanExecuteChanged();
        TogglePauseCommand.NotifyCanExecuteChanged();
    }

    private void UpdateTabTitles()
    {
        foreach (var item in Tabs)
        {
            var states = StatesOf(item.Tab);
            item.Title = states.Count == 0
                ? TitleOf(item.Tab)
                : string.Create(CultureInfo.CurrentCulture, $"{TitleOf(item.Tab)} ({TabCount(item.Tab, Queue.StateFilters.Where(o => states.Contains(o.State)).Sum(o => o.Count), Run.State, Run.InFlight):N0})");
        }
    }

    /// <summary>
    /// Gets the count a tab shows. During a run the In progress tab counts the jobs in flight in the pipeline's stages (what the lanes
    /// show), since the database's Running rows lag behind the run's progress.
    /// </summary>
    /// <param name="tab">The tab.</param>
    /// <param name="stored">The count of the tab's states in the database.</param>
    /// <param name="state">The run state.</param>
    /// <param name="inFlight">The jobs in flight across the stages.</param>
    /// <returns>The count.</returns>
    internal static int TabCount(ForgeTab tab, int stored, PipelineState state, int inFlight) =>
        tab == ForgeTab.InProgress && state != PipelineState.Idle ? Math.Max(stored, inFlight) : stored;

    private void Recheck()
    {
        if (IsShown(_navigation.Current))
        {
            Preflight.RequestRecheck();
        }
    }

    private void OnRunChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RunViewModel.State):
            case nameof(RunViewModel.IsStarting):
            case nameof(RunViewModel.HasProject):
                RaiseStart();
                break;
            case nameof(RunViewModel.SelectedModel):
                // The model override decides which models must be installed.
                Recheck();
                break;
            case nameof(RunViewModel.InFlight):
                UpdateTabTitles();
                break;
        }
    }

    private void OnQueueChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QueueViewModel.IsLocked) or nameof(QueueViewModel.IsRunActive))
        {
            OnPropertyChanged(nameof(ActionsLocked));
            OnPropertyChanged(nameof(RetryToolTip));
            OnPropertyChanged(nameof(SkipToolTip));
            OnPropertyChanged(nameof(RequeueToolTip));
            OnPropertyChanged(nameof(ChangeModelToolTip));
        }
    }

    private void OnStateCountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StateFilterOption.Count))
        {
            UpdateTabTitles();
        }
    }

    private void OnPackageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IPackageBuildState.IsBuilding))
        {
            PostToUi(() =>
            {
                OnPropertyChanged(nameof(IsPackageBuilding));
                RaiseStart();
            });
        }
    }

    private void OnPreflightChecked(object? sender, EventArgs e) => RaiseStart();

    private void OnPreflightChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreflightViewModel.IsChecking))
        {
            RaiseStart();
        }
    }

    private void OnNavigated(object? sender, AppPage page)
    {
        if (page == AppPage.Queue)
        {
            SelectedTab = ForgeTab.Queued;
        }

        if (IsShown(page))
        {
            Preflight.RequestRecheck();
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => PostToUi(Recheck);

    private void OnRunStateChanged(object? sender, PipelineRunSummary? summary)
    {
        if (summary is not null)
        {
            // A run ended: queued counts and disk space changed.
            PostToUi(Recheck);
        }
    }

    private void PostToUi(Action action)
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            action();
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
    }
}
