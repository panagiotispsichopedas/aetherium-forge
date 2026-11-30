using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;

namespace AetheriumForge.Core.Tests.App.Compare;

/// <summary>The Style workspace's single Apply: every dirty look scope saved, one question for the finished textures.</summary>
public sealed class CompareApplyAllTests : IDisposable
{
    private readonly CompareFakeData _data = new();
    private readonly CompareFakeDialogs _dialogs = new() { Answer = true };
    private readonly PreviewEngine _engine = new(new CompareFakeBackend(), () => PipelineState.Idle, PreviewMemoryCache.DefaultCapacityBytes, LookRenderer.Render, null);

    public void Dispose() => _engine.Dispose();

    [Fact]
    public async Task ApplyAllAsync_AllAndGroupEdited_SavesBoth()
    {
        var viewModel = await EditedAsync();

        await viewModel.ApplyAllAsync();

        Assert.Equal((0.2, 1.3), (_data.Rules.Look?.Brightness, _data.Rules.Groups[0].Look?.Contrast));
    }

    [Fact]
    public async Task ApplyAllAsync_AllAndGroupEdited_AsksOnceAndRequeuesEachJobOnce()
    {
        var viewModel = await EditedAsync();

        await viewModel.ApplyAllAsync();

        Assert.Equal((1, "1,2"), (_dialogs.Questions.Count, string.Join(",", _data.Requeued.Order())));
    }

    [Fact]
    public async Task ApplyAllAsync_Saved_LeavesNoUnsavedScope()
    {
        var viewModel = await EditedAsync();

        await viewModel.ApplyAllAsync();

        Assert.False(viewModel.HasUnsavedChanges);
    }

    [Fact]
    public async Task ApplyAllAsync_NothingEdited_SavesNothing()
    {
        var viewModel = new CompareViewModel(_engine, _data, _dialogs, new Random(5));
        await viewModel.RefreshAsync();

        var ok = await viewModel.ApplyAllAsync();

        Assert.Equal((true, 0), (ok, _data.Saves));
    }

    private async Task<CompareViewModel> EditedAsync()
    {
        _data.Jobs.Add(CompareFakeData.Job(1, "Clutter"));
        _data.Jobs.Add(CompareFakeData.Job(2, "Large"));
        var viewModel = new CompareViewModel(_engine, _data, _dialogs, new Random(5));
        await viewModel.RefreshAsync();
        viewModel.Look.Scope = LookScope.All;
        viewModel.Look.SetValue(LookControl.Brightness, 0.2);
        viewModel.Look.Scope = LookScope.Group;
        viewModel.Look.SetValue(LookControl.Contrast, 1.3);
        return viewModel;
    }
}
