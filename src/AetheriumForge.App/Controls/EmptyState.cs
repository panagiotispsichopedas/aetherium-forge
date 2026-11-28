using Avalonia;
using Avalonia.Controls;

namespace AetheriumForge.App.Controls;

/// <summary>
/// What a page or list shows when it has nothing to show yet: a glyph, a title, a message and an action (the content) that fixes it.
/// </summary>
public sealed class EmptyState : ContentControl
{
    /// <summary>Defines the <see cref="Glyph"/> property.</summary>
    public static readonly StyledProperty<string?> GlyphProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Glyph), "◇");

    /// <summary>Defines the <see cref="Title"/> property.</summary>
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));

    /// <summary>Defines the <see cref="Message"/> property.</summary>
    public static readonly StyledProperty<string?> MessageProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Message));

    /// <summary>Gets or sets the glyph.</summary>
    public string? Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>Gets or sets the title.</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Gets or sets the message.</summary>
    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }
}
