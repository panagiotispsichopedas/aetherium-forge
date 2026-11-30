using Avalonia.Input;

namespace AetheriumForge.App.Shell;

/// <summary>The page shortcuts of IMPLEMENTATION_GUIDE §14 "Keys" that the main window routes to the current page.</summary>
public enum PageShortcut
{
    /// <summary><c>Ctrl+Enter</c>: the page's start action (Forge: Start).</summary>
    Start,

    /// <summary><c>Space</c>: pause or resume (Forge), unless a text box, list, combo box or slider has the focus.</summary>
    PauseResume,

    /// <summary><c>Ctrl+S</c>: the page's apply action (Style: Apply).</summary>
    Apply,
}

/// <summary>
/// A page that takes <see cref="PageShortcut"/>s. The main window routes them to the current page wherever the focus is in the window (the
/// rail, the tabs, the page), so they work right after a step is opened from the rail.
/// </summary>
public interface IPageShortcuts
{
    /// <summary>Runs a shortcut when the page has it and it is available now.</summary>
    /// <param name="shortcut">The shortcut.</param>
    /// <returns><see langword="true"/> when the shortcut ran (the key is then handled).</returns>
    bool TryInvoke(PageShortcut shortcut);
}

/// <summary>Maps keys to <see cref="PageShortcut"/>s.</summary>
public static class PageShortcutKeys
{
    /// <summary>Gets the shortcut of a key press, or <see langword="null"/>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="modifiers">The modifiers.</param>
    /// <param name="focusTakesSpace">Whether the focused control uses Space itself (a text box, list, combo box or slider).</param>
    /// <returns>The shortcut, or <see langword="null"/> when the key is not one.</returns>
    public static PageShortcut? From(Key key, KeyModifiers modifiers, bool focusTakesSpace) => (key, modifiers) switch
    {
        (Key.Enter, KeyModifiers.Control) => PageShortcut.Start,
        (Key.S, KeyModifiers.Control) => PageShortcut.Apply,
        (Key.Space, KeyModifiers.None) when !focusTakesSpace => PageShortcut.PauseResume,
        _ => null,
    };
}
