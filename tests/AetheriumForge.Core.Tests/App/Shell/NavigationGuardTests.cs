using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed partial class NavigationGuardTests
{
    private readonly FakeTracker _rules = new("Rules edits");
    private readonly FakeTracker _compare = new("Compare edits");
    private readonly FakePrompt _prompt = new();

    [Fact]
    public async Task NavigateToAsync_CleanStep_DoesNotAsk()
    {
        var navigation = await CreateOnStyleAsync();

        await navigation.NavigateToAsync(AppPage.Run);

        Assert.Equal(0, _prompt.Asked);
    }

    [Fact]
    public async Task NavigateToAsync_WithinDirtyStep_DoesNotAsk()
    {
        var navigation = await CreateOnStyleAsync();
        _rules.HasUnsavedChanges = true;

        await navigation.NavigateToAsync(AppPage.Compare);

        Assert.Equal((0, AppPage.Compare), (_prompt.Asked, navigation.Current));
    }

    [Fact]
    public async Task NavigateToAsync_LeavingDirtyStep_Asks()
    {
        var navigation = await CreateOnStyleAsync();
        _compare.HasUnsavedChanges = true;

        await navigation.NavigateToAsync(AppPage.Scan);

        Assert.Equal(["Compare edits"], _prompt.LastDescriptions);
    }

    [Fact]
    public async Task NavigateToAsync_Stay_KeepsPageAndEdits()
    {
        var navigation = await CreateOnStyleAsync();
        _rules.HasUnsavedChanges = true;
        _prompt.Answer = LeaveChoice.Stay;

        var moved = await navigation.NavigateToAsync(AppPage.Run);

        Assert.Equal((false, AppPage.Rules, true), (moved, navigation.Current, _rules.HasUnsavedChanges));
    }

    [Fact]
    public async Task NavigateToAsync_Discard_DropsEditsAndLeaves()
    {
        var navigation = await CreateOnStyleAsync();
        _rules.HasUnsavedChanges = true;
        _compare.HasUnsavedChanges = true;
        _prompt.Answer = LeaveChoice.DiscardAndLeave;

        await navigation.NavigateToAsync(AppPage.Run);

        Assert.Equal((AppPage.Run, 1, 1), (navigation.Current, _rules.Discarded, _compare.Discarded));
    }

    [Fact]
    public async Task NavigateToAsync_Keep_LeavesWithEdits()
    {
        var navigation = await CreateOnStyleAsync();
        _rules.HasUnsavedChanges = true;
        _prompt.Answer = LeaveChoice.KeepAndLeave;

        await navigation.NavigateToAsync(AppPage.Models);

        Assert.Equal((AppPage.Models, 0), (navigation.Current, _rules.Discarded));
    }

    [Fact]
    public async Task NavigateToAsync_WhilePromptOpen_IsIgnored()
    {
        var navigation = await CreateOnStyleAsync();
        _rules.HasUnsavedChanges = true;
        var pending = new TaskCompletionSource<LeaveChoice>();
        _prompt.Pending = pending;
        var first = navigation.NavigateToAsync(AppPage.Run);

        var second = await navigation.NavigateToAsync(AppPage.Scan);
        pending.SetResult(LeaveChoice.KeepAndLeave);
        await first;

        Assert.Equal((false, AppPage.Run, 1), (second, navigation.Current, _prompt.Asked));
    }

    [Fact]
    public async Task NavigateToAsync_RaisesNavigatedOnce()
    {
        var navigation = new NavigationService(Resolve, _prompt);
        var raised = new List<AppPage>();
        navigation.Navigated += (_, page) => raised.Add(page);

        await navigation.NavigateToAsync(AppPage.Queue);

        Assert.Equal([AppPage.Queue], raised);
    }

    [Fact]
    public void NavigateTo_CleanStep_SwitchesSynchronously()
    {
        var navigation = new NavigationService(Resolve, _prompt);

        navigation.NavigateTo(AppPage.Rules);

        Assert.Equal(AppPage.Rules, navigation.Current);
    }

    private async Task<NavigationService> CreateOnStyleAsync()
    {
        var navigation = new NavigationService(Resolve, _prompt);
        await navigation.NavigateToAsync(AppPage.Rules);
        return navigation;
    }

    private FakeTracker? Resolve(AppPage page) => page switch
    {
        AppPage.Rules => _rules,
        AppPage.Compare => _compare,
        _ => null,
    };

    internal sealed partial class FakeTracker(string description) : ObservableObject, IUnsavedChangesTracker
    {
        public string UnsavedChangesDescription { get; } = description;

        [ObservableProperty]
        public partial bool HasUnsavedChanges { get; set; }

        public int Discarded { get; private set; }

        public void DiscardUnsavedChanges()
        {
            Discarded++;
            HasUnsavedChanges = false;
        }
    }

    private sealed class FakePrompt : ILeavePrompt
    {
        public LeaveChoice Answer { get; set; } = LeaveChoice.Stay;

        public TaskCompletionSource<LeaveChoice>? Pending { get; set; }

        public int Asked { get; private set; }

        public IReadOnlyList<string> LastDescriptions { get; private set; } = [];

        public Task<LeaveChoice> AskAsync(string stepTitle, IReadOnlyList<string> descriptions)
        {
            Asked++;
            LastDescriptions = descriptions;
            return Pending?.Task ?? Task.FromResult(Answer);
        }
    }
}
