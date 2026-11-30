using AetheriumForge.App.Shell;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class StepStatusRulesTests
{
    private static readonly ShellSnapshot Open = new(true, Queued: 10, Done: 5, Failed: 0, PipelineState.Idle, null, StyleUnsaved: false);

    [Theory]
    [InlineData(AppStep.Project)]
    [InlineData(AppStep.Style)]
    [InlineData(AppStep.Forge)]
    [InlineData(AppStep.Package)]
    public void Compute_NoProject_NotStarted(AppStep step)
    {
        Assert.Equal(StepStatus.NotStarted, StepStatusRules.Compute(step, ShellSnapshot.Empty).Status);
    }

    [Fact]
    public void Compute_ProjectOpen_ProjectDone()
    {
        Assert.Equal(StepStatus.Done, StepStatusRules.Compute(AppStep.Project, Open).Status);
    }

    [Fact]
    public void Compute_Forging_ProjectLocked()
    {
        Assert.Equal(StepStatus.Locked, StepStatusRules.Compute(AppStep.Project, Open with { RunState = PipelineState.Running }).Status);
    }

    [Fact]
    public void Compute_Forging_StyleLocked()
    {
        Assert.Equal(StepStatus.Locked, StepStatusRules.Compute(AppStep.Style, Open with { RunState = PipelineState.Paused }).Status);
    }

    [Fact]
    public void Compute_StyleUnsaved_Attention()
    {
        Assert.Equal(new StepState(StepStatus.Attention, "Unsaved changes"), StepStatusRules.Compute(AppStep.Style, Open with { StyleUnsaved = true }));
    }

    [Fact]
    public void Compute_Running_ForgeActiveWithPercent()
    {
        var state = StepStatusRules.Compute(AppStep.Forge, Open with { RunState = PipelineState.Running, RunPercent = 42.4 });

        Assert.Equal((StepStatus.Active, "Forging 42%"), (state.Status, state.Text));
    }

    [Fact]
    public void Compute_QueuedIdle_ForgeReady()
    {
        Assert.Equal(StepStatus.Ready, StepStatusRules.Compute(AppStep.Forge, Open).Status);
    }

    [Fact]
    public void Compute_OnlyFailedLeft_ForgeAttention()
    {
        Assert.Equal(StepStatus.Attention, StepStatusRules.Compute(AppStep.Forge, Open with { Queued = 0, Failed = 3 }).Status);
    }

    [Fact]
    public void Compute_AllDone_ForgeDone()
    {
        Assert.Equal(StepStatus.Done, StepStatusRules.Compute(AppStep.Forge, Open with { Queued = 0 }).Status);
    }

    [Fact]
    public void Compute_NothingDone_PackageNotStarted()
    {
        Assert.Equal(StepStatus.NotStarted, StepStatusRules.Compute(AppStep.Package, Open with { Done = 0 }).Status);
    }

    [Fact]
    public void Compute_SomethingDone_PackageReady()
    {
        Assert.Equal(StepStatus.Ready, StepStatusRules.Compute(AppStep.Package, Open).Status);
    }

    [Fact]
    public void Compute_PackageBuilt_PackageDone()
    {
        Assert.Equal(new StepState(StepStatus.Done, "Package built"), StepStatusRules.Compute(AppStep.Package, Open with { PackageBuilt = true }));
    }

    [Fact]
    public void Compute_PackageBuilding_PackageActive()
    {
        Assert.Equal(StepStatus.Active, StepStatusRules.Compute(AppStep.Package, Open with { PackageBuilding = true, PackageBuilt = true }).Status);
    }

    [Fact]
    public void Compute_Forging_PackageLocked()
    {
        Assert.Equal(StepStatus.Locked, StepStatusRules.Compute(AppStep.Package, Open with { RunState = PipelineState.Running, PackageBuilt = true }).Status);
    }

    [Fact]
    public void Compute_BuiltButNothingDone_PackageNotStarted()
    {
        Assert.Equal(StepStatus.NotStarted, StepStatusRules.Compute(AppStep.Package, Open with { Done = 0, PackageBuilt = true }).Status);
    }

    [Fact]
    public void GlyphOf_EveryStatus_IsDistinct()
    {
        var glyphs = Enum.GetValues<StepStatus>().Select(StepStatusRules.GlyphOf).ToList();

        Assert.Equal(glyphs.Count, glyphs.Distinct().Count());
    }

    [Fact]
    public void StepOf_EveryPage_ItsWorkspaceIsInItsStepsPages()
    {
        // Rules, Compare, Run and Queue are hosted by their step's workspace page.
        Assert.All(Enum.GetValues<AetheriumForge.App.Services.AppPage>(), page => Assert.Contains(AppSteps.WorkspaceOf(page), AppSteps.PagesOf(AppSteps.StepOf(page))));
    }
}
