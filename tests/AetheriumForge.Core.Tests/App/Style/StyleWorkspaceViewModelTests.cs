using AetheriumForge.App.Pages.Compare;
using AetheriumForge.App.Pages.Rules;
using AetheriumForge.App.Pages.Style;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Compare;
using AetheriumForge.Core.Tests.App.Rules;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Tests.App.Style;

/// <summary>The Style workspace over a real Rules editor and Compare preview sharing one job store.</summary>
public sealed class StyleWorkspaceViewModelTests : IAsyncLifetime
{
    private static readonly ForgeRules _rules = new()
    {
        Groups =
        [
            new GroupRule { Name = "Clutter", Match = [@"*\clutter\*"], Cap = 2048, MaxFactor = 4, Model = "fake", NormalStrength = 1.4, Look = new LookOverrides { NormalStrength = 1.4 } },
            new GroupRule { Name = "Large", Match = ["*"], Cap = 4096, MaxFactor = 4, Model = "fake" },
        ],
        MinSource = ForgeRules.DefaultMinSource,
        Exclude = ForgeRules.DefaultExcludedFolders,
    };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private readonly StyleSelection _selection = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeNavigation _navigation = new();
    private readonly FakeRulesPageServices _services = new();
    private readonly FakeForgeRunner _runner = new();
    private readonly CompareFakeDialogs _dialogs = new();
    private readonly PreviewEngine _engine = new(new CompareFakeBackend(), () => PipelineState.Idle, PreviewMemoryCache.DefaultCapacityBytes, LookRenderer.Render, null);
    private JobStore _store = null!;
    private FakeProjectSession _session = null!;
    private RulesViewModel _rulesEditor = null!;
    private CompareViewModel _compare = null!;
    private StyleWorkspaceViewModel _workspace = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _store = await JobStore.OpenAsync(Path.Combine(_folder, "forge.db"), Ct);
        await _store.UpsertJobsAsync([Job(@"textures\clutter\bucket01.dds", "Clutter"), Job(@"textures\landscape\rock01.dds", "Large")], Ct);
        await _store.SetProjectValueAsync(RulesApplier.RulesProjectKey, _rules.ToJson(), Ct);
        _session = new FakeProjectSession(new ProjectInfo(_folder, "game", "data", "out", "work", _rules), _store);

        _rulesEditor = new RulesViewModel(_session, _navigation, _services, _time, _selection, new SingleServiceProvider(_runner), NullLogger<RulesViewModel>.Instance);
        _compare = new CompareViewModel(_engine, new SessionCompareProjectData(_session), _dialogs, new Random(5), selection: _selection);
        _workspace = new StyleWorkspaceViewModel(_rulesEditor, _compare, _selection, _dialogs, _navigation);
        await _rulesEditor.LoadAsync();
        await SettleAsync();
        await _compare.RefreshAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _rulesEditor.Dispose();
        _engine.Dispose();
        await _store.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Constructor_HandsReliefToTheLookPanel()
    {
        Assert.True(_rulesEditor.LookOwnsNormalStrength);
    }

    [Fact]
    public void HasUnsavedChanges_EditorNotLoadedYet_IsFalse()
    {
        // At start-up the Rules editor is empty until its project loads; that must not count as unsaved (closing would ask).
        using var unloaded = new RulesViewModel(_session, _navigation, _services, _time, new StyleSelection(), new SingleServiceProvider(_runner), NullLogger<RulesViewModel>.Instance);

        Assert.False(unloaded.HasUnsavedChanges);
    }

    [Fact]
    public void HasUnsavedChanges_NothingEdited_IsFalse()
    {
        Assert.Equal((false, string.Empty), (_workspace.HasUnsavedChanges, _workspace.UnsavedText));
    }

