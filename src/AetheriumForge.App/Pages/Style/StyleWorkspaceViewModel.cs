using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AetheriumForge.App.Pages.Compare;
using AetheriumForge.App.Pages.Rules;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetheriumForge.App.Pages.Style;

/// <summary>The tabs of the Style workspace's right panel.</summary>
public enum StyleTab
{
    /// <summary>Which textures a group takes: patterns, source size range, kinds.</summary>
    Matching,

    /// <summary>What a group produces: model, largest size, scale.</summary>
    Output,

    /// <summary>How a group looks: the §8 sliders, scopes and presets.</summary>
    Look,
}

/// <summary>What the Style preview shows (M9d).</summary>
public enum StylePreviewMode
{
    /// <summary>The 2D texture view: channel views, Lit 2D, zoom and pan.</summary>
    Texture,

    /// <summary>The 3D mesh view: the texture on the meshes that use it, with lighting.</summary>
    Mesh,
}

/// <summary>The fix the blocked-Apply banner offers.</summary>
public enum ApplyBlockedFix
{
    /// <summary>No fix button.</summary>
    None,

    /// <summary>A run is active: open Forge (pause or stop it there).</summary>
    OpenForge,

    /// <summary>A group value is invalid: select the group with the problem.</summary>
    ShowProblem,

    /// <summary>No project is open: open step 1 (Project).</summary>
    OpenProject,
}

/// <summary>
/// The Style workspace (IMPLEMENTATION_GUIDE §14 "2 · Style"): one page over the Rules editor (<see cref="RulesViewModel"/>: groups,
/// matching and output) and the Compare preview and Look panel (<see cref="CompareViewModel"/>). Every group setting is edited here, and one
/// action bar applies or reverts all of it.
/// </summary>
/// <remarks>
/// <para><b>Apply</b> saves the group edits first (Rules asks before finished textures change and before mass skips), then every look scope
/// with unsaved changes (Compare asks once before re-queueing the finished textures they affect), then reloads both so they show what the
/// project holds. A failed or cancelled rules apply stops before the looks.</para>
/// <para><b>Relief</b> (normal strength) is a Look control here; the Rules editor's own field is hidden and its Apply keeps the stored relief
/// (<see cref="RulesViewModel.LookOwnsNormalStrength"/>).</para>
/// </remarks>
public sealed partial class StyleWorkspaceViewModel : ObservableObject, IUnsavedChangesTracker, IPageShortcuts
{
    /// <summary>The note shown when the selected group is not in the stored rules yet (added or renamed, not applied).</summary>
    public const string UnappliedGroupNote = "This group is not applied yet, so it has no textures to preview. Apply to preview it.";

    private readonly IStyleSelection? _selection;
    private readonly ICompareDialogs? _dialogs;
    private readonly INavigationService? _navigation;
    private RuleGroupViewModel? _watchedGroup;
    private bool _syncing;
    private bool _revertingSelection;
    private bool _confirmingSwitch;
    private CompareSampleViewModel? _pendingSearchResult;

