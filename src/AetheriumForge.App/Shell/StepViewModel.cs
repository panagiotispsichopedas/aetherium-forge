using CommunityToolkit.Mvvm.ComponentModel;

namespace AetheriumForge.App.Shell;

/// <summary>One entry of the rail stepper.</summary>
public sealed partial class StepViewModel : ObservableObject
{
    /// <summary>Initializes a new instance of the <see cref="StepViewModel"/> class.</summary>
    /// <param name="step">The step.</param>
    public StepViewModel(AppStep step)
    {
        Step = step;
        Title = AppSteps.TitleOf(step);
        Number = AppSteps.NumberOf(step) is { } number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : "⚙";
        Shortcut = AppSteps.NumberOf(step) is { } key ? $"Ctrl+{key}" : null;
        State = new StepState(StepStatus.NotStarted, string.Empty);
    }

    /// <summary>Gets the step.</summary>
    public AppStep Step { get; }

    /// <summary>Gets the title.</summary>
    public string Title { get; }

    /// <summary>Gets the number badge (a gear for the tool).</summary>
    public string Number { get; }

    /// <summary>Gets the keyboard shortcut, or <see langword="null"/>.</summary>
    public string? Shortcut { get; }

    /// <summary>Gets the computed status.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Glyph), nameof(StatusText), nameof(Status), nameof(AccessibleName))]
    public partial StepState State { get; set; }

    /// <summary>Gets the status.</summary>
    public StepStatus Status => State.Status;

    /// <summary>Gets the status glyph.</summary>
    public string Glyph => State.Glyph;

    /// <summary>Gets the status line.</summary>
    public string StatusText => State.Text;

    /// <summary>Gets a value indicating whether this step is shown.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    /// <summary>Gets the name read out by screen readers (number, title and status).</summary>
    public string AccessibleName => AppSteps.NumberOf(Step) is { } number ? $"Step {number}, {Title}: {StatusText}" : $"{Title}: {StatusText}";
}

/// <summary>One tab of a step that hosts more than one page (until the phase B workspaces).</summary>
/// <param name="Page">The page.</param>
/// <param name="Title">The tab title.</param>
public sealed record PageTab(Services.AppPage Page, string Title);