    [Fact]
    public void HasUnsavedChanges_GroupEdited_SaysGroupChanges()
    {
        _rulesEditor.Groups[1].CapText = "2048";

        Assert.Equal((true, "● Unsaved group changes"), (_workspace.HasUnsavedChanges, _workspace.UnsavedText));
    }

    [Fact]
    public void HasUnsavedChanges_LookEdited_SaysLookChanges()
    {
        EditAllLook();

        Assert.Equal((true, "● Unsaved look changes"), (_workspace.HasUnsavedChanges, _workspace.UnsavedText));
    }

    [Fact]
    public void ApplyCommand_NothingEdited_IsDisabled()
    {
        Assert.False(_workspace.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public void Revert_GroupAndLookEdits_DiscardsBoth()
    {
        _rulesEditor.Groups[1].CapText = "2048";
        EditAllLook();

        _workspace.Revert();

        Assert.Equal((false, false, "4096"), (_workspace.HasGroupChanges, _workspace.HasLookChanges, _rulesEditor.Groups[1].CapText));
    }

    [Fact]
    public void DiscardUnsavedChanges_LeavingTheStep_DiscardsBoth()
    {
        _rulesEditor.Groups[1].CapText = "2048";
        EditAllLook();

        _workspace.DiscardUnsavedChanges();

        Assert.False(_workspace.HasUnsavedChanges);
    }

    [Fact]
    public async Task ApplyAsync_GroupAndLookEdits_SavesBoth()
    {
        _rulesEditor.Groups[1].CapText = "2048";
        EditAllLook();

        await _workspace.ApplyAsync();

        var stored = await StoredRulesAsync();
        Assert.Equal((2048, 0.2), (stored.Groups[1].Cap, stored.Look?.Brightness));
    }

    [Fact]
    public async Task ApplyAsync_GroupAndLookEdits_LeavesNothingUnsaved()
    {
        _rulesEditor.Groups[1].CapText = "2048";
        EditAllLook();

        await _workspace.ApplyAsync();
        await SettleAsync();

        Assert.False(_workspace.HasUnsavedChanges);
    }

    [Fact]
    public async Task ApplyAsync_GroupChangeCancelled_LookStaysUnsavedAndUnstored()
    {
        // Every texture would be skipped: Rules asks first, and the answer is no.
        _rulesEditor.MinSourceText = "8192";
        EditAllLook();
        _services.ConfirmAnswer = false;

        await _workspace.ApplyAsync();

        var stored = await StoredRulesAsync();
        Assert.Equal((true, true, null), (_workspace.HasGroupChanges, _workspace.HasLookChanges, stored.Look?.Brightness));
    }

    [Fact]
    public async Task ApplyAsync_GroupEdit_KeepsTheStoredRelief()
    {
        // The editor's own normal-strength field is hidden in the workspace; a stale value there must not overwrite the Look panel's relief.
        _rulesEditor.Groups[0].NormalStrengthText = "3";
        _rulesEditor.Groups[0].CapText = "1024";

        await _workspace.ApplyAsync();

        var clutter = (await StoredRulesAsync()).Groups[0];
        Assert.Equal((1024, 1.4), (clutter.Cap, clutter.ScopeLook?.NormalStrength));
    }

    [Fact]
    public async Task ApplyAsync_GroupRelief_IsSavedByTheLookPanel()
    {
        _compare.Look.Scope = LookScope.Group;
        _compare.Look.SetValue(LookControl.NormalStrength, 2.0);

        await _workspace.ApplyAsync();

        var clutter = (await StoredRulesAsync()).Groups[0];
        Assert.Equal((2.0, 2.0), (clutter.ScopeLook?.NormalStrength, clutter.NormalStrength));
    }

    [Fact]
    public void ApplyCommand_RunActive_IsLockedWithReason()
    {
        _runner.SetState(PipelineState.Running);

        _rulesEditor.Groups[1].CapText = "2048";

        Assert.Equal((false, "Apply is locked while forging."), (_workspace.ApplyCommand.CanExecute(null), _workspace.ApplyBlockedReason));
    }

    [Fact]
    public void ApplyCommand_InvalidGroup_IsDisabledWithTheProblem()
    {
        _rulesEditor.Groups[1].CapText = "big";

        Assert.Equal((false, true), (_workspace.ApplyCommand.CanExecute(null), _workspace.ApplyBlockedReason?.Contains("whole number", StringComparison.Ordinal)));
    }

    [Fact]
    public void SelectedGroup_InProject_PreviewFollows()
    {
        _rulesEditor.SelectedGroup = _rulesEditor.Groups[1];

        Assert.Equal(("Large", null), (_compare.SelectedGroup, _workspace.PreviewNote));
    }

    [Fact]
    public void SelectedGroup_NotAppliedYet_ExplainsWhyThereIsNoPreview()
    {
        _rulesEditor.AddGroupCommand.Execute(null);

        Assert.Equal(StyleWorkspaceViewModel.UnappliedGroupNote, _workspace.PreviewNote);
    }

    [Fact]
    public void UsePreviewModel_OtherModel_SetsTheGroupModelUnsaved()
    {
        _compare.SelectedModel = "other";

        _workspace.UsePreviewModelCommand.Execute(null);

        Assert.Equal(("other", StyleTab.Output, true), (_rulesEditor.Groups[0].Model, _workspace.SelectedTab, _workspace.HasGroupChanges));
    }

    [Fact]
    public void MoveGroup_Drag_ReordersAndMarksUnsaved()
    {
        _workspace.MoveGroup(1, 0);

        Assert.Equal(("Large,Clutter", true), (string.Join(",", _rulesEditor.Groups.Select(g => g.Name)), _workspace.HasGroupChanges));
    }

    [Fact]
    public void SelectedGroup_UnsavedGroupLookAnswerNo_StaysOnTheEditedGroup()
    {
        EditClutterGroupLook();
        _dialogs.Answer = false;

        _rulesEditor.SelectedGroup = _rulesEditor.Groups[1];

        Assert.Equal(("Clutter", "Clutter", true), (_rulesEditor.SelectedGroup?.Name, _compare.SelectedGroup, _workspace.HasLookChanges));
    }

    [Fact]
    public void SelectedGroup_UnsavedGroupLookAnswerYes_SwitchesTheList()
    {
        EditClutterGroupLook();
        _dialogs.Answer = true;

        _rulesEditor.SelectedGroup = _rulesEditor.Groups[1];

        Assert.Equal(("Large", "Large"), (_rulesEditor.SelectedGroup?.Name, _compare.SelectedGroup));
    }

    [Fact]
    public void SelectedGroup_UnsavedGroupLook_AsksOnce()
    {
        EditClutterGroupLook();

        _rulesEditor.SelectedGroup = _rulesEditor.Groups[1];

        Assert.Single(_dialogs.Questions);
    }

    [Fact]
    public void SelectedGroup_OnlyAllLookEdited_DoesNotAsk()
    {
        // The All layer survives a group switch: nothing is lost, so nothing is asked.
        EditAllLook();

        _rulesEditor.SelectedGroup = _rulesEditor.Groups[1];

        Assert.Equal((0, "Large"), (_dialogs.Questions.Count, _compare.SelectedGroup));
    }

    [Fact]
    public void SearchResult_OtherGroupUnsavedGroupLookAnswerNo_KeepsGroupAndEdits()
    {
        EditClutterGroupLook();
        _dialogs.Answer = false;
        var result = new CompareSampleViewModel(Job(@"textures\landscape\rock01.dds", "Large"));

        _compare.SelectedSearchResult = result;

        Assert.Equal(
            (1, "Clutter", "Clutter", true, false, true),
            (_dialogs.Questions.Count, _rulesEditor.SelectedGroup?.Name, _compare.SelectedGroup, _workspace.HasLookChanges, ReferenceEquals(result, _compare.SelectedSample),
             _compare.SelectedSearchResult is null));
    }

    [Fact]
    public void SearchResult_OtherGroupUnsavedGroupLookAnswerYes_SwitchesAndShowsTheResult()
    {
        EditClutterGroupLook();
        _dialogs.Answer = true;
        var result = new CompareSampleViewModel(Job(@"textures\landscape\rock01.dds", "Large"));

        _compare.SelectedSearchResult = result;

        Assert.Equal(
            (1, "Large", "Large", true),
            (_dialogs.Questions.Count, _rulesEditor.SelectedGroup?.Name, _compare.SelectedGroup, ReferenceEquals(result, _compare.SelectedSample)));
    }

    [Fact]
    public void SearchResult_OtherGroupNothingUnsaved_SwitchesWithoutAsking()
    {
        var result = new CompareSampleViewModel(Job(@"textures\landscape\rock01.dds", "Large"));

        _compare.SelectedSearchResult = result;

        Assert.Equal(
            (0, "Large", "Large", true),
            (_dialogs.Questions.Count, _rulesEditor.SelectedGroup?.Name, _compare.SelectedGroup, ReferenceEquals(result, _compare.SelectedSample)));
    }

    [Fact]
    public void ApplyFix_RunActive_OffersForge()
    {
        _runner.SetState(PipelineState.Running);
        _rulesEditor.Groups[1].CapText = "2048";

        Assert.Equal((ApplyBlockedFix.OpenForge, "Go to Forge"), (_workspace.ApplyFix, _workspace.ApplyFixLabel));
    }

    [Fact]
    public void FixApplyBlocked_InvalidGroup_SelectsTheGroupWithTheProblem()
    {
        _rulesEditor.Groups[1].CapText = "big";
        _workspace.SelectedTab = StyleTab.Look;

        _workspace.FixApplyBlockedCommand.Execute(null);

        Assert.Equal(("Large", StyleTab.Matching), (_rulesEditor.SelectedGroup?.Name, _workspace.SelectedTab));
    }

    [Fact]
    public void FixApplyBlocked_RunActive_OpensForge()
    {
        _runner.SetState(PipelineState.Running);
        _rulesEditor.Groups[1].CapText = "2048";

        _workspace.FixApplyBlockedCommand.Execute(null);

        Assert.Equal(AppPage.Forge, _navigation.Current);
    }

    [Fact]
    public void TryInvoke_ApplyNothingEdited_IsNotHandled()
    {
        Assert.False(_workspace.TryInvoke(PageShortcut.Apply));
    }

    [Fact]
    public async Task TryInvoke_ApplyGroupEdited_SavesTheGroups()
    {
        _rulesEditor.Groups[1].CapText = "2048";

        var handled = _workspace.TryInvoke(PageShortcut.Apply);
        await WaitUntilAsync(() => !_workspace.IsApplying);

        Assert.Equal((true, 2048), (handled, (await StoredRulesAsync()).Groups[1].Cap));
    }

    [Fact]
    public async Task ApplyAsync_GroupsAppliedLooksFailed_PreviewUsesTheAppliedModel()
    {
        // A texture look with no texture picked cannot be saved; the group change (a new model) still is, and the preview must follow it.
        _rulesEditor.Groups[0].Model = "other";
        _compare.Look.Scope = LookScope.Texture;
        _compare.Look.SetValue(LookControl.Brightness, 0.2);

        await _workspace.ApplyAsync();

        Assert.Equal(("other", true), (_compare.GroupModel, _workspace.HasLookChanges));
    }

    [Fact]
    public void PreviewMode_Mesh_ActivatesThe3DView()
    {
        var mesh = new MeshPreviewViewModel(new FakeProjectMeshes());
        var workspace = new StyleWorkspaceViewModel(_rulesEditor, _compare, _selection, _dialogs, _navigation, mesh: mesh);

        workspace.ShowMeshModeCommand.Execute(null);

        Assert.Equal((true, true), (workspace.IsMeshMode, mesh.IsActive));
    }

    [Fact]
    public void PreviewMode_BackToTexture_Deactivates3D()
    {
        var mesh = new MeshPreviewViewModel(new FakeProjectMeshes());
        var workspace = new StyleWorkspaceViewModel(_rulesEditor, _compare, _selection, _dialogs, _navigation, mesh: mesh);
        workspace.ShowMeshModeCommand.Execute(null);

        workspace.ShowTextureModeCommand.Execute(null);

        Assert.Equal((true, false), (workspace.IsTextureMode, mesh.IsActive));
    }

    [Fact]
    public void PreviewMode_No3DView_StaysOnTexture()
    {
        _workspace.ShowMeshModeCommand.Execute(null);

        Assert.True(_workspace.IsTextureMode);
    }

    [Fact]
    public void ShowJob_TexturePicked_IsTheTextureWhoseMeshesAreListed()
    {
        var mesh = new MeshPreviewViewModel(new FakeProjectMeshes());
        _ = new StyleWorkspaceViewModel(_rulesEditor, _compare, _selection, _dialogs, _navigation, mesh: mesh);

        _compare.ShowJob(Job(@"textures\clutter\bucket01.dds", "Clutter"));

        Assert.Equal(@"textures\clutter\bucket01.dds", mesh.TexturePath);
    }

    [Fact]
    public void ShowTextureRequested_FromThe3DNotice_SwitchesTo2D()
    {
        var mesh = new MeshPreviewViewModel(new FakeProjectMeshes());
        var workspace = new StyleWorkspaceViewModel(_rulesEditor, _compare, _selection, _dialogs, _navigation, mesh: mesh);
        workspace.ShowMeshModeCommand.Execute(null);

        mesh.ShowTextureRequested!();

        Assert.True(workspace.IsTextureMode);
    }

    [Fact]
    public async Task SelectedSearchResult_Mesh_SwitchesTo3DAndShowsIt()
    {
        var meshes = new FakeProjectMeshes();
        meshes.Meshes[@"meshes\clutter\barrel01.nif"] = FakeProjectMeshes.Mesh(@"meshes\clutter\barrel01.nif", @"textures\clutter\barrel01.dds");
        var mesh = new MeshPreviewViewModel(meshes);
        var workspace = new StyleWorkspaceViewModel(_rulesEditor, _compare, _selection, _dialogs, _navigation, mesh: mesh);
        workspace.SearchText = "barrel";
        await workspace.SearchCommand.ExecuteAsync(null);

        workspace.SelectedSearchResult = workspace.SearchResults.Single(r => r.IsMesh);
        await mesh.SettleAsync();

        Assert.Equal((true, @"meshes\clutter\barrel01.nif"), (workspace.IsMeshMode, mesh.Mesh?.SourcePath));
    }

    private static JobRecord Job(string path, string group) =>
        new(0, path, "a.bsa", 512, 512, "BC1_UNORM", "Diffuse", group, 2048, "fake", JobState.Queued, 0, null, null, null);

    private void EditClutterGroupLook()
    {
        _compare.Look.Scope = LookScope.Group;
        _compare.Look.SetValue(LookControl.Brightness, 0.3);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, Ct);
        }
    }

    private void EditAllLook()
    {
        _compare.Look.Scope = LookScope.All;
        _compare.Look.SetValue(LookControl.Brightness, 0.2);
    }

    private async Task<ForgeRules> StoredRulesAsync() =>
        ForgeRules.FromJson((await _store.GetProjectValueAsync(RulesApplier.RulesProjectKey, Ct))!);

    private async Task SettleAsync()
    {
        _time.Advance(RulesViewModel.RecomputeDelay);
        await _rulesEditor.PendingRecompute;
    }
}
