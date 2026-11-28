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

    public MainWindowViewModelTests()
    {
        var pages = Enum.GetValues<AppPage>().ToDictionary(page => page, page => page == AppPage.Rules ? (object)_rules : new PagePlaceholderViewModel(page.ToString()));
        _navigation = new NavigationService(page => pages[page], null);
        _viewModel = new MainWindowViewModel(_navigation, pages, new ShellStatusViewModel(_session, _runner, null, action => action()));
    }

    [Theory]
    [InlineData("1", AppPage.Scan)]
    [InlineData("2", AppPage.Rules)]
    [InlineData("3", AppPage.Run)]
    [InlineData("4", AppPage.Package)]
    public async Task GoToStepNumberAsync_Number_ShowsStepsFirstPage(string number, AppPage expected)
    {
        await _viewModel.GoToStepNumberAsync(number);

        Assert.Equal(expected, _navigation.Current);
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

    [Fact]
    public void Navigate_ToStyle_ShowsRulesAndCompareTabs()
    {
        _navigation.NavigateTo(AppPage.Compare);

        Assert.Equal([AppPage.Rules, AppPage.Compare], _viewModel.Tabs.Select(t => t.Page));
    }

    [Fact]
    public void SelectedTab_Changed_NavigatesToItsPage()
    {
        _navigation.NavigateTo(AppPage.Run);

        _viewModel.SelectedTab = _viewModel.Tabs.Single(t => t.Page == AppPage.Queue);

        Assert.Equal(AppPage.Queue, _navigation.Current);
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
}