    /// <summary>Initializes a new instance of the <see cref="StyleWorkspaceViewModel"/> class.</summary>
    /// <param name="rules">The group editor.</param>
    /// <param name="compare">The preview and Look panel.</param>
    /// <param name="selection">The group shown in the preview, shared with <paramref name="compare"/>; <see langword="null"/> drives it directly.</param>
    /// <param name="dialogs">Asks before a group switch drops unsaved Group-scope look edits; <see langword="null"/> never asks.</param>
    /// <param name="navigation">Opens the pages the blocked-Apply fixes point to; <see langword="null"/> hides those fixes.</param>
    /// <param name="previewGpu">The preview's GPU sessions, released when the user leaves Style; <see langword="null"/> releases nothing.</param>
    /// <param name="mesh">The 3D mesh preview (M9d); <see langword="null"/> offers only the 2D texture view.</param>
    public StyleWorkspaceViewModel(
        RulesViewModel rules,
        CompareViewModel compare,
        IStyleSelection? selection = null,
        ICompareDialogs? dialogs = null,
        INavigationService? navigation = null,
        IGpuSessionOwner? previewGpu = null,
        MeshPreviewViewModel? mesh = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(compare);

        Rules = rules;
        Compare = compare;
        Mesh = mesh;
        if (mesh is not null)
        {
            mesh.ShowTextureRequested = () => PreviewMode = StylePreviewMode.Texture;
            mesh.TexturePath = compare.SelectedSample?.Job.Path;
            mesh.IsRunActive = compare.IsRunActive;
        }

        _selection = selection;
        _dialogs = dialogs;
        _navigation = navigation;
        rules.LookOwnsNormalStrength = true;

        rules.PropertyChanged += OnRulesChanged;
        compare.Look.PropertyChanged += OnLookChanged;
        compare.PropertyChanged += OnCompareChanged;
        compare.SearchGroupSwitchHandler = OnSearchResultInOtherGroup;
        compare.Groups.CollectionChanged += (_, _) => SyncPreviewGroup();
        rules.Groups.CollectionChanged += (_, _) => AttachTextureLists();
        rules.PropertyChanged += (_, e) =>
        {
            // Rules messages (import, export, reset, apply) show in the action bar's status line, not as a banner above the page.
            if (e.PropertyName == nameof(RulesViewModel.StatusMessage) && !IsApplying && rules.StatusMessage is { } message)
            {
                StatusMessage = message;
            }
        };
        AttachTextureLists();
        WatchSelectedGroup();
        SyncPreviewGroup();

        if (navigation is not null && previewGpu is not null)
        {
            // Leaving Style frees the preview's video memory at once; the idle timeout covers staying on the page.
            navigation.Navigated += (_, page) =>
            {
                if (AppSteps.WorkspaceOf(page) != AppPage.Style && previewGpu.HoldsGpuSessions)
                {
                    _ = previewGpu.ReleaseGpuSessionsAsync(CancellationToken.None);
                }
            };
        }

        if (navigation is not null)
        {
            // Opening Style with a project shows a sample at once instead of an empty preview.
            navigation.Navigated += (_, page) =>
            {
                if (AppSteps.WorkspaceOf(page) == AppPage.Style)
                {
                    _ = compare.EnsureSampleAsync();
                }
            };
        }
    }

    /// <summary>Gets or sets how long a status message stays in the action bar before it hides itself.</summary>
    public TimeSpan StatusAutoHide { get; set; } = TimeSpan.FromSeconds(12);

    /// <summary>Gets or sets the clock of <see cref="StatusAutoHide"/> (tests use a fake one).</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Gets the group editor (left list, Matching and Output tabs).</summary>
    public RulesViewModel Rules { get; }

    /// <summary>Gets the preview and the Look panel.</summary>
    public CompareViewModel Compare { get; }

    /// <summary>Gets the 3D mesh preview, or <see langword="null"/> when only the 2D view is offered.</summary>
    public MeshPreviewViewModel? Mesh { get; }

    /// <summary>Gets a value indicating whether the 3D mesh view is offered.</summary>
    public bool HasMeshPreview => Mesh is not null;

    /// <summary>Gets or sets what the preview shows: the 2D texture view or the 3D mesh view. Both keep the before/after split.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMeshMode), nameof(IsTextureMode), nameof(PreviewModeIndex))]
    public partial StylePreviewMode PreviewMode { get; set; } = StylePreviewMode.Texture;

    /// <summary>Gets a value indicating whether the 3D mesh view is shown.</summary>
    public bool IsMeshMode => PreviewMode == StylePreviewMode.Mesh && Mesh is not null;

    /// <summary>Gets a value indicating whether the 2D texture view is shown.</summary>
    public bool IsTextureMode => !IsMeshMode;

