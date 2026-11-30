using AetheriumForge.App.Pages.Forge;
using AetheriumForge.App.Pages.Queue;
using AetheriumForge.App.Pages.Run;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Run;
using Microsoft.Extensions.Logging.Abstractions;
using QueueFakes = AetheriumForge.Core.Tests.App.Queue;

namespace AetheriumForge.Core.Tests.App.Forge;

public sealed class ForgeWorkspaceViewModelTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeRunner _runner = new();
    private readonly QueueFakes.FakeForgeRunner _queueRunner = new();
    private readonly FakeProjectSession _session = new();
    private readonly FakeNavigation _navigation = new(AppPage.Forge);
    private readonly FakePreflightProbe _probe = new();
    private readonly ForgeRunnerLogSink _sink = new(TimeProvider.System, TimeSpan.FromHours(1));
    private JobStore _store = null!;
    private RunViewModel _run = null!;
    private QueueViewModel _queue = null!;
    private ForgeWorkspaceViewModel _workspace = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _store = await JobStore.OpenAsync(Path.Combine(_folder, "forge.db"), Ct);
        await _store.UpsertJobsAsync([RunTestData.Job(@"textures\a.dds", "realesrgan-x4plus")], Ct);
        _session.Current = new ProjectInfo(_folder, @"C:\Game", @"C:\Game\Data", Path.Combine(_folder, "output"), Path.Combine(_folder, "work"), ForgeRules.Default);
        _session.Store = _store;

        IReadOnlyList<ModelInfo> models = [RunTestData.Model("realesrgan-x4plus", "fp32")];
        _run = new RunViewModel(_runner, _session, new FakeAdapterProvider(RunTestData.Gtx1080), _sink, new InlineDispatcher(), _navigation, () => models, TimeProvider.System, null, NullLogger.Instance);
        _queue = new QueueViewModel(null, _queueRunner, _navigation, new QueueFakes.ManualTimeProvider(), new QueueFakes.InlineUiDispatcher(), () => models, NullLogger<QueueViewModel>.Instance);
        _workspace = new ForgeWorkspaceViewModel(_run, _queue, new PreflightViewModel(_session, _probe, _navigation), _navigation, _session, _runner);
    }

    public async ValueTask DisposeAsync()
    {
        // Navigation starts a background pre-flight read of the store; let it finish before the store goes away.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_workspace.Preflight.IsChecking && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, CancellationToken.None);
        }

        _workspace.Dispose();
        _queue.Dispose();
        _run.Dispose();
        await _store.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Constructor_OpensQueuedTab_ShowingQueuedJobsOnly()
    {
        Assert.Equal([JobState.Queued], _queue.BuildQuery().States!);
    }

    [Theory]
    [InlineData(ForgeTab.InProgress, JobState.Running)]
    [InlineData(ForgeTab.Failed, JobState.Failed)]
    [InlineData(ForgeTab.Done, JobState.Done)]
    [InlineData(ForgeTab.Skipped, JobState.Skipped)]
    public void SelectedTab_JobTab_ShowsItsStateOnly(ForgeTab tab, JobState state)
    {
        _workspace.SelectedTab = tab;

        Assert.Equal([state], _queue.BuildQuery().States!);
    }

    [Fact]
    public void SelectedTab_Log_ShowsLogInsteadOfJobs()
    {
        _workspace.SelectedTab = ForgeTab.Log;

        Assert.Equal((true, false), (_workspace.ShowLog, _workspace.ShowJobs));
    }

    [Theory]
    [InlineData(ForgeTab.Queued, false, true, false)]
    [InlineData(ForgeTab.Failed, true, true, false)]
    [InlineData(ForgeTab.Done, false, false, true)]
    public void SelectedTab_OffersOnlyItsBulkActions(ForgeTab tab, bool retry, bool skip, bool requeue)
    {
        _workspace.SelectedTab = tab;

        Assert.Equal((retry, skip, requeue), (_workspace.ShowRetry, _workspace.ShowSkip, _workspace.ShowRequeue));
    }

    [Fact]
    public void ActionsLocked_RunActive_IsLockedWithReason()
    {
        _queueRunner.SetState(PipelineState.Running);

        Assert.Equal((true, QueueViewModel.RunLockReason), (_workspace.ActionsLocked, _queue.LockReason));
    }

    [Fact]
    public void ActionsLocked_RunEnded_IsUnlocked()
    {
        _queueRunner.SetState(PipelineState.Running);

        _queueRunner.SetState(PipelineState.Idle);

        Assert.False(_workspace.ActionsLocked);
    }

    [Fact]
    public void CanStart_BeforeChecks_IsFalse()
    {
        Assert.False(_workspace.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task CanStart_RequiredChecksPassed_IsTrue()
    {
        await _workspace.Preflight.RecheckAsync();

        Assert.Equal((true, null), (_workspace.StartCommand.CanExecute(null), _workspace.StartBlockedReason));
    }

    [Fact]
    public async Task CanStart_PackageBuilding_IsFalseWithReason()
    {
        var package = new Package.FakePackageBuildState();
        using var workspace = new ForgeWorkspaceViewModel(_run, _queue, _workspace.Preflight, _navigation, _session, _runner, package);
        await workspace.Preflight.RecheckAsync();

        package.SetBuilding(true);

        Assert.Equal((false, ForgeWorkspaceViewModel.PackageBuildingReason), (workspace.StartCommand.CanExecute(null), workspace.StartBlockedReason));
    }

    [Fact]
    public async Task CanStart_PackageBuildEnds_IsTrue()
    {
        var package = new Package.FakePackageBuildState();
        using var workspace = new ForgeWorkspaceViewModel(_run, _queue, _workspace.Preflight, _navigation, _session, _runner, package);
        await workspace.Preflight.RecheckAsync();
        package.SetBuilding(true);

        package.SetBuilding(false);

        Assert.True(workspace.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task CanStart_RequiredCheckFails_IsFalseWithReason()
    {
        _probe.Models.Clear();

        await _workspace.Preflight.RecheckAsync();

        Assert.Equal((false, "Models installed: Not installed: realesrgan-x4plus"), (_workspace.StartCommand.CanExecute(null), _workspace.StartBlockedReason));
    }

    [Fact]
    public async Task CanStart_RunActive_IsFalse()
    {
        await _workspace.Preflight.RecheckAsync();

        _runner.SetState(PipelineState.Running);

        Assert.Equal((false, "A run is active."), (_workspace.StartCommand.CanExecute(null), _workspace.StartBlockedReason));
    }

    [Fact]
    public async Task StartAsync_ChecksPass_StartsRunAndShowsInProgress()
    {
        await _workspace.Preflight.RecheckAsync();

        await _workspace.StartAsync();

        Assert.Equal((true, ForgeTab.InProgress), (_runner.LastRequest is not null, _workspace.SelectedTab));
        _runner.Run.TrySetResult(new PipelineRunSummary(0, 0, 0, false, TimeSpan.Zero));
    }

    [Fact]
    public async Task StartAsync_CheckFailsOnRecheck_DoesNotStart()
    {
        await _workspace.Preflight.RecheckAsync();
        _probe.TexconvProblem = "gone";

        await _workspace.StartAsync();

        Assert.Null(_runner.LastRequest);
    }

    [Fact]
    public void Navigated_ToQueue_OpensQueuedTab()
    {
        _workspace.SelectedTab = ForgeTab.Done;

        _navigation.NavigateTo(AppPage.Queue);

        Assert.Equal(ForgeTab.Queued, _workspace.SelectedTab);
    }
    [Fact]
    public void TogglePause_Running_Pauses()
    {
        _runner.SetState(PipelineState.Running);

        _workspace.TogglePause();

        Assert.Equal(1, _runner.Pauses);
    }

    [Fact]
    public void TryInvoke_PauseResumeWhilePaused_Resumes()
    {
        _runner.SetState(PipelineState.Paused);

        var handled = _workspace.TryInvoke(PageShortcut.PauseResume);

        Assert.Equal((true, 1), (handled, _runner.Unpauses));
    }

    [Fact]
    public void TryInvoke_PauseResumeWhileIdle_IsNotHandled()
    {
        Assert.False(_workspace.TryInvoke(PageShortcut.PauseResume));
    }

    [Fact]
    public void TryInvoke_StartBeforeChecks_IsNotHandled()
    {
        Assert.False(_workspace.TryInvoke(PageShortcut.Start));
    }

    [Fact]
    public async Task TryInvoke_StartChecksPassed_StartsTheRun()
    {
        await _workspace.Preflight.RecheckAsync();

        var handled = _workspace.TryInvoke(PageShortcut.Start);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_runner.LastRequest is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, Ct);
        }

        Assert.Equal((true, true), (handled, _runner.LastRequest is not null));
        _runner.Run.TrySetResult(new PipelineRunSummary(0, 0, 0, false, TimeSpan.Zero));
    }

    [Fact]
    public async Task BlockingCheck_TexconvMissing_IsTheTexconvCheckWithItsFix()
    {
        _probe.TexconvProblem = "texconv.exe was not found.";

        await _workspace.Preflight.RecheckAsync();

        Assert.Equal((PreflightCheckKind.Texconv, "Open Settings"), (_workspace.BlockingCheck?.Kind, _workspace.BlockingCheck?.FixLabel));
    }

    [Fact]
    public async Task BlockingCheck_ChecksPassed_IsNull()
    {
        await _workspace.Preflight.RecheckAsync();

        Assert.Null(_workspace.BlockingCheck);
    }
}
