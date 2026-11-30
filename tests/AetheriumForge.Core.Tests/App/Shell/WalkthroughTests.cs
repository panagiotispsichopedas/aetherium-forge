using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Tests.App.Run;

namespace AetheriumForge.Core.Tests.App.Shell;

/// <summary>The first-run walkthrough: the stage rules (Project → Style → Forge → Start) and the stored dismissal.</summary>
public sealed class WalkthroughTests
{
    private static readonly WalkthroughInputs _scanned = new(HasProject: true, Queued: 12, IsForging: false, AppStep.Project, StyleAccepted: false, PreflightPassed: false, PreflightChecking: false);

    [Fact]
    public void Compute_NoProjectOnProject_AsksToScanWithoutButton()
    {
        var step = Walkthrough.Compute(_scanned with { HasProject = false, Queued = 0 });

        Assert.Equal((WalkthroughStage.Scan, WalkthroughAction.None), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_NoProjectElsewhere_OffersProject()
    {
        var step = Walkthrough.Compute(_scanned with { HasProject = false, CurrentStep = AppStep.ModelsGpu });

        Assert.Equal((WalkthroughStage.Scan, WalkthroughAction.OpenProject), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_ProjectWithNothingQueued_StaysOnScan()
    {
        var step = Walkthrough.Compute(_scanned with { Queued = 0 });

        Assert.Equal(WalkthroughStage.Scan, step.Stage);
    }

    [Fact]
    public void Compute_NothingQueuedOnProject_OffersForgeTabs()
    {
        // Everything done, failed or skipped: a rescan may change nothing, so Forge's tabs are the way on.
        var step = Walkthrough.Compute(_scanned with { Queued = 0 });

        Assert.Equal(WalkthroughAction.OpenForge, step.Action);
    }

    [Fact]
    public void Compute_ScannedOnProject_OffersStyle()
    {
        var step = Walkthrough.Compute(_scanned);

        Assert.Equal((WalkthroughStage.Style, WalkthroughAction.OpenStyle), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_ScannedOnStyle_OffersToKeepTheDefaults()
    {
        var step = Walkthrough.Compute(_scanned with { CurrentStep = AppStep.Style });

        Assert.Equal((WalkthroughStage.Style, WalkthroughAction.AcceptStyle), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_StyleAcceptedCheckFailedOnModels_OffersBackToForge()
    {
        // A pre-flight fix opened Models & GPU: the guide brings the user back, so the fix is never a dead end.
        var step = Walkthrough.Compute(_scanned with { StyleAccepted = true, CurrentStep = AppStep.ModelsGpu });

        Assert.Equal((WalkthroughStage.Preflight, WalkthroughAction.OpenForge), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_StyleAcceptedCheckFailedOnForge_PointsAtTheFixButtons()
    {
        var step = Walkthrough.Compute(_scanned with { StyleAccepted = true, CurrentStep = AppStep.Forge });

        Assert.Equal((WalkthroughStage.Preflight, WalkthroughAction.None), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_ChecksPassedOnForge_OffersStart()
    {
        var step = Walkthrough.Compute(_scanned with { StyleAccepted = true, CurrentStep = AppStep.Forge, PreflightPassed = true });

        Assert.Equal((WalkthroughStage.Start, WalkthroughAction.Start), (step.Stage, step.Action));
    }

    [Fact]
    public void Compute_ChecksStillRunning_WaitsForThem()
    {
        var step = Walkthrough.Compute(_scanned with { StyleAccepted = true, CurrentStep = AppStep.Forge, PreflightPassed = true, PreflightChecking = true });

        Assert.Equal(WalkthroughStage.Preflight, step.Stage);
    }

    [Fact]
    public void Compute_Forging_OffersToFinish()
    {
        var step = Walkthrough.Compute(_scanned with { IsForging = true });

        Assert.Equal((WalkthroughStage.Forging, WalkthroughAction.Finish), (step.Stage, step.Action));
    }

    [Theory]
    [InlineData(WalkthroughAction.None, "")]
    [InlineData(WalkthroughAction.AcceptStyle, "Keep the defaults, go to Forge")]
    [InlineData(WalkthroughAction.Start, "Start forging")]
    public void LabelOf_Action_IsTheButtonText(WalkthroughAction action, string expected)
    {
        Assert.Equal(expected, Walkthrough.LabelOf(action));
    }

    [Fact]
    public async Task LoadAsync_NeverDismissed_IsActive()
    {
        using var walkthrough = Create(new MemorySettings(), out _);

        await walkthrough.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(walkthrough.IsActive);
    }

    [Fact]
    public async Task LoadAsync_DismissedBefore_StaysHidden()
    {
        var settings = new MemorySettings();
        settings.Values[AppSettingKeys.WalkthroughDismissed] = "true";
        using var walkthrough = Create(settings, out _);

        await walkthrough.LoadAsync(TestContext.Current.CancellationToken);

        Assert.False(walkthrough.IsActive);
    }

    [Fact]
    public async Task DismissAsync_Active_HidesAndStoresTheDismissal()
    {
        var settings = new MemorySettings();
        using var walkthrough = Create(settings, out _);
        await walkthrough.LoadAsync(TestContext.Current.CancellationToken);

        await walkthrough.DismissAsync();

        Assert.Equal((false, "true"), (walkthrough.IsActive, settings.Values.GetValueOrDefault(AppSettingKeys.WalkthroughDismissed)));
    }

    [Fact]
    public async Task RunActionAsync_NoProjectOnModels_OpensProject()
    {
        using var walkthrough = Create(new MemorySettings(), out var navigation, AppPage.Models);
        await walkthrough.LoadAsync(TestContext.Current.CancellationToken);

        await walkthrough.RunActionAsync();

        Assert.Equal(AppPage.Scan, navigation.Current);
    }

    private static WalkthroughViewModel Create(MemorySettings settings, out FakeNavigation navigation, AppPage page = AppPage.Scan)
    {
        navigation = new FakeNavigation(page);
        return new WalkthroughViewModel(navigation, new ShellStatusViewModel(null, null, null, action => action()), settings: settings);
    }

    private sealed class MemorySettings : IAppSettingsDatabase
    {
        public Dictionary<string, string?> Values { get; } = [];

        public string DatabasePath => "memory";

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(Values.GetValueOrDefault(key));

        public Task SetAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
        {
            foreach (var (key, value) in values)
            {
                Values[key] = value;
            }

            return Task.CompletedTask;
        }
    }
}
