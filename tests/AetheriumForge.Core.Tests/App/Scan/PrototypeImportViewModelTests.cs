using AetheriumForge.App.Controls;
using AetheriumForge.App.Pages.Scan;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Rules;

namespace AetheriumForge.Core.Tests.App.Scan;

public sealed class PrototypeImportViewModelTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private JobStore _store = null!;
    private Rules.FakeProjectSession _session = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        var layout = ProjectLayout.For(_root);
        _store = await JobStore.OpenAsync(layout.DatabasePath, TestContext.Current.CancellationToken);
        _session = new Rules.FakeProjectSession(new ProjectInfo(layout.Root, @"E:\Game", @"E:\Game\Data", layout.OutputRoot, layout.WorkRoot, ForgeRules.Default), _store);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static PrototypeImportReport Report(bool dryRun) => new(
        @"E:\Proto\mod", null, dryRun, false, false, [new PrototypeImportedTexture(@"textures\a.dds", PrototypePlacement.HardLink)], [], [], null);

    [Fact]
    public async Task ChooseThenConfirm_DryRunThenImport_ShowsSuccessAndNotifiesJobs()
    {
        // Arrange
        var importer = new FakeImporter();
        var picker = new FakeFolderPicker();
        picker.Answers.Enqueue(@"E:\Proto");
        var viewModel = new PrototypeImportViewModel(importer, _session, picker, postToUi: action => action());

        // Act
        await viewModel.ChooseFolderCommand.ExecuteAsync(null);
        var pendingAfterDryRun = viewModel.HasPending;
        await viewModel.ConfirmCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(
            (true, "True,False", BannerKind.Success, 1, false),
            (pendingAfterDryRun, string.Join(',', importer.Requests.Select(r => r.DryRun)), viewModel.ResultKind, _session.JobsChangedCount, viewModel.HasPending));
    }

    [Fact]
    public void CanStart_WhileForging_IsFalse()
    {
        var runner = new FakeForgeRunner();
        var viewModel = new PrototypeImportViewModel(new FakeImporter(), _session, new FakeFolderPicker(), runner, postToUi: action => action());

        runner.SetState(PipelineState.Running);

        Assert.False(viewModel.ChooseFolderCommand.CanExecute(null));
    }

    private sealed class FakeImporter : IPrototypeImporter
    {
        public List<PrototypeImportRequest> Requests { get; } = [];

        public Task<PrototypeImportReport> ImportAsync(
            JobStore store,
            ProjectLayout project,
            PrototypeImportRequest request,
            IProgress<PrototypeImportProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Report(request.DryRun));
        }
    }
}
