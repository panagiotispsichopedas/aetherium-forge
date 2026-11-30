namespace AetheriumForge.App.Services;

/// <summary>
/// Asks before an action that would drop unsaved Style edits without leaving a page: closing the window, opening another project, scanning
/// or rescanning (which reload the rules). Leaving a step is guarded by <see cref="INavigationService"/> instead.
/// </summary>
public interface IUnsavedChangesGuard
{
    /// <summary>Gets a value indicating whether any page has unsaved changes.</summary>
    bool HasUnsavedChanges { get; }

    /// <summary>Asks whether to drop the unsaved changes before <paramref name="action"/>; drops them when the user agrees.</summary>
    /// <param name="action">What the user is about to do, as a verb phrase (for example "close the app").</param>
    /// <returns><see langword="true"/> when the action may go ahead (nothing unsaved, or the user chose to discard).</returns>
    Task<bool> ConfirmDiscardAsync(string action);

    /// <summary>Asks whether unsaved changes may be lost by <paramref name="action"/>, without dropping them (closing the app, where a later prompt can still cancel).</summary>
    /// <param name="action">What the user is about to do, as a verb phrase.</param>
    /// <returns><see langword="true"/> when nothing is unsaved or the user agreed to lose the changes.</returns>
    Task<bool> AskDiscardAsync(string action);
}

/// <summary>Shows the "discard unsaved changes?" question.</summary>
public interface IDiscardPrompt
{
    /// <summary>Asks the user.</summary>
    /// <param name="action">What the user is about to do (for example "close the app").</param>
    /// <param name="descriptions">What is unsaved, one entry per page.</param>
    /// <returns><see langword="true"/> to discard and go ahead; <see langword="false"/> (the default and the cancel answer) to keep the edits.</returns>
    Task<bool> AskDiscardAsync(string action, IReadOnlyList<string> descriptions);
}

/// <summary>Default <see cref="IUnsavedChangesGuard"/> over the pages that track unsaved changes.</summary>
/// <param name="trackers">Gets the trackers when asked (resolved late, so the pages may depend on this guard).</param>
/// <param name="prompt">Asks the user.</param>
public sealed class UnsavedChangesGuard(Func<IEnumerable<IUnsavedChangesTracker>> trackers, IDiscardPrompt prompt) : IUnsavedChangesGuard
{
    /// <inheritdoc />
    public bool HasUnsavedChanges => Dirty().Count > 0;

    /// <inheritdoc />
    public async Task<bool> ConfirmDiscardAsync(string action)
    {
        var dirty = Dirty();
        if (!await AskAsync(action, dirty).ConfigureAwait(true))
        {
            return false;
        }

        foreach (var tracker in dirty)
        {
            tracker.DiscardUnsavedChanges();
        }

        return true;
    }

    /// <inheritdoc />
    public Task<bool> AskDiscardAsync(string action) => AskAsync(action, Dirty());

    private Task<bool> AskAsync(string action, List<IUnsavedChangesTracker> dirty)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(prompt);

        return dirty.Count == 0 ? Task.FromResult(true) : prompt.AskDiscardAsync(action, [.. dirty.Select(t => t.UnsavedChangesDescription)]);
    }

    private List<IUnsavedChangesTracker> Dirty()
    {
        ArgumentNullException.ThrowIfNull(trackers);
        return [.. trackers().Distinct().Where(t => t.HasUnsavedChanges)];
    }
}
