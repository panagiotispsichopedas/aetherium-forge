using Avalonia;
using Avalonia.Controls.Primitives;

namespace AetheriumForge.App.Controls;

/// <summary>
/// One pipeline stage as a card: the title, the current item (with its full path as tooltip), the counts and an optional progress bar
/// with its text (the upscale stage's tiles).
/// </summary>
public sealed class StageLane : TemplatedControl
{
    /// <summary>Defines the <see cref="Title"/> property.</summary>
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<StageLane, string?>(nameof(Title));

    /// <summary>Defines the <see cref="CurrentItem"/> property.</summary>
    public static readonly StyledProperty<string?> CurrentItemProperty = AvaloniaProperty.Register<StageLane, string?>(nameof(CurrentItem));

    /// <summary>Defines the <see cref="CurrentItemTip"/> property.</summary>
    public static readonly StyledProperty<string?> CurrentItemTipProperty = AvaloniaProperty.Register<StageLane, string?>(nameof(CurrentItemTip));

    /// <summary>Defines the <see cref="Counts"/> property.</summary>
    public static readonly StyledProperty<string?> CountsProperty = AvaloniaProperty.Register<StageLane, string?>(nameof(Counts));

    /// <summary>Defines the <see cref="ShowsProgress"/> property.</summary>
    public static readonly StyledProperty<bool> ShowsProgressProperty = AvaloniaProperty.Register<StageLane, bool>(nameof(ShowsProgress));

    /// <summary>Defines the <see cref="Progress"/> property.</summary>
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<StageLane, double>(nameof(Progress));

    /// <summary>Defines the <see cref="ProgressText"/> property.</summary>
    public static readonly StyledProperty<string?> ProgressTextProperty = AvaloniaProperty.Register<StageLane, string?>(nameof(ProgressText));

    /// <summary>Gets or sets the stage title.</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Gets or sets the current item.</summary>
    public string? CurrentItem
    {
        get => GetValue(CurrentItemProperty);
        set => SetValue(CurrentItemProperty, value);
    }

    /// <summary>Gets or sets the current item's tooltip (its full path).</summary>
    public string? CurrentItemTip
    {
        get => GetValue(CurrentItemTipProperty);
        set => SetValue(CurrentItemTipProperty, value);
    }

    /// <summary>Gets or sets the counts line.</summary>
    public string? Counts
    {
        get => GetValue(CountsProperty);
        set => SetValue(CountsProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether the progress bar and its text are shown.</summary>
    public bool ShowsProgress
    {
        get => GetValue(ShowsProgressProperty);
        set => SetValue(ShowsProgressProperty, value);
    }

    /// <summary>Gets or sets the progress, 0 to 100.</summary>
    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>Gets or sets the progress text.</summary>
    public string? ProgressText
    {
        get => GetValue(ProgressTextProperty);
        set => SetValue(ProgressTextProperty, value);
    }
}
