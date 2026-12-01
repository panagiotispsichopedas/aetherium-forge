using AetheriumForge.App.Pages.Style;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Meshes;

namespace AetheriumForge.Core.Tests.App.Style;

/// <summary>The Style page's 3D view model over a fake mesh index and a fake upscaler (no GL).</summary>
public sealed class MeshPreviewViewModelTests
{
    private const string Barrel = @"textures\clutter\barrel01.dds";
    private const string BarrelNormal = @"textures\clutter\barrel01_n.dds";
    private const string VanillaMesh = @"meshes\clutter\barrel01.nif";
    private const string ModMesh = @"meshes\mymod\barrel01.nif";
    private const string LegacyMesh = @"meshes\oldmod\barrel01.nif";

    private readonly FakeProjectMeshes _meshes = new();
    private readonly FakeMeshTextureUpscaler _upscaler = new();
    private readonly MeshPreviewViewModel _viewModel;

    public MeshPreviewViewModelTests()
    {
        _meshes.Usages[Barrel] =
        [
            new MeshUsage(VanillaMesh, "Skyrim - Meshes0.bsa", true, TextureSlot.Diffuse),
            new MeshUsage(ModMesh, "MyMod.bsa", false, TextureSlot.Diffuse),
            new MeshUsage(LegacyMesh, "OldMod.bsa", false, TextureSlot.Diffuse),
        ];
        _meshes.Meshes[VanillaMesh] = FakeProjectMeshes.Mesh(VanillaMesh, Barrel, BarrelNormal);
        _meshes.Meshes[ModMesh] = FakeProjectMeshes.Mesh(ModMesh, Barrel);
        _meshes.Jobs.Add(FakeProjectMeshes.Job(Barrel));
        _meshes.Jobs.Add(FakeProjectMeshes.Job(BarrelNormal));
        _viewModel = new MeshPreviewViewModel(_meshes, _upscaler);
    }

    [Fact]
    public async Task TexturePath_Inactive_LoadsNothing()
    {
        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        Assert.Empty(_meshes.Loaded);
    }

    [Fact]
    public async Task IsActive_TexturePickedBefore_LoadsItsMeshes()
    {
        _viewModel.TexturePath = Barrel;

        _viewModel.IsActive = true;
        await _viewModel.SettleAsync();

        Assert.Equal(VanillaMesh, _viewModel.Mesh?.SourcePath);
    }

    [Fact]
    public async Task TexturePath_Active_ListsEveryMeshVanillaFirst()
    {
        _viewModel.IsActive = true;

        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        Assert.Equal([VanillaMesh, ModMesh, LegacyMesh], _viewModel.Meshes.Select(m => m.MeshPath));
    }

    [Fact]
    public async Task TexturePath_Active_SelectsTheFirstMesh()
    {
        _viewModel.IsActive = true;

        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        Assert.Equal(VanillaMesh, _viewModel.SelectedMesh?.MeshPath);
    }

    [Fact]
    public async Task SelectedMesh_PickAnother_ShowsIt()
    {
        await ShowBarrelAsync();

        _viewModel.SelectedMesh = _viewModel.Meshes[1];
        await _viewModel.SettleAsync();

        Assert.Equal(ModMesh, _viewModel.Mesh?.SourcePath);
    }

    [Fact]
    public async Task SelectedMesh_Unreadable_ShowsTheReasonAndOffersTheNextMesh()
    {
        _meshes.Unreadable[VanillaMesh] = "Skyrim LE mesh (BS version 83).";
        _viewModel.IsActive = true;

        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        Assert.Equal((true, MeshNoticeAction.NextMesh, (object?)null), (_viewModel.Notice!.Contains("Skyrim LE mesh", StringComparison.Ordinal), _viewModel.NoticeAction, (object?)_viewModel.Mesh));
    }

    [Fact]
    public async Task RunNoticeAction_NextMesh_ShowsTheNextMesh()
    {
        _meshes.Unreadable[VanillaMesh] = "Skyrim LE mesh.";
        _viewModel.IsActive = true;
        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        _viewModel.RunNoticeAction();
        await _viewModel.SettleAsync();

        Assert.Equal(ModMesh, _viewModel.Mesh?.SourcePath);
    }

    [Fact]
    public async Task TexturePath_NoMeshUsesIt_OffersTheTextureView()
    {
        var shown2D = false;
        _viewModel.ShowTextureRequested = () => shown2D = true;
        _viewModel.IsActive = true;
        _viewModel.TexturePath = @"textures\sky\clouds01.dds";
        await _viewModel.SettleAsync();

        _viewModel.RunNoticeAction();

        Assert.Equal((MeshNoticeAction.ShowTexture, true), (_viewModel.NoticeAction, shown2D));
    }

    [Fact]
    public async Task TexturePath_NoIndex_OffersToBuildIt()
    {
        _meshes.State = MeshIndexState.Missing;
        _viewModel.IsActive = true;

        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        Assert.Equal(MeshNoticeAction.BuildIndex, _viewModel.NoticeAction);
    }

    [Fact]
    public async Task RunNoticeAction_BuildIndex_StartsTheBuild()
    {
        _meshes.State = MeshIndexState.Missing;
        _viewModel.IsActive = true;
        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        _viewModel.RunNoticeAction();

        Assert.Equal(1, _meshes.BuildStarts);
    }

    [Fact]
    public async Task IndexBecomesReady_WaitingForIt_ListsTheMeshes()
    {
        _meshes.State = MeshIndexState.Missing;
        _viewModel.IsActive = true;
        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();

        _meshes.State = MeshIndexState.Ready;
        await _viewModel.SettleAsync();

        Assert.Equal(VanillaMesh, _viewModel.Mesh?.SourcePath);
    }

