using Avalonia;
using Avalonia.Controls;

namespace AetheriumForge.App.Controls;

/// <summary>The state of a <see cref="ChecklistItem"/>.</summary>
public enum ChecklistState
{
    /// <summary>Not checked yet.</summary>
    Pending,

    /// <summary>The check passed.</summary>
    Passed,

    /// <summary>The check passed with a caveat.</summary>
    Warning,

    /// <summary>The check failed.</summary>
    Failed,
}

/// <summary>
/// One pre-flight check: a glyph and spoken label for the state (never colour alone), the text, a detail line and, as content, the fix
/// action (shown by the page when the check failed).
/// </summary>
public sealed class ChecklistItem : ContentControl
{
    /// <summary>Defines the <see cref="State"/> property.</summary>
    public static readonly StyledProperty<ChecklistState> StateProperty = AvaloniaProperty.Register<ChecklistItem, ChecklistState>(nameof(State));

    /// <summary>Defines the <see cref="Text"/> property.</summary>
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<ChecklistItem, string?>(nameof(Text));

    /// <summary>Defines the <see cref="Detail"/> property.</summary>
    public static readonly StyledProperty<string?> DetailProperty = AvaloniaProperty.Register<ChecklistItem, string?>(nameof(Detail));

    /// <summary>Defines the <see cref="Glyph"/> property.</summary>
    public static readonly StyledProperty<string> GlyphProperty = AvaloniaProperty.Register<ChecklistItem, string>(nameof(Glyph), GlyphOf(ChecklistState.Pending));

    /// <summary>Defines the <see cref="StateLabel"/> property.</summary>
    public static readonly StyledProperty<string> StateLabelProperty = AvaloniaProperty.Register<ChecklistItem, string>(nameof(StateLabel), LabelOf(ChecklistState.Pending));

    /// <summary>Initializes a new instance of the <see cref="ChecklistItem"/> class.</summary>
    public ChecklistItem() => UpdateState(ChecklistState.Pending);

    /// <summary>Gets or sets the state.</summary>
    public ChecklistState State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    /// <summary>Gets or sets the check's text.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Gets or sets the detail line; hidden when empty.</summary>
    public string? Detail
    {
        get => GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>Gets the glyph of the state.</summary>
    public string Glyph
    {
        get => GetValue(GlyphProperty);
        private set => SetValue(GlyphProperty, value);
    }

    /// <summary>Gets the spoken label of the state.</summary>
    public string StateLabel
    {
        get => GetValue(StateLabelProperty);
        private set => SetValue(StateLabelProperty, value);
    }

    /// <summary>Gets the glyph shown for a state.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The glyph.</returns>
    public static string GlyphOf(ChecklistState state) => state switch
    {
        ChecklistState.Passed => "✓",
        ChecklistState.Warning => "⚠",
        ChecklistState.Failed => "✖",
        _ => "○",
    };

    /// <summary>Gets the label read out for a state.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The label.</returns>
    public static string LabelOf(ChecklistState state) => state switch
    {
        ChecklistState.Passed => "Passed",
        ChecklistState.Warning => "Warning",
        ChecklistState.Failed => "Failed",
        _ => "Not checked",
    };

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty)
        {
            UpdateState(change.GetNewValue<ChecklistState>());
        }
    }

    private void UpdateState(ChecklistState state)
    {
        Glyph = GlyphOf(state);
        StateLabel = LabelOf(state);
        PseudoClasses.Set(":pending", state == ChecklistState.Pending);
        PseudoClasses.Set(":passed", state == ChecklistState.Passed);
        PseudoClasses.Set(":warning", state == ChecklistState.Warning);
        PseudoClasses.Set(":failed", state == ChecklistState.Failed);
    }
}