    /// <summary>Gets or sets the preview mode as an index (0 = 2D texture, 1 = 3D mesh) for the mode switch.</summary>
    public int PreviewModeIndex
    {
        get => IsMeshMode ? 1 : 0;
        set => PreviewMode = value == 1 && Mesh is not null ? StylePreviewMode.Mesh : StylePreviewMode.Texture;
    }

    /// <summary>Gets or sets the text of the one search box (finished texture paths and mesh names).</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets the search box's placeholder.</summary>
    public string SearchPlaceholder => Mesh is null ? "Find a finished texture" : "Find a texture or a mesh";

    /// <summary>Gets the results of the last search: finished textures and meshes (meshes first in the 3D view).</summary>
    public ObservableCollection<StyleSearchResult> SearchResults { get; } = [];

    /// <summary>Gets or sets the picked search result: a texture shows in the preview, a mesh switches to the 3D view and shows it.</summary>
    [ObservableProperty]
    public partial StyleSearchResult? SelectedSearchResult { get; set; }

    /// <summary>Gets the right panel's tabs.</summary>
    public IReadOnlyList<StyleTab> Tabs { get; } = Enum.GetValues<StyleTab>();

    /// <summary>Gets or sets the right panel's tab.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTabIndex))]
    public partial StyleTab SelectedTab { get; set; } = StyleTab.Matching;

    /// <summary>Gets or sets the right panel's tab as an index (the view's tab control).</summary>
    public int SelectedTabIndex
    {
        get => (int)SelectedTab;
        set => SelectedTab = Enum.IsDefined((StyleTab)value) ? (StyleTab)value : StyleTab.Matching;
    }

    /// <summary>Gets a value indicating whether Apply or a reload is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(RevertCommand))]
    public partial bool IsApplying { get; private set; }

    /// <summary>
    /// Gets the result of the last Apply, Revert or rules action, or <see langword="null"/>. It shows in the action bar (no layout shift),
    /// can be dismissed and hides itself after <see cref="StatusAutoHide"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string? StatusMessage { get; private set; }

    /// <summary>Gets a value indicating whether <see cref="StatusMessage"/> is shown.</summary>
    public bool HasStatusMessage => StatusMessage is not null;

    /// <summary>Hides the status message.</summary>
    [RelayCommand]
    public void DismissStatus() => StatusMessage = null;

    /// <summary>Gets a value indicating whether the group edits differ from the project.</summary>
    public bool HasGroupChanges => Rules.IsDirty;

    /// <summary>Gets a value indicating whether a look scope differs from the project.</summary>
    public bool HasLookChanges => Compare.Look.IsDirty;

    /// <inheritdoc />
    public bool HasUnsavedChanges => HasGroupChanges || HasLookChanges;

    /// <summary>Gets the unsaved-changes indicator text, or an empty string when everything is applied.</summary>
    public string UnsavedText => (HasGroupChanges, HasLookChanges) switch
    {
        (true, true) => "● Unsaved group and look changes",
        (true, false) => "● Unsaved group changes",
        (false, true) => "● Unsaved look changes",
        _ => string.Empty,
    };

    /// <inheritdoc />
    public string UnsavedChangesDescription => (HasGroupChanges, HasLookChanges) switch
    {
        (true, true) => "Style: group and look edits not applied yet",
        (true, false) => "Style: group edits not applied yet",
        _ => "Style: look edits not applied yet",
    };

    /// <summary>Gets why Apply is unavailable while there are changes, or <see langword="null"/>.</summary>
    public string? ApplyBlockedReason =>
        !HasUnsavedChanges ? null
        : Rules.IsRunActive ? "Apply is locked while forging."
        : HasGroupChanges && Rules.ValidationError is { } error ? error
        : HasGroupChanges && !Rules.HasProject ? "Open or scan a project first."
        : null;