    [Fact]
    public async Task After_FinishedOutputExists_IsTheFinishedUpscale()
    {
        _meshes.Finished.Add(Barrel);
        _meshes.Finished.Add(BarrelNormal);

        await ShowBarrelAsync();

        Assert.Equal((MeshAfterState.Finished, false), (_viewModel.AfterState, _viewModel.HasNotice));
    }

    [Fact]
    public async Task After_NothingUpscaled_OffersTheUpscale()
    {
        await ShowBarrelAsync();

        Assert.Equal((MeshAfterState.NotUpscaled, MeshNoticeAction.Upscale), (_viewModel.AfterState, _viewModel.NoticeAction));
    }

    [Fact]
    public async Task After_NothingUpscaled_NoticeSaysSo()
    {
        await ShowBarrelAsync();

        Assert.StartsWith(MeshPreviewViewModel.NotUpscaledNotice, _viewModel.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upscale_NothingFinished_UpscalesTheMeshTexturesAsAPreview()
    {
        await ShowBarrelAsync();

        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        Assert.Equal((MeshAfterState.Preview, 2), (_viewModel.AfterState, _viewModel.Previews.Count));
    }

    [Fact]
    public async Task Upscale_DiffuseFinished_UpscalesOnlyTheRest()
    {
        _meshes.Finished.Add(Barrel);
        await ShowBarrelAsync();

        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        Assert.Equal([BarrelNormal], _upscaler.Upscaled);
    }

    [Fact]
    public async Task Upscale_Done_ReleasesTheGpuSessions()
    {
        await ShowBarrelAsync();

        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        Assert.Equal(1, _upscaler.Releases);
    }

    [Fact]
    public async Task Upscale_RunActive_CannotStart()
    {
        await ShowBarrelAsync();

        _viewModel.IsRunActive = true;

        Assert.False(_viewModel.UpscaleCommand.CanExecute(null));
    }

    [Fact]
    public async Task Upscale_GpuLockedElsewhere_CannotStart()
    {
        _upscaler.IsAvailable = false;

        await ShowBarrelAsync();

        Assert.False(_viewModel.UpscaleCommand.CanExecute(null));
    }

    [Fact]
    public async Task Upscale_GpuBusy_ShowsWhyAndKeepsNoPreview()
    {
        _upscaler.Busy = "Another app is using the GPU.";
        await ShowBarrelAsync();

        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        Assert.Equal(("Another app is using the GPU.", 0), (_viewModel.Notice, _viewModel.Previews.Count));
    }

    [Fact]
    public async Task Upscale_Cancelled_StopsReleasesAndIsIdle()
    {
        await ShowBarrelAsync();
        _upscaler.Gate = new TaskCompletionSource();

        var running = _viewModel.UpscaleCommand.ExecuteAsync(null);
        _viewModel.UpscaleCancelCommand.Execute(null);
        await running;

        Assert.Equal((0, 1, false, (string?)null), (_viewModel.Previews.Count, _upscaler.Releases, _viewModel.UpscaleCommand.IsRunning, _viewModel.UpscaleText));
    }

    [Fact]
    public async Task Upscale_TexturesNotInRules_SaysThereIsNothingToUpscale()
    {
        _meshes.Jobs.Clear();
        await ShowBarrelAsync();

        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        Assert.Equal((0, MeshNoticeAction.None), (_upscaler.Upscaled.Count, _viewModel.NoticeAction));
    }

    [Fact]
    public async Task InvalidatePreviews_AfterUpscale_DropsThem()
    {
        await ShowBarrelAsync();
        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        _viewModel.InvalidatePreviews();
        await _viewModel.SettleAsync();

        Assert.Equal((0, MeshAfterState.NotUpscaled), (_viewModel.Previews.Count, _viewModel.AfterState));
    }

    [Fact]
    public async Task ShowMeshAsync_SearchResult_ShowsThatMeshWithoutATexture()
    {
        _viewModel.IsActive = true;

        await _viewModel.ShowMeshAsync(new MeshEntry(ModMesh, "MyMod.bsa", false, false));

        Assert.Equal((ModMesh, (string?)null), (_viewModel.Mesh?.SourcePath, _viewModel.TexturePath));
    }

    [Fact]
    public async Task ProjectChanged_DropsThePreviews()
    {
        await ShowBarrelAsync();
        await _viewModel.UpscaleCommand.ExecuteAsync(null);

        _meshes.State = MeshIndexState.Unknown;

        Assert.Empty(_viewModel.Previews);
    }

    [Fact]
    public void Summarize_SomeFinishedSomeNot_IsPartial()
    {
        var origin = new TextureOrigin("a.bsa", true);
        PreviewTexturePlan[] plans = [new(TextureSlot.Diffuse, Barrel, origin, @"C:\out\x.dds"), new(TextureSlot.Normal, BarrelNormal, origin, null)];

        Assert.Equal(MeshAfterState.Partial, MeshPreviewViewModel.Summarize(plans));
    }

    [Fact]
    public void Summarize_FinishedAndPreview_IsPreview()
    {
        var origin = new TextureOrigin("a.bsa", true);
        PreviewTexturePlan[] plans = [new(TextureSlot.Diffuse, Barrel, origin, @"C:\out\x.dds"), new(TextureSlot.Normal, BarrelNormal, origin, null, HasPreview: true)];

        Assert.Equal(MeshAfterState.Preview, MeshPreviewViewModel.Summarize(plans));
    }

    private async Task ShowBarrelAsync()
    {
        _viewModel.IsActive = true;
        _viewModel.TexturePath = Barrel;
        await _viewModel.SettleAsync();
    }
}
