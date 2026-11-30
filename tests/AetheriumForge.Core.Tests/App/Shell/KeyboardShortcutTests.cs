using AetheriumForge.App.Pages.Compare;
using AetheriumForge.App.Shell;
using Avalonia.Input;

namespace AetheriumForge.Core.Tests.App.Shell;

/// <summary>IMPLEMENTATION_GUIDE §14 "Keys": the page shortcuts the window routes, and the preview keys.</summary>
public sealed class KeyboardShortcutTests
{
    [Theory]
    [InlineData(Key.Enter, KeyModifiers.Control, false, PageShortcut.Start)]
    [InlineData(Key.S, KeyModifiers.Control, false, PageShortcut.Apply)]
    [InlineData(Key.Space, KeyModifiers.None, false, PageShortcut.PauseResume)]
    public void PageShortcutKeysFrom_ShortcutKey_IsItsShortcut(Key key, KeyModifiers modifiers, bool textFocused, PageShortcut expected)
    {
        Assert.Equal(expected, PageShortcutKeys.From(key, modifiers, textFocused));
    }

    [Theory]
    [InlineData(Key.Space, KeyModifiers.None, true)]
    [InlineData(Key.Enter, KeyModifiers.None, false)]
    [InlineData(Key.S, KeyModifiers.None, false)]
    [InlineData(Key.Space, KeyModifiers.Shift, false)]
    public void PageShortcutKeysFrom_OtherKeyOrTyping_IsNone(Key key, KeyModifiers modifiers, bool textFocused)
    {
        Assert.Null(PageShortcutKeys.From(key, modifiers, textFocused));
    }

    [Theory]
    [InlineData(Key.Left, PreviewKey.Left)]
    [InlineData(Key.Down, PreviewKey.Down)]
    [InlineData(Key.OemPlus, PreviewKey.ZoomIn)]
    [InlineData(Key.Add, PreviewKey.ZoomIn)]
    [InlineData(Key.OemMinus, PreviewKey.ZoomOut)]
    [InlineData(Key.OemOpenBrackets, PreviewKey.SplitLeft)]
    [InlineData(Key.OemCloseBrackets, PreviewKey.SplitRight)]
    [InlineData(Key.A, PreviewKey.None)]
    public void PreviewKeysFrom_Key_IsItsPreviewKey(Key key, PreviewKey expected)
    {
        Assert.Equal(expected, PreviewKeys.From(key, KeyModifiers.None));
    }

    [Fact]
    public void PreviewKeysFrom_WithControl_IsNone()
    {
        Assert.Equal(PreviewKey.None, PreviewKeys.From(Key.Left, KeyModifiers.Control));
    }
}
