using AetheriumForge.App.Services;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class UnsavedChangesGuardTests
{
    private readonly NavigationGuardTests.FakeTracker _style = new("Style edits");
    private readonly NavigationGuardTests.FakeTracker _other = new("Other edits");
    private readonly FakeDiscardPrompt _prompt = new();
    private readonly UnsavedChangesGuard _guard;

    public UnsavedChangesGuardTests() => _guard = new UnsavedChangesGuard(() => [_style, _other], _prompt);

    [Fact]
    public async Task ConfirmDiscardAsync_NothingUnsaved_GoesAheadWithoutAsking()
    {
        var ok = await _guard.ConfirmDiscardAsync("close the app");

        Assert.Equal((true, 0), (ok, _prompt.Asked));
    }

    [Fact]
    public async Task ConfirmDiscardAsync_UserKeepsEditing_StopsAndKeepsEdits()
    {
        _style.HasUnsavedChanges = true;

        var ok = await _guard.ConfirmDiscardAsync("rescan");

        Assert.Equal((false, true, 0), (ok, _style.HasUnsavedChanges, _style.Discarded));
    }

    [Fact]
    public async Task ConfirmDiscardAsync_UserDiscards_DropsOnlyDirtyEditsAndGoesAhead()
    {
        _style.HasUnsavedChanges = true;
        _prompt.Answer = true;

        var ok = await _guard.ConfirmDiscardAsync("open another project");

        Assert.Equal((true, 1, 0), (ok, _style.Discarded, _other.Discarded));
    }

    [Fact]
    public async Task AskDiscardAsync_UserAgrees_KeepsEditsUntilTheActionHappens()
    {
        // Closing asks first and may still be cancelled by the run prompt: the edits must survive that.
        _style.HasUnsavedChanges = true;
        _prompt.Answer = true;

        var ok = await _guard.AskDiscardAsync("close the app");

        Assert.Equal((true, 0, true), (ok, _style.Discarded, _style.HasUnsavedChanges));
    }

    [Fact]
    public async Task ConfirmDiscardAsync_Dirty_ListsWhatIsUnsavedAndTheAction()
    {
        _style.HasUnsavedChanges = true;

        await _guard.ConfirmDiscardAsync("close the app");

        Assert.Equal(("close the app", "Style edits"), (_prompt.LastAction, string.Join("|", _prompt.LastDescriptions)));
    }

    private sealed class FakeDiscardPrompt : IDiscardPrompt
    {
        public bool Answer { get; set; }

        public int Asked { get; private set; }

        public string? LastAction { get; private set; }

        public IReadOnlyList<string> LastDescriptions { get; private set; } = [];

        public Task<bool> AskDiscardAsync(string action, IReadOnlyList<string> descriptions)
        {
            Asked++;
            LastAction = action;
            LastDescriptions = descriptions;
            return Task.FromResult(Answer);
        }
    }
}