    /// <summary>
    /// Gets a value indicating whether the blocked-Apply banner shows. A run lock does not get a banner: the shell's forging notice is the
    /// page's one run-state notice, and the disabled Apply explains itself in its tooltip (<see cref="ApplyToolTip"/>).
    /// </summary>
    public bool ShowApplyBlockedBanner => ApplyBlockedReason is not null && !Rules.IsRunActive;

    /// <summary>Gets the Apply button's tooltip: what it does, or why it is disabled.</summary>
    public string ApplyToolTip => ApplyBlockedReason is { } reason
        ? $"Apply is unavailable: {reason}"
        : "Save the groups and looks to the project (Ctrl+S). You are asked before finished textures change.";

    /// <summary>Gets the fix the blocked-Apply banner offers.</summary>
    public ApplyBlockedFix ApplyFix =>
        ApplyBlockedReason is null ? ApplyBlockedFix.None
        : Rules.IsRunActive ? (_navigation is null ? ApplyBlockedFix.None : ApplyBlockedFix.OpenForge)
        : HasGroupChanges && Rules.ValidationError is not null ? ApplyBlockedFix.ShowProblem
        : _navigation is null ? ApplyBlockedFix.None
        : ApplyBlockedFix.OpenProject;

    /// <summary>Gets the text of the blocked-Apply fix button.</summary>
    public string ApplyFixLabel => ApplyFix switch
    {
        ApplyBlockedFix.OpenForge => "Go to Forge",
        ApplyBlockedFix.ShowProblem => "Show the problem",
        ApplyBlockedFix.OpenProject => "Go to Project",
        _ => string.Empty,
    };

    /// <summary>Gets a value indicating whether the blocked-Apply banner shows a fix button.</summary>
    public bool HasApplyFix => ApplyFix != ApplyBlockedFix.None;

    /// <summary>Gets the note under the preview when the selected group cannot be previewed yet, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? PreviewNote { get; private set; }

