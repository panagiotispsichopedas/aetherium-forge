using CommunityToolkit.Mvvm.ComponentModel;

namespace AetheriumForge.App.Shell;

/// <summary>
/// A page that is not built yet (Package until M6).
/// </summary>
/// <param name="title">The page title.</param>
/// <param name="message">What the page will hold and when.</param>
public sealed partial class PagePlaceholderViewModel(string title, string message = "Coming soon.") : ObservableObject
{
    /// <summary>Gets the page title.</summary>
    public string Title { get; } = title;

    /// <summary>Gets the message.</summary>
    public string Message { get; } = message;
}
