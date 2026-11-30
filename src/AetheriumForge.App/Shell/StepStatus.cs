using System.Globalization;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.App.Shell;

/// <summary>The status a rail step shows (glyph and text, never colour alone).</summary>
public enum StepStatus
{
    /// <summary>Not reachable yet (for example no project).</summary>
    NotStarted,

    /// <summary>Ready to work on.</summary>
    Ready,

    /// <summary>Needs the user (unsaved changes, failed textures).</summary>
    Attention,

    /// <summary>Working now (a forge run).</summary>
    Active,

    /// <summary>Finished.</summary>
    Done,

    /// <summary>Locked while forging.</summary>
    Locked,
}

/// <summary>What the rail needs to know to compute every step's status.</summary>
/// <param name="HasProject">Whether a project is open.</param>
/// <param name="Queued">Queued textures.</param>
/// <param name="Done">Finished textures.</param>
/// <param name="Failed">Failed textures.</param>
/// <param name="RunState">The pipeline state.</param>
/// <param name="RunPercent">The run's progress, 0 to 100, or <see langword="null"/> before the first snapshot.</param>
/// <param name="StyleUnsaved">Whether Rules or Compare has unsaved changes.</param>
/// <param name="PackageBuilding">Whether a package build is running.</param>
/// <param name="PackageBuilt">Whether the package zip exists and is newer than the last finished texture.</param>
public sealed record ShellSnapshot(bool HasProject, int Queued, int Done, int Failed, PipelineState RunState, double? RunPercent, bool StyleUnsaved, bool PackageBuilding = false, bool PackageBuilt = false)
{
    /// <summary>Gets the snapshot of an app with no project and no run.</summary>
    public static ShellSnapshot Empty { get; } = new(false, 0, 0, 0, PipelineState.Idle, null, false);

    /// <summary>Gets a value indicating whether a run is active (running, paused or stopping).</summary>
    public bool IsForging => RunState != PipelineState.Idle;
}

/// <summary>A step's computed status.</summary>
/// <param name="Status">The status.</param>
/// <param name="Text">The short status line under the step title.</param>
public sealed record StepState(StepStatus Status, string Text)
{
    /// <summary>Gets the glyph of the status.</summary>
    public string Glyph => StepStatusRules.GlyphOf(Status);
}

/// <summary>Computes each rail step's status from a <see cref="ShellSnapshot"/>.</summary>
public static class StepStatusRules
{
    /// <summary>The reason shown wherever an action is locked by a run.</summary>
    public const string ForgingLockReason = "A forge run is active. Scan, Rescan, Open project and Apply are locked until it stops or finishes.";

    /// <summary>Computes a step's status.</summary>
    /// <param name="step">The step.</param>
    /// <param name="snapshot">The app state.</param>
    /// <returns>The status.</returns>
    public static StepState Compute(AppStep step, ShellSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return step switch
        {
            AppStep.Project => Project(snapshot),
            AppStep.Style => Style(snapshot),
            AppStep.Forge => Forge(snapshot),
            AppStep.Package => Package(snapshot),
            AppStep.ModelsGpu => new StepState(StepStatus.Ready, "Downloads and calibration"),
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step."),
        };
    }

    /// <summary>Gets the glyph of a status.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The glyph.</returns>
    public static string GlyphOf(StepStatus status) => status switch
    {
        StepStatus.Ready => "◉",
        StepStatus.Attention => "⚠",
        StepStatus.Active => "▶",
        StepStatus.Done => "✓",
        StepStatus.Locked => "⊘",
        _ => "○",
    };

    private static StepState Project(ShellSnapshot s)
    {
        if (!s.HasProject)
        {
            return new StepState(StepStatus.NotStarted, "No project yet");
        }

        return s.IsForging
            ? new StepState(StepStatus.Locked, "Locked while forging")
            : new StepState(StepStatus.Done, $"{Format(s.Queued + s.Done + s.Failed)} textures");
    }

    private static StepState Style(ShellSnapshot s)
    {
        if (!s.HasProject)
        {
            return new StepState(StepStatus.NotStarted, "Scan a project first");
        }

        if (s.StyleUnsaved)
        {
            return new StepState(StepStatus.Attention, "Unsaved changes");
        }

        return s.IsForging ? new StepState(StepStatus.Locked, "Locked while forging") : new StepState(StepStatus.Ready, "Groups and looks");
    }

    private static StepState Forge(ShellSnapshot s)
    {
        if (!s.HasProject)
        {
            return new StepState(StepStatus.NotStarted, "Scan a project first");
        }

        switch (s.RunState)
        {
            case PipelineState.Running:
                return new StepState(StepStatus.Active, s.RunPercent is { } percent ? string.Create(CultureInfo.CurrentCulture, $"Forging {percent:F0}%") : "Forging");
            case PipelineState.Paused:
                return new StepState(StepStatus.Active, "Paused");
            case PipelineState.Stopping:
                return new StepState(StepStatus.Active, "Stopping…");
        }

        if (s.Queued > 0)
        {
            return new StepState(StepStatus.Ready, $"{Format(s.Queued)} to forge");
        }

        if (s.Failed > 0)
        {
            return new StepState(StepStatus.Attention, $"{Format(s.Failed)} failed");
        }

        return s.Done > 0 ? new StepState(StepStatus.Done, "All forged") : new StepState(StepStatus.NotStarted, "Nothing to forge");
    }

    private static StepState Package(ShellSnapshot s)
    {
        if (!s.HasProject || s.Done == 0)
        {
            return new StepState(StepStatus.NotStarted, "Nothing forged yet");
        }

        if (s.PackageBuilding)
        {
            return new StepState(StepStatus.Active, "Building…");
        }

        if (s.IsForging)
        {
            return new StepState(StepStatus.Locked, "Locked while forging");
        }

        return s.PackageBuilt
            ? new StepState(StepStatus.Done, "Package built")
            : new StepState(StepStatus.Ready, $"{Format(s.Done)} textures ready");
    }

    private static string Format(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
}