    /// <summary>Gets a value indicating whether the previewed model differs from the edited group's model.</summary>
    public bool CanUsePreviewModel =>
        Rules.SelectedGroup is { } group && Compare.SelectedModel is { } model && !string.Equals(group.Model?.Trim(), model, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public void DiscardUnsavedChanges() => RevertAll();

    /// <summary>Applies the group edits, then the look edits; see the remarks of <see cref="StyleWorkspaceViewModel"/>.</summary>
    /// <returns>A task that completes when everything was applied, or the first step failed or was cancelled.</returns>
    [RelayCommand(CanExecute = nameof(CanApply))]
    public async Task ApplyAsync()
    {
        IsApplying = true;
        var messages = new List<string>(2);
        var rulesApplied = false;
        try
        {
            if (HasGroupChanges)
            {
                await Rules.ApplyCommand.ExecuteAsync(null);
                if (Rules.IsDirty)
                {
                    // Cancelled (a confirmation said no), locked by a run that just started, or failed: the looks wait.
                    StatusMessage = Rules.StatusMessage ?? "The group changes were not applied; the look changes are still unsaved.";
                    return;
                }

                messages.Add(Rules.StatusMessage ?? "Group changes applied.");
                rulesApplied = true;
            }

            var looksApplied = true;
            if (HasLookChanges)
            {
                looksApplied = await Compare.ApplyAllAsync();
                messages.Add(looksApplied ? Compare.Status : Compare.ErrorMessage ?? "The look changes were not applied.");
            }

            // Show what the project holds now: the saved looks and relief in the editor, new or renamed groups in the preview. A failed
            // look apply keeps the preview as it is, so its unsaved look edits survive for another try.
            await Rules.RefreshFromStoreAsync();
            if (looksApplied)
            {
                await Compare.RefreshAsync();
                SyncPreviewGroup();
            }
            else if (rulesApplied)
            {
                // The groups changed (models, new or renamed groups) but the looks did not save: reload only the preview's rules, so the
                // unsaved look edits stay for another try.
                await Compare.RefreshRulesAsync();
                SyncPreviewGroup();
            }

            StatusMessage = string.Join(" ", messages);
            InvalidateTextureLists();
            if (looksApplied || rulesApplied)
            {
                // Applied looks or models change what a preview upscale looks like: the 3D view upscales again on request.
                Mesh?.InvalidatePreviews();
            }
        }
        finally
        {
            IsApplying = false;
            RaiseUnsaved();
        }
    }

    /// <summary>Discards every unsaved group and look edit.</summary>
    [RelayCommand(CanExecute = nameof(CanRevert))]
    public void Revert()
    {
        RevertAll();
        StatusMessage = "Unsaved changes reverted.";
    }

    /// <summary>Runs the blocked-Apply banner's fix.</summary>
    [RelayCommand]
    public void FixApplyBlocked()
    {
        switch (ApplyFix)
        {
            case ApplyBlockedFix.OpenForge:
                _navigation?.NavigateTo(AppPage.Forge);
                break;
            case ApplyBlockedFix.OpenProject:
                _navigation?.NavigateTo(AppPage.Scan);
                break;
            case ApplyBlockedFix.ShowProblem:
                // A group's error shows on the Matching and Output tabs; a rule-wide problem (minimum size, exclusions) on Matching.
                if (Rules.Groups.FirstOrDefault(group => group.HasError) is { } broken)
                {
                    Rules.SelectedGroup = broken;
                }

                if (SelectedTab == StyleTab.Look || Rules.SelectedGroup is not { HasError: true })
                {
                    SelectedTab = StyleTab.Matching;
                }

                break;
        }
    }

    /// <inheritdoc />
    public bool TryInvoke(PageShortcut shortcut)
    {
        if (shortcut == PageShortcut.Apply && ApplyCommand.CanExecute(null))
        {
            ApplyCommand.Execute(null);
            return true;
        }

        return false;
    }

    /// <summary>Makes the model shown in the preview the edited group's model (applied with the other edits).</summary>
    [RelayCommand]
    public void UsePreviewModel()
    {
        if (Rules.SelectedGroup is { } group && Compare.SelectedModel is { } model)
        {
            group.Model = model;
            SelectedTab = StyleTab.Output;
            OnPropertyChanged(nameof(CanUsePreviewModel));
        }
    }

    /// <summary>Shows the 2D texture view.</summary>
    [RelayCommand]
    public void ShowTextureMode() => PreviewMode = StylePreviewMode.Texture;

    /// <summary>Shows the 3D mesh view.</summary>
    [RelayCommand]
    public void ShowMeshMode() => PreviewMode = Mesh is null ? StylePreviewMode.Texture : StylePreviewMode.Mesh;

    /// <summary>Searches finished textures by path and, when the 3D view is offered, meshes by name, in one list.</summary>
    /// <returns>A task that completes when the results are shown.</returns>
    [RelayCommand]
    public async Task SearchAsync()
    {
        var text = SearchText.Trim();
        Compare.SearchText = text;
        await Compare.SearchAsync();
        var textures = Compare.SearchResults.Select(StyleSearchResult.ForTexture).ToList();
        var meshes = Mesh is null || text.Length == 0
            ? []
            : (await Mesh.SearchMeshesAsync(text, CancellationToken.None)).Select(StyleSearchResult.ForMesh).ToList();

        SelectedSearchResult = null;
        SearchResults.Clear();
        foreach (var result in IsMeshMode ? meshes.Concat(textures) : textures.Concat(meshes))
        {
            SearchResults.Add(result);
        }

        if (Mesh is not null && Compare.ErrorMessage is null)
        {
            Compare.Status = textures.Count + meshes.Count == 0
                ? "No finished texture or mesh matches."
                : string.Create(CultureInfo.CurrentCulture, $"{textures.Count} finished texture(s) and {meshes.Count} mesh(es) match.");
        }
    }

    /// <summary>Moves a group (drag to reorder).</summary>
    /// <param name="from">The group's index.</param>
    /// <param name="to">The new index.</param>
    public void MoveGroup(int from, int to) => Rules.MoveGroup(from, to);

    private bool CanApply() => !IsApplying && HasUnsavedChanges && ApplyBlockedReason is null;

    partial void OnPreviewModeChanged(StylePreviewMode value)
    {
        if (Mesh is not null)
        {
            Mesh.IsActive = value == StylePreviewMode.Mesh;
        }
    }

    partial void OnSelectedSearchResultChanged(StyleSearchResult? value)
    {
        if (value?.Texture is { } texture)
        {
            Compare.SelectedSearchResult = texture;
        }
        else if (value?.Mesh is { } mesh && Mesh is not null)
        {
            PreviewMode = StylePreviewMode.Mesh;
            _ = Mesh.ShowMeshAsync(mesh);
        }
    }

    private CancellationTokenSource? _statusHide;

    partial void OnStatusMessageChanged(string? value)
    {
        _statusHide?.Cancel();
        _statusHide?.Dispose();
        _statusHide = null;
        if (value is null || StatusAutoHide <= TimeSpan.Zero)
        {
            return;
        }

        var hide = new CancellationTokenSource();
        _statusHide = hide;
        _ = HideStatusLaterAsync(value, hide.Token);
    }

    private async Task HideStatusLaterAsync(string message, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(StatusAutoHide, Clock, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer message (or a dismiss) replaced this one.
            return;
        }

        if (string.Equals(StatusMessage, message, StringComparison.Ordinal))
        {
            StatusMessage = null;
        }
    }

    /// <summary>Gives every group row its expandable texture list (loaded on first expand, 100 at a time).</summary>
    private void AttachTextureLists()
    {
        foreach (var group in Rules.Groups)
        {
            if (group.Textures is not null)
            {
                continue;
            }

            var row = group;
            group.Textures = new GroupTextureList(
                async ct =>
                {
                    // Only applied groups have textures; an added or renamed group shows none until Apply.
                    if (StoredGroup(row.Name.Trim()) is not { } stored)
                    {
                        return [];
                    }

                    var jobs = await Compare.GetGroupJobsAsync(stored, ct).ConfigureAwait(true);
                    return TexturePairs.Pair(jobs);
                },
                item => Compare.ShowJob(item.Job, item.Normal));
        }
    }

    private void InvalidateTextureLists()
    {
        foreach (var group in Rules.Groups)
        {
            group.Textures?.Invalidate();
        }
    }

    private bool CanRevert() => !IsApplying && HasUnsavedChanges;

    private void RevertAll()
    {
        if (Rules.IsDirty)
        {
            Rules.DiscardUnsavedChanges();
        }

        if (Compare.Look.IsDirty)
        {
            Compare.DiscardUnsavedChanges();
        }

        RaiseUnsaved();
    }

    private void OnRulesChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RulesViewModel.IsDirty):
            case nameof(RulesViewModel.ValidationError):
            case nameof(RulesViewModel.IsRunActive):
            case nameof(RulesViewModel.HasProject):
            case nameof(RulesViewModel.IsBusy):
                RaiseUnsaved();
                break;
            case nameof(RulesViewModel.SelectedGroup):
                var previous = _watchedGroup;
                WatchSelectedGroup();
                OnPropertyChanged(nameof(CanUsePreviewModel));
                if (!_revertingSelection && _dialogs is not null && SwitchDropsGroupLook())
                {
                    _ = ConfirmGroupSwitchAsync(previous, Rules.SelectedGroup);
                }
                else
                {
                    SyncPreviewGroup();
                }

