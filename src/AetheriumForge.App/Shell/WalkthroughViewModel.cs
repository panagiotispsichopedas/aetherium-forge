using System.ComponentModel;
using AetheriumForge.App.Pages.Forge;
using AetheriumForge.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Shell;

/// <summary>
/// The first-run walkthrough banner above every page (see <see cref="Walkthrough"/> for the stages). It follows the shell status, the
/// current step and the Forge pre-flight checks. Dismissing it (✕ or "Finish the guide") is stored in app.db
/// (<see cref="AppSettingKeys.WalkthroughDismissed"/>), so it never comes back.
/// </summary>
public sealed partial class WalkthroughViewModel : ObservableObject, IDisposable
{
    private readonly INavigationService _navigation;
    private readonly ShellStatusViewModel _status;
    private readonly ForgeWorkspaceViewModel? _forge;
    private readonly IAppSettingsDatabase? _settings;
    private readonly ILogger _logger;
    private bool _styleAccepted;

    /// <summary>Initializes a new instance of the <see cref="WalkthroughViewModel"/> class. It stays hidden until <see cref="LoadAsync"/> ran.</summary>
    /// <param name="navigation">Navigation: the current step and the buttons.</param>
    /// <param name="status">The shell status: project, queued count, run state.</param>
    /// <param name="forge">The Forge workspace (pre-flight and Start), or <see langword="null"/>: the pre-flight stage is then skipped.</param>
    /// <param name="settings">Where the dismissal is stored, or <see langword="null"/> to keep it for this session only.</param>
    /// <param name="logger">Logger.</param>
    public WalkthroughViewModel(INavigationService navigation, ShellStatusViewModel status, ForgeWorkspaceViewModel? forge = null, IAppSettingsDatabase? settings = null, ILogger<WalkthroughViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(status);

        _navigation = navigation;
        _status = status;
        _forge = forge;
        _settings = settings;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Current = Walkthrough.Compute(Inputs());

        navigation.Navigated += OnNavigated;
        status.PropertyChanged += OnStatusChanged;
        if (forge is not null)
        {
            forge.PropertyChanged += OnForgeChanged;
        }
    }

    /// <summary>Gets a value indicating whether the banner is shown (loaded and not dismissed).</summary>
    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    /// <summary>Gets the stage shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(ActionLabel), nameof(HasAction))]
    public partial WalkthroughStep Current { get; private set; }

    /// <summary>Gets the banner text.</summary>
    public string Text => $"{Walkthrough.Title} · {Current.Text}";

    /// <summary>Gets the button text.</summary>
    public string ActionLabel => Current.ActionLabel;

    /// <summary>Gets a value indicating whether the stage has a button.</summary>
    public bool HasAction => Current.Action != WalkthroughAction.None;

    /// <summary>Reads the stored dismissal and shows the banner when the walkthrough was never dismissed. An unreadable database shows it.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when the banner state is known.</returns>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var dismissed = false;
        if (_settings is not null)
        {
            try
            {
                dismissed = string.Equals(await _settings.GetAsync(AppSettingKeys.WalkthroughDismissed, cancellationToken), "true", StringComparison.Ordinal);
            }
#pragma warning disable CA1031 // Fire and forget from the window: any read failure is logged and shows the walkthrough, never hides it.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogReadFailed(_logger, ex, _settings.DatabasePath);
            }
        }

        Update();
        IsActive = !dismissed;
    }

    /// <summary>Runs the stage's button.</summary>
    /// <returns>A task that completes when the action ran.</returns>
    [RelayCommand]
    public async Task RunActionAsync()
    {
        switch (Current.Action)
        {
            case WalkthroughAction.OpenProject:
                await _navigation.NavigateToAsync(AppPage.Scan);
                break;
            case WalkthroughAction.OpenStyle:
                await _navigation.NavigateToAsync(AppPage.Style);
                break;
            case WalkthroughAction.AcceptStyle:
                // Accepting the defaults leaves Style; unsaved edits there are asked about by the navigation guard.
                if (await _navigation.NavigateToAsync(AppPage.Forge))
                {
                    _styleAccepted = true;
                }

                break;
            case WalkthroughAction.OpenForge:
                await _navigation.NavigateToAsync(AppPage.Forge);
                break;
            case WalkthroughAction.Start when _forge is not null && _forge.StartCommand.CanExecute(null):
                await _forge.StartCommand.ExecuteAsync(null);
                break;
            case WalkthroughAction.Finish:
                await DismissAsync();
                return;
        }

        Update();
    }

    /// <summary>Hides the walkthrough for good and stores that in app.db.</summary>
    /// <returns>A task that completes when the dismissal is stored (or failed to store, which is logged).</returns>
    [RelayCommand]
    public async Task DismissAsync()
    {
        IsActive = false;
        if (_settings is null)
        {
            return;
        }

        try
        {
            await _settings.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.WalkthroughDismissed] = "true" });
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Not fatal: the walkthrough comes back at the next start.
            LogWriteFailed(_logger, ex, _settings.DatabasePath);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _navigation.Navigated -= OnNavigated;
        _status.PropertyChanged -= OnStatusChanged;
        if (_forge is not null)
        {
            _forge.PropertyChanged -= OnForgeChanged;
        }
    }

    private WalkthroughInputs Inputs()
    {
        var step = AppSteps.StepOf(_navigation.Current);
        return new WalkthroughInputs(
            _status.HasProject,
            _status.Queued,
            _status.IsForging,
            step,
            _styleAccepted,
            _forge is null || _forge.Preflight.RequiredPassed,
            _forge is not null && _forge.Preflight.IsChecking);
    }

    private void Update()
    {
        var next = Walkthrough.Compute(Inputs());
        if (next != Current)
        {
            Current = next;
        }
    }

    private void OnNavigated(object? sender, AppPage page)
    {
        // Opening Forge after the scan counts as accepting the style: the user moved on.
        if (AppSteps.StepOf(page) == AppStep.Forge && _status.HasProject)
        {
            _styleAccepted = true;
        }

        Update();
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellStatusViewModel.HasProject) or nameof(ShellStatusViewModel.Queued) or nameof(ShellStatusViewModel.RunState))
        {
            Update();
        }
    }

    private void OnForgeChanged(object? sender, PropertyChangedEventArgs e)
    {
        // CanStart and StartBlockedReason are raised after every pre-flight run and run-state change.
        if (e.PropertyName is nameof(ForgeWorkspaceViewModel.CanStart) or nameof(ForgeWorkspaceViewModel.StartBlockedReason))
        {
            Update();
        }
    }

    [LoggerMessage(EventId = 490, Level = LogLevel.Warning, Message = "Reading the walkthrough setting from {Path} failed; showing the walkthrough")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 491, Level = LogLevel.Warning, Message = "Writing the walkthrough setting to {Path} failed")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, string path);
}
