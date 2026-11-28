using Avalonia;
using Avalonia.Controls;

namespace AetheriumForge.App.Controls;

/// <summary>
/// The bar that holds a page's actions: the content (the primary action last, so it sits bottom-right) on the right and
/// <see cref="Leading"/> (for example an unsaved-changes indicator) on the left. Destructive choices are never the accent.
/// </summary>
public sealed class ActionBar : ContentControl
{
    /// <summary>Defines the <see cref="Leading"/> property.</summary>
    public static readonly StyledProperty<object?> LeadingProperty = AvaloniaProperty.Register<ActionBar, object?>(nameof(Leading));

    /// <summary>Gets or sets the content on the left.</summary>
    public object? Leading
    {
        get => GetValue(LeadingProperty);
        set => SetValue(LeadingProperty, value);
    }
}
