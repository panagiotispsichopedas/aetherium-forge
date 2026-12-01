using AetheriumForge.App.Pages.Package;
using AetheriumForge.App.Pages.Run;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Pipeline;
using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Shell;

/// <summary>
/// The main window. Closing it with unsaved Style edits asks whether to discard them (<see cref="IUnsavedChangesGuard"/>); closing it during a
/// package build asks to cancel it (<see cref="IPackageBuildState"/>); closing it while a run is active asks to pause or stop first
/// (<see cref="RunCloseDialog"/>).
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>How long closing waits to record a paused or force-closed run as ended in the run history.</summary>
    private static readonly TimeSpan RecordRunEndTimeout = TimeSpan.FromSeconds(5);

    private readonly IForgeRunner? _runner;
    private readonly IUnsavedChangesGuard? _unsaved;
    private readonly IPackageBuildState? _package;
    private readonly ILogger _logger = NullLogger.Instance;
    private bool _closeConfirmed;
    private bool _closePrompting;

    /// <summary>Initializes a new instance of the <see cref="MainWindow"/> class (designer).</summary>
    public MainWindow() => InitializeComponent();

    /// <summary>Initializes a new instance of the <see cref="MainWindow"/> class.</summary>
    /// <param name="viewModel">The view model.</param>
    /// <param name="runner">The forge runner; closing during a run asks first.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="unsaved">Asks before unsaved Style edits are dropped by closing; <see langword="null"/> never asks.</param>
    /// <param name="package">Asks before a running package build is cancelled by closing; <see langword="null"/> never asks.</param>
    public MainWindow(MainWindowViewModel viewModel, IForgeRunner runner, ILogger<MainWindow> logger, IUnsavedChangesGuard? unsaved = null, IPackageBuildState? package = null)
        : this()
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(logger);
        DataContext = viewModel;
        _runner = runner;
        _unsaved = unsaved;
        _package = package;
        _logger = logger;
        Closing += OnClosing;

        // Ctrl shortcuts tunnel, so a focused button never takes Ctrl+Enter as its own Enter (a focused Stop must not stop the run). Space
        // bubbles and only when unhandled (a focused button clicks itself), and never from a text box, list, combo box or slider.
        AddHandler(KeyDownEvent, OnPageShortcutKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPageShortcutKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    private void OnPageShortcutKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        var tunnelling = e.Route == Avalonia.Interactivity.RoutingStrategies.Tunnel;
        if (e.Handled || DataContext is not MainWindowViewModel viewModel || tunnelling != (e.KeyModifiers != Avalonia.Input.KeyModifiers.None))
        {
            return;
        }

        // Space only pauses from a neutral focus: typing, list selection, combo boxes and sliders keep it even when they leave it unhandled.
        var focusTakesSpace = FocusManager?.GetFocusedElement() is TextBox or ListBoxItem or Avalonia.Controls.Primitives.SelectingItemsControl or Slider or TabItem;
        if (PageShortcutKeys.From(e.Key, e.KeyModifiers, focusTakesSpace) is { } shortcut && viewModel.InvokeShortcut(shortcut))
        {
            e.Handled = true;
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        var asksUnsaved = _unsaved?.HasUnsavedChanges == true;
        var asksRun = _runner is not null && _runner.State != PipelineState.Idle;
        var asksPackage = _package?.IsBuilding == true;
        if (_closeConfirmed || (!asksUnsaved && !asksRun && !asksPackage))
        {
            return;
        }

        e.Cancel = true;
        if (_closePrompting)
        {
            // A close prompt (or the wait for a cancelled package build) is already in progress.
            return;
        }

        _closePrompting = true;
        try
        {
            // Unsaved edits first: "Keep editing" must leave a run untouched. Only ask: if the run prompt below is cancelled, the window stays
            // open and the edits must still be there.
            if (asksUnsaved && !await _unsaved!.AskDiscardAsync("close the app"))
            {
                return;
            }

            // A package build cannot run during a forge run (each locks the other), so at most one of these two prompts shows.
            if (_package is not null && !await _package.ConfirmCloseAsync())
            {
                return;
            }

            if (_runner is null || _runner.State == PipelineState.Idle)
            {
                _closeConfirmed = true;
                Close();
                return;
            }

            var killChildren = _runner is ForgeRunner forgeRunner ? forgeRunner.KillChildProcesses : (Func<int>?)null;
            var choice = await new RunCloseDialog(_runner, killChildren).ShowDialog<RunCloseChoice>(this);
            if (choice == RunCloseChoice.Cancel)
            {
                return;
            }

            if (choice is RunCloseChoice.PauseAndClose or RunCloseChoice.ForceClose)
            {
                // The run never reaches its own end bookkeeping: close its history row now so it does not stay "unfinished".
                try
                {
                    using var timeout = new CancellationTokenSource(RecordRunEndTimeout);
                    await _runner.RecordRunEndAtExitAsync(timeout.Token);
                }
#pragma warning disable CA1031 // Closing goes ahead; the run then stays unfinished in the history, which is only cosmetic.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogRecordRunEndFailed(_logger, ex);
                }
            }
        }
        catch (Exception ex)
        {
            // An async void handler must not crash the app: log and close anyway (crash recovery requeues interrupted jobs).
            LogClosePromptFailed(_logger, ex);
        }
        finally
        {
            _closePrompting = false;
        }

        _closeConfirmed = true;
        Close();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not record the run as ended while closing; it stays unfinished in the run history")]
    private static partial void LogRecordRunEndFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The close prompt failed; closing the window")]
    private static partial void LogClosePromptFailed(ILogger logger, Exception exception);
}
