namespace AetheriumForge.App.Shell;

/// <summary>The stages of the first-run walkthrough, in order.</summary>
public enum WalkthroughStage
{
    /// <summary>Step 1: pick the game and scan.</summary>
    Scan,

    /// <summary>Step 2: look at the default groups and looks, then accept them.</summary>
    Style,

    /// <summary>Step 3: the pre-flight checklist has a failed required check to fix.</summary>
    Preflight,

    /// <summary>Step 4: everything is ready; press Start.</summary>
    Start,

    /// <summary>Done: a run is active.</summary>
    Forging,
}

/// <summary>The button a walkthrough stage offers.</summary>
public enum WalkthroughAction
{
    /// <summary>No button (the page itself has the next action, for example Scan).</summary>
    None,

    /// <summary>Open step 1 (Project).</summary>
    OpenProject,

    /// <summary>Open step 2 (Style).</summary>
    OpenStyle,

    /// <summary>Keep the default style and open Forge.</summary>
    AcceptStyle,

    /// <summary>Open step 3 (Forge).</summary>
    OpenForge,

    /// <summary>Start the run (Forge's Start).</summary>
    Start,

    /// <summary>Close the walkthrough for good.</summary>
    Finish,
}

/// <summary>What the walkthrough reads to pick its stage.</summary>
/// <param name="HasProject">A project is open.</param>
/// <param name="Queued">Queued textures in the project.</param>
/// <param name="IsForging">A run is active.</param>
/// <param name="CurrentStep">The step shown.</param>
/// <param name="StyleAccepted">The user accepted the style (the walkthrough's button, or opening Forge).</param>
/// <param name="PreflightPassed">Every required pre-flight check passed.</param>
/// <param name="PreflightChecking">The pre-flight checks are running.</param>
public sealed record WalkthroughInputs(bool HasProject, int Queued, bool IsForging, AppStep CurrentStep, bool StyleAccepted, bool PreflightPassed, bool PreflightChecking);

/// <summary>One walkthrough stage as shown: the text and the button.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="Text">What to do now.</param>
/// <param name="Action">The button, or <see cref="WalkthroughAction.None"/>.</param>
public sealed record WalkthroughStep(WalkthroughStage Stage, string Text, WalkthroughAction Action)
{
    /// <summary>Gets the button text.</summary>
    public string ActionLabel => Walkthrough.LabelOf(Action);
}

/// <summary>
/// The first-run walkthrough's rules (IMPLEMENTATION_GUIDE §14, M5b phase C): Project → Style → Forge, that is scan, accept the defaults,
/// pass the pre-flight checks, then Start. Every stage names the page that has the next action and offers a button to it, so a new user
/// reaches a running forge from the stepper without a dead end (a pre-flight fix that opens Models &amp; GPU is answered by "Back to Forge").
/// </summary>
public static class Walkthrough
{
    /// <summary>The walkthrough's title.</summary>
    public const string Title = "Getting started";

    /// <summary>Picks the stage and its text and button.</summary>
    /// <param name="inputs">The app state.</param>
    /// <returns>The step to show.</returns>
    public static WalkthroughStep Compute(WalkthroughInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        if (inputs.IsForging)
        {
            return new(WalkthroughStage.Forging,
                "You are forging. Space pauses and resumes; the rail shows the progress from every page. When it finishes, Package (step 4) builds the mod.",
                WalkthroughAction.Finish);
        }

        if (!inputs.HasProject)
        {
            return new(WalkthroughStage.Scan,
                "1 of 4 · Pick your game, keep the suggested project folder (or choose one), then press Scan. It finds the vanilla textures worth forging.",
                inputs.CurrentStep == AppStep.Project ? WalkthroughAction.None : WalkthroughAction.OpenProject);
        }

        if (inputs.Queued == 0)
        {
            // Nothing queued: a rescan may find more, and Forge's Failed, Done and Skipped tabs can put textures back in the queue.
            return inputs.CurrentStep == AppStep.Forge
                ? new(WalkthroughStage.Scan,
                    "1 of 4 · Nothing is queued. Retry failed textures in the Failed tab, re-queue finished ones in Done or bring skipped ones back in Skipped; or rescan in Project.",
                    WalkthroughAction.OpenProject)
                : new(WalkthroughStage.Scan,
                    "1 of 4 · Nothing is queued in this project. Rescan it in Project, or open Forge to retry, re-queue or un-skip textures.",
                    inputs.CurrentStep == AppStep.Project ? WalkthroughAction.OpenForge : WalkthroughAction.OpenProject);
        }

        if (!inputs.StyleAccepted)
        {
            return inputs.CurrentStep == AppStep.Style
                ? new(WalkthroughStage.Style,
                    "2 of 4 · The default groups, models and looks suit most setups. Preview a few textures if you like, then keep the defaults.",
                    WalkthroughAction.AcceptStyle)
                : new(WalkthroughStage.Style,
                    "2 of 4 · Scan done. Next, Style: check the groups and the look of the textures before forging.",
                    WalkthroughAction.OpenStyle);
        }

        if (inputs.PreflightChecking || !inputs.PreflightPassed)
        {
            var text = inputs.PreflightChecking
                ? "3 of 4 · Pre-flight is checking the project, models, GPU, texconv and disk space…"
                : "3 of 4 · Pre-flight found something to fix. Each failed check says what to do and has a button for it; come back here afterwards.";
            return new(WalkthroughStage.Preflight, text, inputs.CurrentStep == AppStep.Forge ? WalkthroughAction.None : WalkthroughAction.OpenForge);
        }

        return inputs.CurrentStep == AppStep.Forge
            ? new(WalkthroughStage.Start, "4 of 4 · Every check passed. Press Start (Ctrl+Enter) to forge the queued textures.", WalkthroughAction.Start)
            : new(WalkthroughStage.Start, "4 of 4 · Ready to forge. Go back to Forge and press Start.", WalkthroughAction.OpenForge);
    }

    /// <summary>Gets the button text of an action.</summary>
    /// <param name="action">The action.</param>
    /// <returns>The text; empty for <see cref="WalkthroughAction.None"/>.</returns>
    public static string LabelOf(WalkthroughAction action) => action switch
    {
        WalkthroughAction.OpenProject => "Go to Project",
        WalkthroughAction.OpenStyle => "Next: Style",
        WalkthroughAction.AcceptStyle => "Keep the defaults, go to Forge",
        WalkthroughAction.OpenForge => "Back to Forge",
        WalkthroughAction.Start => "Start forging",
        WalkthroughAction.Finish => "Finish the guide",
        _ => string.Empty,
    };
}
