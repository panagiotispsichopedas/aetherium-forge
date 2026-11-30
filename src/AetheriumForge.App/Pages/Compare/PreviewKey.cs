using Avalonia.Input;

namespace AetheriumForge.App.Pages.Compare;

/// <summary>The keys of the before/after preview (IMPLEMENTATION_GUIDE §14 "Keys").</summary>
public enum PreviewKey
{
    /// <summary>Not a preview key.</summary>
    None,

    /// <summary>Left arrow: show more of the left side.</summary>
    Left,

    /// <summary>Right arrow: show more of the right side.</summary>
    Right,

    /// <summary>Up arrow: show more of the top.</summary>
    Up,

    /// <summary>Down arrow: show more of the bottom.</summary>
    Down,

    /// <summary><c>+</c>: zoom in.</summary>
    ZoomIn,

    /// <summary><c>-</c>: zoom out.</summary>
    ZoomOut,

    /// <summary><c>[</c>: move the split left (more "after").</summary>
    SplitLeft,

    /// <summary><c>]</c>: move the split right (more "before").</summary>
    SplitRight,
}

/// <summary>Maps keyboard keys to <see cref="PreviewKey"/>s.</summary>
public static class PreviewKeys
{
    /// <summary>Gets the preview key of a key press without Ctrl or Alt.</summary>
    /// <param name="key">The key.</param>
    /// <param name="modifiers">The modifiers; Shift is allowed (<c>+</c> is Shift+= on many layouts).</param>
    /// <returns>The preview key, or <see cref="PreviewKey.None"/>.</returns>
    public static PreviewKey From(Key key, KeyModifiers modifiers) =>
        (modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0 ? PreviewKey.None
        : key switch
        {
            Key.Left => PreviewKey.Left,
            Key.Right => PreviewKey.Right,
            Key.Up => PreviewKey.Up,
            Key.Down => PreviewKey.Down,
            Key.Add or Key.OemPlus => PreviewKey.ZoomIn,
            Key.Subtract or Key.OemMinus => PreviewKey.ZoomOut,
            Key.OemOpenBrackets => PreviewKey.SplitLeft,
            Key.OemCloseBrackets => PreviewKey.SplitRight,
            _ => PreviewKey.None,
        };
}
