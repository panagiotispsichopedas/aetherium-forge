using AetheriumForge.App.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Shell;

/// <summary>
/// Default <see cref="INavigationService"/>: keeps the current page, raises <see cref="Navigated"/> and guards unsaved changes. Leaving a
/// step asks through <see cref="ILeavePrompt"/> when any page of that step reports <see cref="IUnsavedChangesTracker.HasUnsavedChanges"/>;
/// a navigation that arrives while the prompt is open is ignored.
/// </summary>
public sealed partial class NavigationService : INavigationService
{
    private readonly Func<AppPage, object?> _pageResolver;
    private readonly ILeavePrompt? _prompt;
    private readonly ILogger _logger;
    private bool _asking;

    /// <summary>Initializes a new instance of the <see cref="NavigationService"/> class without guards (tests and tools).</summary>
    public NavigationService()
        : this(_ => null, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NavigationService"/> class.</summary>
    /// <param name="pageResolver">Gets a page's view model (resolved at navigation time, so pages may depend on this service).</param>
    /// <param name="prompt">Asks before leaving unsaved changes; <see langword="null"/> never asks.</param>
    /// <param name="logger">Logger.</param>
    public NavigationService(Func<AppPage, object?> pageResolver, ILeavePrompt? prompt, ILogger<NavigationService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(pageResolver);
        _pageResolver = pageResolver;
        _prompt = prompt;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    public event EventHandler<AppPage>? Navigated;

    /// <inheritdoc />
    public AppPage Current { get; private set; } = AppPage.Scan;

    /// <inheritdoc />
    public void NavigateTo(AppPage page) => _ = NavigateSafelyAsync(page);

    /// <inheritdoc />
    public async Task<bool> NavigateToAsync(AppPage page)
    {
        if (Current == page)
        {
            return true;
        }

        if (_asking)
        {
            return false;
        }

        var leaving = AppSteps.StepOf(Current);
        if (_prompt is not null && leaving != AppSteps.StepOf(page))
        {
            var dirty = UnsavedTrackers(leaving);
            if (dirty.Count > 0)
            {
                _asking = true;
                try
                {
                    var choice = await _prompt.AskAsync(AppSteps.TitleOf(leaving), [.. dirty.Select(t => t.UnsavedChangesDescription)]).ConfigureAwait(true);
                    if (choice == LeaveChoice.Stay)
                    {
                        return false;
                    }

                    if (choice == LeaveChoice.DiscardAndLeave)
                    {
                        foreach (var tracker in dirty)
                        {
                            tracker.DiscardUnsavedChanges();
                        }
                    }
                }
#pragma warning disable CA1031 // Callers are UI commands: a failed prompt or discard must not crash the app; stay on the page instead.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogNavigationFailed(_logger, ex, page);
                    return false;
                }
                finally
                {
                    _asking = false;
                }
            }
        }

        Current = page;
        Navigated?.Invoke(this, page);
        return true;
    }

    /// <summary>Gets the pages of a step that have unsaved changes.</summary>
    /// <param name="step">The step.</param>
    /// <returns>Their trackers.</returns>
    internal IReadOnlyList<IUnsavedChangesTracker> UnsavedTrackers(AppStep step) =>
        [.. AppSteps.PagesOf(step).Select(_pageResolver).OfType<IUnsavedChangesTracker>().Where(t => t.HasUnsavedChanges)];

    private async Task NavigateSafelyAsync(AppPage page)
    {
        try
        {
            await NavigateToAsync(page).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Fire-and-forget from a command: a failed prompt must not take the app down; the page stays as it was.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogNavigationFailed(_logger, ex, page);
        }
    }

    [LoggerMessage(EventId = 460, Level = LogLevel.Error, Message = "Navigating to {Page} failed")]
    private static partial void LogNavigationFailed(ILogger logger, Exception exception, AppPage page);
}