                break;
        }
    }

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LookPanelViewModel.IsDirty))
        {
            RaiseUnsaved();
        }
    }

    private void OnCompareChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CompareViewModel.SelectedModel):
                OnPropertyChanged(nameof(CanUsePreviewModel));
                break;
            case nameof(CompareViewModel.SelectedSample) when Mesh is not null:
                // The texture the preview shows (group list, Preview random, search) is the texture whose meshes the 3D view lists.
                Mesh.TexturePath = Compare.SelectedSample?.Job.Path;
                break;
            case nameof(CompareViewModel.IsRunActive) when Mesh is not null:
                Mesh.IsRunActive = Compare.IsRunActive;
                break;
            case nameof(CompareViewModel.SelectedGroup) when !_syncing:
                // A search result from another group switched the preview: follow it in the list.
                if (Compare.SelectedGroup is { } name
                    && Rules.Groups.FirstOrDefault(g => string.Equals(g.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) is { } match
                    && !ReferenceEquals(match, Rules.SelectedGroup))
                {
                    Rules.SelectedGroup = match;
                }

                break;
        }
    }

    /// <summary>
    /// A search result from another group was picked in the preview. When the switch would drop unsaved Group-scope look edits, the list
    /// selects that group, which asks first (<see cref="ConfirmGroupSwitchAsync"/>); the result is shown only if the switch goes ahead.
    /// </summary>
    /// <param name="result">The picked search result.</param>
    /// <returns><see langword="true"/> when the workspace took over the switch.</returns>
    private bool OnSearchResultInOtherGroup(CompareSampleViewModel result)
    {
        if (_dialogs is null
            || result.Job.Group is not { } group
            || Rules.Groups.FirstOrDefault(g => string.Equals(g.Name.Trim(), group, StringComparison.OrdinalIgnoreCase)) is not { } match
            || ReferenceEquals(match, Rules.SelectedGroup)
            || !SwitchDropsGroupLook(match))
        {
            return false;
        }

        _pendingSearchResult = result;
        Rules.SelectedGroup = match;
        return true;
    }

    /// <summary>Shows the search result that waited for the group switch prompt, or forgets it when the switch did not happen.</summary>
    /// <param name="show">Whether the preview switched to the result's group.</param>
    private void CompletePendingSearchResult(bool show)
    {
        var pending = _pendingSearchResult;
        _pendingSearchResult = null;
        if (pending is null)
        {
            return;
        }

        if (show && string.Equals(pending.Job.Group, Compare.SelectedGroup, StringComparison.OrdinalIgnoreCase))
        {
            Compare.SelectedSample = pending;
        }
        else if (ReferenceEquals(Compare.SelectedSearchResult, pending))
        {
            // Not shown: clear the pick so the same result can be picked again.
            Compare.SelectedSearchResult = null;
        }
    }

    /// <summary>Gets whether showing the selected group in the preview would reload the Group look layer over unsaved Group-scope edits.</summary>
    private bool SwitchDropsGroupLook() => SwitchDropsGroupLook(Rules.SelectedGroup);

    /// <summary>Gets whether showing <paramref name="target"/> in the preview would reload the Group look layer over unsaved Group-scope edits.</summary>
    private bool SwitchDropsGroupLook(RuleGroupViewModel? target)
    {
        var stored = StoredGroup(target?.Name.Trim());
        return stored is not null
            && Compare.SelectedGroup is not null
            && !string.Equals(stored, Compare.SelectedGroup, StringComparison.Ordinal)
            && !Compare.Look.Working(LookScope.Group).Equals(Compare.Look.Saved(LookScope.Group));
    }

    /// <summary>Asks before a group switch drops unsaved Group-scope look edits; No keeps the previous group selected.</summary>
    private async Task ConfirmGroupSwitchAsync(RuleGroupViewModel? previous, RuleGroupViewModel? target)
    {
        var from = Compare.SelectedGroup;
        var to = target?.Name.Trim();
        var stayOn = previous is not null && Rules.Groups.Contains(previous)
            ? previous
            : Rules.Groups.FirstOrDefault(group => string.Equals(group.Name.Trim(), from, StringComparison.OrdinalIgnoreCase));
        if (stayOn is null || _confirmingSwitch)
        {
            // The edited group is gone from the list (deleted), so there is nothing to stay on; or a prompt is already open.
            SyncPreviewGroup();
            CompletePendingSearchResult(show: true);
            return;
        }

        _confirmingSwitch = true;
        var discard = false;
        var answered = false;
        try
        {
            if (SynchronizationContext.Current is not null)
            {
                // Let the list finish its selection change before a modal dialog runs a nested message loop.
                await Task.Yield();
            }

            discard = await _dialogs!.ConfirmAsync(
                "Unsaved look changes",
                $"The look edits for the group '{from}' are not applied yet. Showing '{to}' discards them.\n\nDiscard them and show '{to}'? Choose No to stay on '{from}' and apply them first.");
            answered = true;
        }
        catch (InvalidOperationException)
        {
            // The dialog could not be shown (for example the window is closing): keep the edits, as No does.
            discard = false;
            answered = true;
        }
        finally
        {
            _confirmingSwitch = false;
            if (!answered)
            {
                // Any other failure leaves the switch undecided: a waiting search result must not show up later.
                CompletePendingSearchResult(show: false);
            }
        }

        if (!ReferenceEquals(Rules.SelectedGroup, target))
        {
            // The selection moved on while the question was open.
            CompletePendingSearchResult(show: false);
            return;
        }

        if (discard)
        {
            SyncPreviewGroup();
            CompletePendingSearchResult(show: true);
            return;
        }

        CompletePendingSearchResult(show: false);

        _revertingSelection = true;
        try
        {
            Rules.SelectedGroup = stayOn;
        }
        finally
        {
            _revertingSelection = false;
        }

        SyncPreviewGroup();
    }

    private string? StoredGroup(string? name) =>
        name is null ? null : Compare.Groups.FirstOrDefault(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Follows the selected group's name (the preview and its note) and model ("Use for group").</summary>
    private void WatchSelectedGroup()
    {
        if (_watchedGroup is not null)
        {
            _watchedGroup.PropertyChanged -= OnSelectedGroupEdited;
        }

        _watchedGroup = Rules.SelectedGroup;
        if (_watchedGroup is not null)
        {
            _watchedGroup.PropertyChanged += OnSelectedGroupEdited;
        }
    }

    private void OnSelectedGroupEdited(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RuleGroupViewModel.Name))
        {
            SyncPreviewGroup();
        }
        else if (e.PropertyName == nameof(RuleGroupViewModel.Model))
        {
            OnPropertyChanged(nameof(CanUsePreviewModel));
        }
    }

    /// <summary>Shows the edited group in the preview when the project has it; otherwise explains why it cannot be previewed yet.</summary>
    private void SyncPreviewGroup()
    {
        var name = Rules.SelectedGroup?.Name.Trim();
        var stored = name is null ? null : Compare.Groups.FirstOrDefault(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
        PreviewNote = name is not null && stored is null && Compare.Groups.Count > 0 ? UnappliedGroupNote : null;
        if (stored is null || string.Equals(stored, Compare.SelectedGroup, StringComparison.Ordinal))
        {
            return;
        }

        _syncing = true;
        try
        {
            if (_selection is not null)
            {
                _selection.SelectedGroup = stored;
            }

            if (!string.Equals(stored, Compare.SelectedGroup, StringComparison.Ordinal))
            {
                Compare.SelectedGroup = stored;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RaiseUnsaved()
    {
        OnPropertyChanged(nameof(HasGroupChanges));
        OnPropertyChanged(nameof(HasLookChanges));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(UnsavedText));
        OnPropertyChanged(nameof(UnsavedChangesDescription));
        OnPropertyChanged(nameof(ApplyBlockedReason));
        OnPropertyChanged(nameof(ShowApplyBlockedBanner));
        OnPropertyChanged(nameof(ApplyToolTip));
        OnPropertyChanged(nameof(ApplyFix));
        OnPropertyChanged(nameof(ApplyFixLabel));
        OnPropertyChanged(nameof(HasApplyFix));
        ApplyCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
    }
}
