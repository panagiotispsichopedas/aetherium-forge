using AetheriumForge.App.Controls;
using AetheriumForge.App.Pages.Package;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Packaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Run;

namespace AetheriumForge.Core.Tests.App.Package;

public sealed class PackageViewModelTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeProjectSession _session = new();
    private readonly FakeRunner _runner = new();
    private readonly FakeNavigation _navigation = new(AppPage.Scan);
    private readonly FakePackagePageServices _services = new();
    private FakePackageBuilder _builder = null!;
    private JobStore _store = null!;
    private PackageViewModel? _viewModel;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _builder = new FakePackageBuilder(_folder);
        _store = await JobStore.OpenAsync(Path.Combine(_folder, "forge.db"), Ct);
        await _store.UpsertJobsAsync([RunTestData.Job(@"textures\a.dds", null)], Ct);
        _session.Current = new ProjectInfo(_folder, @"C:\Game", @"C:\Game\Data", Path.Combine(_folder, "output"), Path.Combine(_folder, "work"), ForgeRules.Default);
        _session.Store = _store;
    }

    public async ValueTask DisposeAsync()
    {
        if (_viewModel is not null)
        {
            await _viewModel.LoadingTask;
            _viewModel.Dispose();
        }

        await _store.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Load_ProjectOpen_ShowsPlanTiles()
    {
        var viewModel = await CreateAsync();

        Assert.Equal(("3", "2", "1", "3.0 KB", "50.0 GB"), (viewModel.TexturesText, viewModel.ArchivesText, viewModel.PluginsText, viewModel.TotalSizeText, viewModel.FreeSpaceText));
    }

    [Fact]
    public async Task Load_ProjectOpen_ListsPluginsWithArchives()
    {
        var viewModel = await CreateAsync();

        var plugin = Assert.Single(viewModel.Plugins);
        Assert.Equal(
            ("AetheriumForge - Textures 01.esp", "2 archives · 3.0 KB · 3 files", "AetheriumForge - Textures 01 - Textures.bsa", "2 files"),
            (plugin.Name, plugin.Summary, plugin.Archives[1].Name, plugin.Archives[1].FilesText));
    }

    [Fact]
    public async Task Load_PlanWarnings_AreShown()
    {
        _builder.Warnings = ["Low disk space on D:."];

        var viewModel = await CreateAsync();

        Assert.Equal(["Low disk space on D:."], viewModel.Warnings);
    }

    [Fact]
    public async Task Load_ProjectOpen_ShowsOutputZipPath()
    {
        var viewModel = await CreateAsync();

        Assert.Equal(Path.Combine(_folder, "Aetherium Forge Textures 1.0.0.zip"), viewModel.OutputZipPath);
    }

    [Fact]
    public async Task Load_PlanFails_ShowsErrorAndBlocksBuild()
    {
        _builder.PlanException = new IOException("disk gone");

        var viewModel = await CreateAsync();

        Assert.Equal(("The package could not be planned: disk gone", false), (viewModel.PlanError, viewModel.BuildCommand.CanExecute(null)));
    }

    [Fact]
    public async Task Constructor_NoBuilder_IsUnavailable()
    {
        _viewModel = new PackageViewModel(null, _session, _runner, _navigation, _services, action => action(), TimeSpan.Zero);
        await _viewModel.LoadingTask;

        Assert.Equal((false, false, false), (_viewModel.IsAvailable, _viewModel.ShowContent, _viewModel.BuildCommand.CanExecute(null)));
    }

    [Fact]
    public async Task Constructor_NoProject_ShowsNoProjectWithGoToProject()
    {
        _session.Current = null;
        var viewModel = await CreateAsync();

        viewModel.GoToProjectCommand.Execute(null);

        Assert.Equal((true, AppPage.Scan), (viewModel.ShowNoProject, _navigation.Current));
    }

    [Fact]
    public async Task Navigated_ToPackage_PlansAgain()
    {
        var viewModel = await CreateAsync();
        var before = _builder.PlanCalls;

        _navigation.NavigateTo(AppPage.Package);
        await WaitUntilAsync(() => !viewModel.IsPlanning);

        Assert.Equal(before + 1, _builder.PlanCalls);
    }

    [Fact]
    public async Task RunEnded_PlansAgain()
    {
        var viewModel = await CreateAsync();
        var before = _builder.PlanCalls;

        _runner.SetState(PipelineState.Idle, new PipelineRunSummary(1, 0, 0, false, TimeSpan.FromSeconds(1)));
        await WaitUntilAsync(() => !viewModel.IsPlanning);

        Assert.Equal(before + 1, _builder.PlanCalls);
    }

    [Fact]
    public async Task ModName_Changed_PlansWithNewName()
    {
        var viewModel = await CreateAsync();

        viewModel.ModName = "My Textures";
        await WaitUntilAsync(() => !viewModel.IsPlanning);

        Assert.Equal("My Textures", _builder.LastOptions!.ModName);
    }

    [Fact]
    public async Task ArchiveLimit_Changed_PlansWithLimitInBytes()
    {
        var viewModel = await CreateAsync();

        viewModel.ArchiveLimitMiB = 500;
        await WaitUntilAsync(() => !viewModel.IsPlanning);

        Assert.Equal(500L * 1024 * 1024, _builder.LastOptions!.MaxArchiveBytes);
    }

    [Theory]
    [InlineData("", "1.0.0", 1900)]
    [InlineData("bad:name", "1.0.0", 1900)]
    [InlineData("Name", "", 1900)]
    [InlineData("Name", "1 0", 1900)]
    [InlineData("Name", "1.0.0", 10)]
    [InlineData("Name", "1.0.0", 5000)]
    public async Task Inputs_Invalid_ShowErrorAndBlockBuild(string name, string version, int limit)
    {
        var viewModel = await CreateAsync();

        viewModel.ModName = name;
        viewModel.Version = version;
        viewModel.ArchiveLimitMiB = limit;

        Assert.Equal((true, false), (viewModel.InputError?.StartsWith('✖'), viewModel.BuildCommand.CanExecute(null)));
    }

    [Fact]
    public async Task Build_Progress_ShowsStepDetailAndPercent()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);

        _builder.Progress!.Report(new PackageProgress(PackageStep.Archives, 0.25, "AetheriumForge - Textures 01.bsa"));

        Assert.Equal(
            ("Step 2 of 5 · Writing and validating archives", "AetheriumForge - Textures 01.bsa", 25d, true),
            (viewModel.BuildStepText, viewModel.BuildDetail, viewModel.BuildPercent, viewModel.IsBuilding));
        _builder.Build.SetResult(Result(viewModel));
        await build;
    }

    [Fact]
    public async Task Build_Succeeds_ShowsResultAndIsBuilt()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);

        await File.WriteAllTextAsync(viewModel.OutputZipPath!, "zip", Ct);
        _builder.Build.SetResult(Result(viewModel));
        await build;

        Assert.Equal((false, true, true, BannerKind.Success, "3.0 KB", "1m 05s"), (viewModel.IsBuilding, viewModel.HasResult, viewModel.IsBuilt, viewModel.StatusKind, viewModel.ResultSizeText, viewModel.ResultElapsedText));
    }

    [Fact]
    public async Task ShowResultInFolder_AfterBuild_ShowsZip()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        _builder.Build.SetResult(Result(viewModel));
        await build;

        viewModel.ShowResultInFolderCommand.Execute(null);

        Assert.Equal([viewModel.Result!.ZipPath], _services.ShownFiles);
    }

    [Fact]
    public async Task OpenOutputFolder_OpensZipFolder()
    {
        var viewModel = await CreateAsync();

        viewModel.OpenOutputFolderCommand.Execute(null);

        Assert.Equal([_folder], _services.OpenedFolders);
    }

    [Fact]
    public async Task CancelBuild_WhileBuilding_ShowsCancelledWithoutResult()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);

        viewModel.CancelBuildCommand.Execute(null);
        await build;

        Assert.Equal((false, false, BannerKind.Info, "Build cancelled. No package was written."), (viewModel.IsBuilding, viewModel.HasResult, viewModel.StatusKind, viewModel.StatusMessage));
    }

    [Fact]
    public async Task Build_Fails_ShowsDanger()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);

        _builder.Build.SetException(new InvalidDataException("archive validation failed"));
        await build;

        Assert.Equal((false, BannerKind.Danger, "The build failed: archive validation failed"), (viewModel.IsBuilding, viewModel.StatusKind, viewModel.StatusMessage));
    }

    [Fact]
    public async Task Build_WhileBuilding_CannotStartAgain()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);

        var canBuild = viewModel.BuildCommand.CanExecute(null);
        _builder.Build.SetResult(Result(viewModel));
        await build;

        Assert.False(canBuild);
    }

    [Fact]
    public async Task Build_RemembersModNameAndVersionInProject()
    {
        var viewModel = await CreateAsync();
        viewModel.ModName = "My Textures";
        viewModel.Version = "2.1.0";
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        _builder.Build.SetResult(Result(viewModel));
        await build;

        Assert.Equal(("My Textures", "2.1.0"), (await _store.GetProjectValueAsync(ProjectKeys.PackageModName, Ct), await _store.GetProjectValueAsync(ProjectKeys.PackageVersion, Ct)));
    }

    [Fact]
    public async Task Load_RememberedValues_FillInputs()
    {
        await _store.SetProjectValueAsync(ProjectKeys.PackageModName, "Stored Name", Ct);
        await _store.SetProjectValueAsync(ProjectKeys.PackageVersion, "3.0", Ct);

        var viewModel = await CreateAsync();

        Assert.Equal(("Stored Name", "3.0", "Stored Name"), (viewModel.ModName, viewModel.Version, _builder.LastOptions!.ModName));
    }

    [Fact]
    public async Task Build_RemembersArchiveLimitInProject()
    {
        var viewModel = await CreateAsync();
        viewModel.ArchiveLimitMiB = 700;
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        _builder.Build.SetResult(Result(viewModel));
        await build;

        Assert.Equal("700", await _store.GetProjectValueAsync(ProjectKeys.PackageArchiveLimitMiB, Ct));
    }

    [Fact]
    public async Task Load_RememberedArchiveLimit_FillsInputAndPlan()
    {
        await _store.SetProjectValueAsync(ProjectKeys.PackageArchiveLimitMiB, "700", Ct);

        var viewModel = await CreateAsync();

        Assert.Equal((700m, 700L * 1024 * 1024), (viewModel.ArchiveLimitMiB, _builder.LastOptions!.MaxArchiveBytes));
    }

    [Theory]
    [InlineData("junk")]
    [InlineData("0")]
    [InlineData("999999")]
    public async Task Load_InvalidRememberedArchiveLimit_UsesDefault(string stored)
    {
        await _store.SetProjectValueAsync(ProjectKeys.PackageArchiveLimitMiB, stored, Ct);

        var viewModel = await CreateAsync();

        Assert.Equal((decimal)(PackageOptions.DefaultMaxArchiveBytes / (1024 * 1024)), viewModel.ArchiveLimitMiB);
    }

    [Fact]
    public async Task Forging_LocksBuildWithGoToForge()
    {
        _runner.State = PipelineState.Running;
        var viewModel = await CreateAsync();

        Assert.Equal((false, PackageViewModel.ForgingLockReason, "Go to Forge"), (viewModel.BuildCommand.CanExecute(null), viewModel.BuildBlockedReason, viewModel.BuildFixLabel));
    }

    [Fact]
    public async Task FixBuildBlocked_Forging_OpensForge()
    {
        _runner.State = PipelineState.Paused;
        var viewModel = await CreateAsync();

        viewModel.FixBuildBlockedCommand.Execute(null);

        Assert.Equal(AppPage.Forge, _navigation.Current);
    }

    [Fact]
    public async Task RunStarts_LocksBuild()
    {
        var viewModel = await CreateAsync();

        _runner.SetState(PipelineState.Running);

        Assert.Equal((true, false), (viewModel.IsForging, viewModel.BuildCommand.CanExecute(null)));
    }

    [Fact]
    public async Task RunEnds_UnlocksBuild()
    {
        _runner.State = PipelineState.Running;
        var viewModel = await CreateAsync();

        _runner.SetState(PipelineState.Idle, new PipelineRunSummary(1, 0, 0, false, TimeSpan.FromSeconds(1)));
        await WaitUntilAsync(() => !viewModel.IsPlanning);

        Assert.True(viewModel.BuildCommand.CanExecute(null));
    }

    [Fact]
    public async Task NothingForged_BlocksBuildWithGoToForge()
    {
        _builder.TextureCount = 0;

        var viewModel = await CreateAsync();

        Assert.Equal((false, BuildBlockedFix.OpenForge), (viewModel.BuildCommand.CanExecute(null), viewModel.BuildFix));
    }

    [Fact]
    public async Task TryInvoke_Start_Builds()
    {
        var viewModel = await CreateAsync();

        var handled = viewModel.TryInvoke(PageShortcut.Start);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        _builder.Build.SetResult(Result(viewModel));
        await WaitUntilAsync(() => !viewModel.IsBuilding);

        Assert.True(handled);
    }

    [Fact]
    public async Task ConfirmClose_NotBuilding_ClosesWithoutAsking()
    {
        var viewModel = await CreateAsync();

        Assert.Equal((true, 0), (await viewModel.ConfirmCloseAsync(), _services.CloseQuestions));
    }

    [Fact]
    public async Task ConfirmClose_BuildingAndKeep_StaysAndKeepsBuilding()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        _services.CloseAnswer = false;

        var close = await viewModel.ConfirmCloseAsync();
        var building = viewModel.IsBuilding;
        _builder.Build.SetResult(Result(viewModel));
        await build;

        Assert.Equal((false, true), (close, building));
    }

    [Fact]
    public async Task ConfirmClose_BuildingAndCancel_CancelsBuildThenCloses()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        _services.CloseAnswer = true;

        var close = await viewModel.ConfirmCloseAsync();

        Assert.Equal((true, false, "Build cancelled. No package was written."), (close, viewModel.IsBuilding, viewModel.StatusMessage));
        await build;
    }

    [Fact]
    public async Task IsBuilt_ZipNewerThanLastDone_IsTrue()
    {
        await MarkDoneAsync();
        var zip = Path.Combine(_folder, "Aetherium Forge Textures 1.0.0.zip");
        await File.WriteAllTextAsync(zip, "zip", Ct);
        File.SetLastWriteTimeUtc(zip, DateTime.UtcNow.AddMinutes(5));

        var viewModel = await CreateAsync();

        Assert.True(viewModel.IsBuilt);
    }

    [Fact]
    public async Task IsBuilt_ZipOlderThanLastDone_IsFalse()
    {
        var zip = Path.Combine(_folder, "Aetherium Forge Textures 1.0.0.zip");
        await File.WriteAllTextAsync(zip, "zip", Ct);
        File.SetLastWriteTimeUtc(zip, DateTime.UtcNow.AddDays(-1));
        await MarkDoneAsync();

        var viewModel = await CreateAsync();

        Assert.False(viewModel.IsBuilt);
    }

    [Fact]
    public async Task IsBuilt_ModNameChangedAfterBuild_IsFalse()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        await File.WriteAllTextAsync(viewModel.OutputZipPath!, "zip", Ct);
        _builder.Build.SetResult(Result(viewModel));
        await build;

        viewModel.ModName = "Other Name";
        await WaitUntilAsync(() => !viewModel.IsPlanning);

        Assert.False(viewModel.IsBuilt);
    }

    [Fact]
    public async Task InputChanges_WithDelay_PlanOnceAfterTheLast()
    {
        _viewModel = new PackageViewModel(_builder, _session, _runner, _navigation, _services, action => action(), TimeSpan.FromMilliseconds(50));
        await _viewModel.LoadingTask;
        var before = _builder.PlanCalls;

        _viewModel.ModName = "A";
        _viewModel.ModName = "AB";
        _viewModel.ModName = "ABC";
        await WaitUntilAsync(() => _builder.PlanCalls > before && !_viewModel.IsPlanning);
        await Task.Delay(100, Ct);

        Assert.Equal((before + 1, "ABC"), (_builder.PlanCalls, _builder.LastOptions!.ModName));
    }

    [Fact]
    public async Task RefreshPlan_WhileBuilding_KeepsBuildPlan()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        var before = _builder.PlanCalls;

        await viewModel.RefreshPlanCommand.ExecuteAsync(null);
        var after = _builder.PlanCalls;
        _builder.Build.SetResult(Result(viewModel));
        await build;

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task SessionChanged_WhileBuilding_ReloadsAfterBuild()
    {
        var viewModel = await CreateAsync();
        var build = viewModel.BuildCommand.ExecuteAsync(null);
        await _builder.BuildStarted.Task.WaitAsync(Ct);
        var before = _builder.PlanCalls;

        _session.RaiseChanged();
        var duringBuild = _builder.PlanCalls;
        _builder.Build.SetResult(Result(viewModel));
        await build;
        await viewModel.LoadingTask;

        Assert.Equal((before, before + 1, true), (duringBuild, _builder.PlanCalls, viewModel.HasResult));
    }

    [Fact]
    public async Task IsBuilt_NoZip_IsFalse()
    {
        var viewModel = await CreateAsync();

        Assert.False(viewModel.IsBuilt);
    }

    private static PackageResult Result(PackageViewModel viewModel) =>
        new(viewModel.OutputZipPath!, 3072, ["AetheriumForge - Textures 01.esp"], [], TimeSpan.FromSeconds(65));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5, CancellationToken.None);
        }

        Assert.True(condition());
    }

    private async Task MarkDoneAsync()
    {
        var job = await _store.GetJobsAsync(ct: Ct).FirstAsync(Ct);
        await _store.MarkDoneAsync(job.Id, 1.0, Ct);
    }

    private async Task<PackageViewModel> CreateAsync()
    {
        _viewModel = new PackageViewModel(_builder, _session, _runner, _navigation, _services, action => action(), TimeSpan.Zero);
        await _viewModel.LoadingTask;
        await WaitUntilAsync(() => !_viewModel.IsPlanning);
        return _viewModel;
    }
}
