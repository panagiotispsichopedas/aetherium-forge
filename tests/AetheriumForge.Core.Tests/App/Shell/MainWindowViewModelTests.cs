using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Tests.App.Queue;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class MainWindowViewModelTests
{
    private readonly NavigationGuardTests.FakeTracker _rules = new("Rules edits");
    private readonly FakeForgeRunner _runner = new();
    private readonly FakeProjectSession _session = new();
    private readonly NavigationService _navigation;
    private readonly MainWindowViewModel _viewModel;
    private readonly Dictionary<AppPage, object> _pages;

    public MainWindowViewModelTests()
    {
        var pages = _pages = Enum.GetValues<AppPage>().ToDictionary(page => page, page => page == AppPage.Style ? (object)_rules : new PagePlaceholderViewModel(page.ToString()));
        _navigation = new NavigationService(page => pages[page], null);
        _viewModel = new MainWindowViewModel(_navigation, pages, new ShellStatusViewModel(_session, _runner, null, action => action()));
    }

    [Theory]
    [InlineData("1", AppPage.Scan)]
    [InlineData("2", AppPage.Style)]
    [InlineData("3", AppPage.Forge)]
    [InlineData("4", AppPage.Package)]
    public async Task GoToStepNumberAsync_Number_ShowsStepsFirstPage(string number, AppPage expected)
    {
        await _viewModel.GoToStepNumberAsync(number);

        Assert.Equal(expected, _navigation.Current);
    }

    [Fact]
    public async Task PackageBuilt_PackageStepDone()
    {
        var folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var store = await Core.Jobs.JobStore.OpenAsync(Path.Combine(folder, "forge.db"), TestContext.Current.CancellationToken);
        try
        {
            await store.UpsertJobsAsync([Run.RunTestData.Job(@"textures\a.dds", null) with { State = Core.Jobs.JobState.Done }], TestContext.Current.CancellationToken);
            var package = new Package.FakePackageBuildState();
            var pages = new Dictionary<AppPage, object>(_pages) { [AppPage.Package] = package };
            var status = new ShellStatusViewModel(_session, _runner, null, action => action());
            var viewModel = new MainWindowViewModel(new NavigationService(page => pages[page], null), pages, status);
            _session.Open(folder, store);
            await status.RefreshCountsAsync();

            package.SetBuilt(true);

            Assert.Equal(StepStatus.Done, viewModel.Steps.Single(s => s.Step == AppStep.Package).State.Status);
            status.Dispose();
        }
        finally
        {
            await store.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task GoToStepNumberAsync_OutOfRange_StaysPut()
    {
        await _viewModel.GoToStepNumberAsync("9");

        Assert.Equal(AppPage.Scan, _navigation.Current);
    }

    [Fact]
    public async Task GoToStepAsync_ReturningToStep_ShowsLastTab()
    {
        _navigation.NavigateTo(AppPage.Queue);
        _navigation.NavigateTo(AppPage.Scan);

        await _viewModel.GoToStepAsync(AppStep.Forge);

        Assert.Equal(AppPage.Queue, _navigation.Current);
    }

    [Theory]
    [InlineData(AppPage.Rules, AppPage.Style)]
    [InlineData(AppPage.Compare, AppPage.Style)]
    [InlineData(AppPage.Run, AppPage.Forge)]
    [InlineData(AppPage.Queue, AppPage.Forge)]
    public void Navigate_ToHostedPage_ShowsItsWorkspace(AppPage page, AppPage workspace)
    {
        _navigation.NavigateTo(page);

        Assert.Same(_pages[workspace], _viewModel.CurrentPage);
    }

    [Fact]
    public void Navigate_ToStyle_ShowsNoTabs()
    {
        _navigation.NavigateTo(AppPage.Compare);

        Assert.False(_viewModel.HasTabs);
    }

    [Fact]
    public void Navigate_MarksOnlyCurrentStep()
    {
        _navigation.NavigateTo(AppPage.Models);

        Assert.Equal([AppStep.ModelsGpu], _viewModel.Steps.Append(_viewModel.Tool).Where(s => s.IsCurrent).Select(s => s.Step));
    }

    [Fact]
    public void UnsavedRules_StyleStepShowsAttention()
    {
        _session.Open(Path.GetTempPath(), null!);
        _rules.HasUnsavedChanges = true;

        Assert.Equal(StepStatus.Attention, _viewModel.Steps.Single(s => s.Step == AppStep.Style).Status);
    }

    [Fact]
    public void Forging_OnProjectStep_ShowsLockBanner()
    {
        _runner.SetState(PipelineState.Running);

        Assert.True(_viewModel.ShowForgingBanner);
    }

    [Fact]
    public void Forging_OnForgeStep_HidesLockBanner()
    {
        _navigation.NavigateTo(AppPage.Run);

        _runner.SetState(PipelineState.Running);

        Assert.False(_viewModel.ShowForgingBanner);
    }

    [Fact]
    public async Task OpenSettingsAsync_RailMenuShortcut_ShowsTheSettingsTabOfModelsAndGpu()
    {
        await _viewModel.OpenSettingsAsync();

        Assert.Equal(
            (AppPage.Settings, AppStep.ModelsGpu, AppPage.Settings, true, (object)_pages[AppPage.Settings]),
            (_navigation.Current, _viewModel.CurrentStep, _viewModel.SelectedTab?.Page, _viewModel.HasTabs, _viewModel.CurrentPage));
    }

    [Fact]
    public void ModelsGpuStep_Tabs_AreModelsThenSettings()
    {
        Assert.Equal([AppPage.Models, AppPage.Settings], AppSteps.PagesOf(AppStep.ModelsGpu));
    }
}