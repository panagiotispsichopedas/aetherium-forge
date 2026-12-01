using AetheriumForge.App.Pages.Forge;
using AetheriumForge.App.Pages.Models;
using AetheriumForge.App.Pages.Rules;
using AetheriumForge.App.Pages.Run;
using AetheriumForge.App.Pages.Scan;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Compare;

namespace AetheriumForge.Core.Tests.App;

/// <summary>Tests for the 2026-12-01 walkthrough fixes that live in small pure helpers of the pages.</summary>
public sealed class WalkthroughFixesTests
{
    [Fact]
    public void DescribeLowVram_ForgeRunActive_SaysNothing()
    {
        // Act: the page's run notice covers a run; the GPU memory is the run's own.
        var warning = ModelsViewModel.DescribeLowVram(0, 8UL << 30, isRunActive: true, []);

        // Assert
        Assert.Null(warning);
    }

    [Fact]
    public void DescribeLowVram_OwnPreviewHoldsMemory_NamesThePreviewNotOtherProcesses()
    {
        // Act
        var warning = ModelsViewModel.DescribeLowVram(0, 8UL << 30, isRunActive: false, ["Style preview"]);

        // Assert
        Assert.Equal((true, false), (warning!.Contains("Style preview", StringComparison.Ordinal), warning.Contains("other programs", StringComparison.Ordinal)));
    }

    [Fact]
    public void DescribeLowVram_NothingOfOurs_BlamesOtherPrograms()
    {
        // Act
        var warning = ModelsViewModel.DescribeLowVram(1UL << 30, 8UL << 30, isRunActive: false, []);

        // Assert
        Assert.Contains("other programs", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 0, StageLaneViewModel.IdleText)]
    [InlineData(8, 1, StageLaneViewModel.WaitingText)]
    [InlineData(8, 0, StageLaneViewModel.WaitingWorkerText)]
    public void DescribeIdle_QueuedWorkAndNextStage_SaysWhyTheStageWaits(int queued, int nextInFlight, string expected)
    {
        // Arrange
        var stage = new StageActivity(PipelineStage.Decode, null, 0, queued, 0, 0);
        var next = new StageActivity(PipelineStage.Upscale, "x.dds", nextInFlight, 0, 0, 0);

        // Act
        var text = StageLaneViewModel.DescribeIdle(stage, next);

        // Assert
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData(PipelineState.Running, 0, 1, 1)]
    [InlineData(PipelineState.Idle, 0, 1, 0)]
    [InlineData(PipelineState.Running, 3, 1, 3)]
    public void TabCount_InProgressDuringARun_CountsTheJobsInFlight(PipelineState state, int stored, int inFlight, int expected)
    {
        // Act
        var count = ForgeWorkspaceViewModel.TabCount(ForgeTab.InProgress, stored, state, inFlight);

        // Assert
        Assert.Equal(expected, count);
    }

    [Fact]
    public void TabCount_OtherTabs_UseTheStoredCount()
    {
        // Act
        var count = ForgeWorkspaceViewModel.TabCount(ForgeTab.Queued, 7, PipelineState.Running, 2);

        // Assert
        Assert.Equal(7, count);
    }

    [Fact]
    public void FormatScanResult_NoModChanges_IsOneShortSentence()
    {
        // Act
        var text = ScanViewModel.FormatScanResult(5402, 4178, 0);

        // Assert
        Assert.Equal((true, false), (text.StartsWith("Scan complete:", StringComparison.Ordinal), text.Contains("Imported", StringComparison.Ordinal)));
    }

    [Fact]
    public void FormatScanResult_TexturesNowProvidedByAMod_MentionsThem()
    {
        // Act
        var text = ScanViewModel.FormatScanResult(5402, 4178, 3);

        // Assert
        Assert.Contains("now provided by a mod", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DisplayFormat_Eta_UsesTheSharedFormatter()
    {
        // Act
        var text = DisplayFormat.Eta(TimeSpan.FromHours(34.8));

        // Assert
        Assert.Equal(EtaFormatter.Format(TimeSpan.FromHours(34.8)), text);
    }

    [Fact]
    public void SkipReasonOption_Toggled_ReportsAnEdit()
    {
        // Arrange
        var edits = 0;
        var option = new SkipReasonOption(SkipReason.TooSmall, () => edits++);

        // Act
        option.IsIncluded = true;

        // Assert
        Assert.Equal((1, "included"), (edits, option.CountText));
    }

    [Fact]
    public void SkipReasonOption_Loaded_DoesNotReportAnEdit()
    {
        // Arrange
        var edits = 0;
        var option = new SkipReasonOption(SkipReason.TooSmall, () => edits++);

        // Act
        option.Load(true);

        // Assert
        Assert.Equal(0, edits);
    }

    [Fact]
    public void SkipReasonOption_Cubemap_IsNotSupported()
    {
        // Act
        var option = new SkipReasonOption(SkipReason.Cubemap, () => { });

        // Assert
        Assert.False(option.IsSupported);
    }

    [Fact]
    public void CountScanSkips_CubemapRows_CountsOnlyThem()
    {
        // Arrange
        var rows = new[]
        {
            LitShadingTests.Job(1, @"textures\sky\cube.dds") with { State = JobState.Skipped, Error = "Cubemap" },
            LitShadingTests.Job(2, @"textures\small.dds") with { State = JobState.Skipped, Error = "TooSmall" },
            LitShadingTests.Job(3, @"textures\a.dds"),
        };

        // Act
        var count = RulesViewModel.CountScanSkips(rows, SkipReason.Cubemap);

        // Assert
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task GroupTextureList_Expanded_ShowsTheFirstPage()
    {
        // Arrange
        var list = new GroupTextureList(_ => Task.FromResult(Pairs(250)), _ => { });

        // Act
        list.IsExpanded = true;
        await list.LoadAsync();

        // Assert
        Assert.Equal((GroupTextureList.PageSize, true), (list.Items.Count, list.HasMore));
    }

    [Fact]
    public async Task GroupTextureList_LoadMore_AddsTheNextPage()
    {
        // Arrange
        var list = new GroupTextureList(_ => Task.FromResult(Pairs(250)), _ => { });
        await list.LoadAsync();

        // Act
        list.LoadMore();
        list.LoadMore();

        // Assert
        Assert.Equal((250, false), (list.Items.Count, list.HasMore));
    }

    [Fact]
    public async Task GroupTextureList_PickATexture_PreviewsIt()
    {
        // Arrange
        GroupTextureItem? previewed = null;
        var list = new GroupTextureList(_ => Task.FromResult(Pairs(3)), item => previewed = item);
        await list.LoadAsync();

        // Act
        list.SelectedItem = list.Items[1];

        // Assert
        Assert.Same(list.Items[1], previewed);
    }

    private static IReadOnlyList<(JobRecord Primary, JobRecord? Normal)> Pairs(int count) =>
        [.. Enumerable.Range(1, count).Select(i => (LitShadingTests.Job(i, $@"textures\t{i}.dds"), (JobRecord?)null))];
}
