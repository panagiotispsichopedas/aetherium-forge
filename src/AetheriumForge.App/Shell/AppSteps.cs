using AetheriumForge.App.Services;

namespace AetheriumForge.App.Shell;

/// <summary>
/// The rail's workflow steps (IMPLEMENTATION_GUIDE §14 "Structure"), in display order, plus the Models &amp; GPU tool.
/// </summary>
public enum AppStep
{
    /// <summary>1 · Project: game detection, project folder, scan and rescan (the Scan page).</summary>
    Project,

    /// <summary>2 · Style: Rules and Compare (tabs until the phase B workspace).</summary>
    Style,

    /// <summary>3 · Forge: Run and Queue (tabs until the phase B workspace).</summary>
    Forge,

    /// <summary>4 · Package (M6).</summary>
    Package,

    /// <summary>The Models &amp; GPU tool (not numbered).</summary>
    ModelsGpu,
}

/// <summary>Maps pages to steps and back.</summary>
public static class AppSteps
{
    /// <summary>Gets the numbered workflow steps, in order (Ctrl+1 to Ctrl+4).</summary>
    public static IReadOnlyList<AppStep> Workflow { get; } = [AppStep.Project, AppStep.Style, AppStep.Forge, AppStep.Package];

    /// <summary>Gets the step that hosts a page.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The step.</returns>
    public static AppStep StepOf(AppPage page) => page switch
    {
        AppPage.Scan => AppStep.Project,
        AppPage.Rules or AppPage.Compare => AppStep.Style,
        AppPage.Run or AppPage.Queue => AppStep.Forge,
        AppPage.Package => AppStep.Package,
        AppPage.Models => AppStep.ModelsGpu,
        _ => throw new ArgumentOutOfRangeException(nameof(page), page, "Unknown page."),
    };

    /// <summary>Gets a step's pages, in tab order; the first is shown when the step is opened for the first time.</summary>
    /// <param name="step">The step.</param>
    /// <returns>The pages.</returns>
    public static IReadOnlyList<AppPage> PagesOf(AppStep step) => step switch
    {
        AppStep.Project => [AppPage.Scan],
        AppStep.Style => [AppPage.Rules, AppPage.Compare],
        AppStep.Forge => [AppPage.Run, AppPage.Queue],
        AppStep.Package => [AppPage.Package],
        AppStep.ModelsGpu => [AppPage.Models],
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step."),
    };

    /// <summary>Gets a step's title.</summary>
    /// <param name="step">The step.</param>
    /// <returns>The title.</returns>
    public static string TitleOf(AppStep step) => step switch
    {
        AppStep.Project => "Project",
        AppStep.Style => "Style",
        AppStep.Forge => "Forge",
        AppStep.Package => "Package",
        AppStep.ModelsGpu => "Models & GPU",
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step."),
    };

    /// <summary>Gets the 1-based number of a workflow step, or <see langword="null"/> for the tool.</summary>
    /// <param name="step">The step.</param>
    /// <returns>The number.</returns>
    public static int? NumberOf(AppStep step) => step == AppStep.ModelsGpu ? null : (int)step + 1;

    /// <summary>Gets a page's tab title.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The title.</returns>
    public static string TabTitleOf(AppPage page) => page switch
    {
        AppPage.Scan => "Project",
        AppPage.Rules => "Rules",
        AppPage.Compare => "Compare",
        AppPage.Run => "Run",
        AppPage.Queue => "Queue",
        AppPage.Package => "Package",
        AppPage.Models => "Models & GPU",
        _ => throw new ArgumentOutOfRangeException(nameof(page), page, "Unknown page."),
    };
}
