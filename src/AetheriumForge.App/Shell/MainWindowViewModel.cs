using System.ComponentModel;
using AetheriumForge.App.Pages.Package;
using AetheriumForge.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetheriumForge.App.Shell;

/// <summary>
/// The main window: the rail stepper (1 Project, 2 Style, 3 Forge, 4 Package and the Models &amp; GPU tool, each with its status), the tabs
/// of the current step, the current page, the forging lock banner, the theme menu and the shell status (project card, mini-progress,
/// status bar).
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly IReadOnlyDictionary<AppPage, object> _pages;
    private readonly IThemeService? _theme;
    private readonly Dictionary<AppStep, AppPage> _lastPageOfStep = [];
    private readonly IReadOnlyList<IUnsavedChangesTracker> _styleTrackers;
    private readonly IPackageBuildState? _package;
    private bool _syncingTab;

    /// <summary>Initializes a new instance of the <see cref="MainWindowViewModel"/> class.</summary>
    /// <param name="navigation">Navigation.</param>
    /// <param name="pages">The view model of each page.</param>
    /// <param name="status">The shell status (project card, run, GPU).</param>
    /// <param name="theme">The theme switch, or <see langword="null"/> to hide it.</param>
    /// <param name="walkthrough">The first-run walkthrough banner, or <see langword="null"/> for none; it is loaded here.</param>
    public MainWindowViewModel(INavigationService navigation, IReadOnlyDictionary<AppPage, object> pages, ShellStatusViewModel status, IThemeService? theme = null, WalkthroughViewModel? walkthrough = null)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(status);

        _navigation = navigation;
        _pages = pages;
        _theme = theme;
        Status = status;
        Walkthrough = walkthrough;
        Steps = [.. AppSteps.Workflow.Select(step => new StepViewModel(step))];
        Tool = new StepViewModel(AppStep.ModelsGpu);
        _styleTrackers = [.. AppSteps.PagesOf(AppStep.Style).Select(p => pages.GetValueOrDefault(p)).OfType<IUnsavedChangesTracker>()];
        foreach (var tracker in _styleTrackers.OfType<INotifyPropertyChanged>())
        {
            tracker.PropertyChanged += OnTrackerChanged;
        }

        _package = pages.GetValueOrDefault(AppPage.Package) as IPackageBuildState;
        if (_package is not null)
        {
            _package.PropertyChanged += OnPackageChanged;
        }

        status.StatusChanged += (_, _) => UpdateSteps();
        status.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellStatusViewModel.IsForging))
            {
                OnPropertyChanged(nameof(ShowForgingBanner));
            }
        };
        if (theme is not null)
        {
            theme.Changed += (_, _) => RaiseThemeChanged();
        }

        CurrentPage = pages.TryGetValue(AppSteps.WorkspaceOf(navigation.Current), out var first) ? first : pages[navigation.Current];
        ShowPage(navigation.Current);
        navigation.Navigated += (_, page) => ShowPage(page);
        UpdateSteps();
        if (walkthrough is not null)
        {
            // Reads app.db; the banner stays hidden until it knows whether the walkthrough was dismissed.
            _ = walkthrough.LoadAsync();
        }
    }

    /// <summary>Gets the shell status.</summary>
    public ShellStatusViewModel Status { get; }

    /// <summary>Gets the first-run walkthrough banner, or <see langword="null"/>.</summary>
    public WalkthroughViewModel? Walkthrough { get; }

    /// <summary>Gets the numbered workflow steps.</summary>
    public IReadOnlyList<StepViewModel> Steps { get; }

    /// <summary>Gets the Models &amp; GPU tool entry.</summary>
    public StepViewModel Tool { get; }

    /// <summary>Gets the current step.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowForgingBanner))]
    public partial AppStep CurrentStep { get; private set; }

    /// <summary>Gets the current page's view model.</summary>
    [ObservableProperty]
    public partial object CurrentPage { get; private set; }

    /// <summary>Gets the tabs of the current step (empty when it hosts one page).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTabs))]
    public partial IReadOnlyList<PageTab> Tabs { get; private set; } = [];

    /// <summary>Gets a value indicating whether the current step shows tabs.</summary>
    public bool HasTabs => Tabs.Count > 1;

    /// <summary>Gets or sets the selected tab; selecting one shows its page.</summary>
    [ObservableProperty]
    public partial PageTab? SelectedTab { get; set; }

    /// <summary>Gets a value indicating whether the forging lock banner is shown (a run is active and the step has locked actions).</summary>
    public bool ShowForgingBanner => Status.IsForging && CurrentStep is AppStep.Project or AppStep.Style;

    /// <summary>Gets the forging lock banner's text.</summary>
    public string ForgingLockReason { get; } = StepStatusRules.ForgingLockReason;

    /// <summary>Gets a value indicating whether the theme menu is available.</summary>
    public bool HasThemeSwitch => _theme is not null;

    /// <summary>Gets a value indicating whether the theme follows the OS.</summary>
    public bool IsThemeSystem => _theme?.Current == ThemePreference.System;

    /// <summary>Gets a value indicating whether the theme is forced light.</summary>
    public bool IsThemeLight => _theme?.Current == ThemePreference.Light;

    /// <summary>Gets a value indicating whether the theme is forced dark.</summary>
    public bool IsThemeDark => _theme?.Current == ThemePreference.Dark;

    /// <summary>Shows a step: the page last shown in it, or its first page.</summary>
    /// <param name="step">The step.</param>
    /// <returns><see langword="true"/> when the step is now shown.</returns>
    [RelayCommand]
    public Task<bool> GoToStepAsync(AppStep step) =>
        _navigation.NavigateToAsync(_lastPageOfStep.TryGetValue(step, out var page) ? page : AppSteps.PagesOf(step)[0]);

    /// <summary>Shows a workflow step by its 1-based number (Ctrl+1…4).</summary>
    /// <param name="number">The number as text (a key binding parameter).</param>
    /// <returns>A task that completes when the step is shown or the user chose to stay.</returns>
    [RelayCommand]
    public Task GoToStepNumberAsync(string? number) =>
        int.TryParse(number, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= AppSteps.Workflow.Count
            ? GoToStepAsync(AppSteps.Workflow[n - 1])
            : Task.CompletedTask;

    /// <summary>Sets the theme.</summary>
    /// <param name="preference">The preference.</param>
    /// <returns>A task that completes when it is stored.</returns>
    [RelayCommand]
    public Task SetThemeAsync(ThemePreference preference) => _theme?.SetAsync(preference) ?? Task.CompletedTask;

    /// <summary>Runs a page shortcut (Ctrl+Enter, Space, Ctrl+S) on the current page.</summary>
    /// <param name="shortcut">The shortcut.</param>
    /// <returns><see langword="true"/> when the current page ran it.</returns>
    public bool InvokeShortcut(PageShortcut shortcut) => CurrentPage is IPageShortcuts page && page.TryInvoke(shortcut);

    /// <summary>Recomputes every step's status (also called when Rules or Compare report unsaved changes).</summary>
    internal void UpdateSteps()
    {
        var snapshot = Status.Snapshot(_styleTrackers.Any(t => t.HasUnsavedChanges)) with
        {
            PackageBuilding = _package?.IsBuilding == true,
            PackageBuilt = _package?.IsBuilt == true,
        };
        foreach (var step in Steps)
        {
            step.State = StepStatusRules.Compute(step.Step, snapshot);
        }

        Tool.State = StepStatusRules.Compute(AppStep.ModelsGpu, snapshot);
    }

    partial void OnSelectedTabChanged(PageTab? value)
    {
        if (!_syncingTab && value is not null && value.Page != _navigation.Current)
        {
            _navigation.NavigateTo(value.Page);
        }
    }

    private void ShowPage(AppPage page)
    {
        var step = AppSteps.StepOf(page);
        _lastPageOfStep[step] = page;
        CurrentStep = step;

        // Rules, Compare, Run and Queue live inside their step's workspace: navigating to one shows the workspace.
        CurrentPage = _pages.TryGetValue(AppSteps.WorkspaceOf(page), out var workspace) ? workspace : _pages[page];
        var pagesOfStep = AppSteps.PagesOf(step);
        _syncingTab = true;
        try
        {
            if (Tabs.Count == 0 || AppSteps.StepOf(Tabs[0].Page) != step)
            {
                Tabs = [.. pagesOfStep.Select(p => new PageTab(p, AppSteps.TabTitleOf(p)))];
            }

            SelectedTab = Tabs.FirstOrDefault(t => t.Page == page);
        }
        finally
        {
            _syncingTab = false;
        }

        foreach (var entry in Steps.Append(Tool))
        {
            entry.IsCurrent = entry.Step == step;
        }
    }

    private void OnTrackerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IUnsavedChangesTracker.HasUnsavedChanges))
        {
            UpdateSteps();
        }
    }

    private void OnPackageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IPackageBuildState.IsBuilding) or nameof(IPackageBuildState.IsBuilt))
        {
            UpdateSteps();
        }
    }

    private void RaiseThemeChanged()
    {
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
    }
}
