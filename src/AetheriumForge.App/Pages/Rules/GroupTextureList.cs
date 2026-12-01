using System.Collections.ObjectModel;
using System.Globalization;
using AetheriumForge.Core.Jobs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetheriumForge.App.Pages.Rules;

/// <summary>One texture in a group's expandable list: a diffuse (with its paired normal map) or an unpaired texture.</summary>
/// <param name="Job">The job.</param>
/// <param name="Normal">Its paired normal map, or <see langword="null"/>.</param>
public sealed record GroupTextureItem(JobRecord Job, JobRecord? Normal)
{
    /// <summary>Gets the file name.</summary>
    public string Name => Path.GetFileName(Job.Path);

    /// <summary>Gets the full path and pairing, for the tooltip.</summary>
    public string ToolTip => Normal is null ? Job.Path : $"{Job.Path}\n+ {Path.GetFileName(Normal.Path)}";

    /// <summary>Gets a short marker for a paired normal map, or an empty string.</summary>
    public string PairMarker => Normal is null ? string.Empty : "+ _n";
}

/// <summary>
/// The textures of one group in the Style list, loaded when the group is expanded and shown <see cref="PageSize"/> at a time.
/// Clicking a texture previews it.
/// </summary>
public sealed partial class GroupTextureList : ObservableObject
{
    /// <summary>How many textures are added per page ("Load more").</summary>
    public const int PageSize = 100;

    private readonly Func<CancellationToken, Task<IReadOnlyList<(JobRecord Primary, JobRecord? Normal)>>> _load;
    private readonly Action<GroupTextureItem> _preview;
    private IReadOnlyList<(JobRecord Primary, JobRecord? Normal)> _all = [];
    private bool _loaded;

    /// <summary>Initializes a new instance of the <see cref="GroupTextureList"/> class.</summary>
    /// <param name="load">Reads the group's textures, paired (normal maps attached to their diffuse).</param>
    /// <param name="preview">Previews a picked texture.</param>
    public GroupTextureList(Func<CancellationToken, Task<IReadOnlyList<(JobRecord Primary, JobRecord? Normal)>>> load, Action<GroupTextureItem> preview)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(preview);
        _load = load;
        _preview = preview;
    }

    /// <summary>Gets the textures shown so far.</summary>
    public ObservableCollection<GroupTextureItem> Items { get; } = [];

    /// <summary>Gets or sets a value indicating whether the list is expanded (the first expand loads it).</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>Gets a value indicating whether the textures are being read.</summary>
    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>Gets the status line: how many are shown, or why none.</summary>
    [ObservableProperty]
    public partial string? Summary { get; private set; }

    /// <summary>Gets or sets the picked texture; picking one previews it.</summary>
    [ObservableProperty]
    public partial GroupTextureItem? SelectedItem { get; set; }

    /// <summary>Gets a value indicating whether more textures than shown exist.</summary>
    public bool HasMore => Items.Count < _all.Count;

    /// <summary>Gets the "Load more" label.</summary>
    public string LoadMoreText => string.Create(CultureInfo.CurrentCulture, $"Load {Math.Min(PageSize, _all.Count - Items.Count):N0} more");

    /// <summary>Forgets the loaded textures (after Apply or a rescan); the next expand reads them again.</summary>
    public void Invalidate()
    {
        _loaded = false;
        _all = [];
        Items.Clear();
        Summary = null;
        RaiseMore();
        if (IsExpanded)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Reads the group's textures and shows the first page.</summary>
    /// <returns>A task that completes when the first page is shown.</returns>
    public async Task LoadAsync()
    {
        if (_loaded || IsLoading)
        {
            return;
        }

        IsLoading = true;
        try
        {
            _all = await _load(CancellationToken.None);
            _loaded = true;
            Items.Clear();
            ShowNextPage();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Summary = $"The textures could not be read: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Shows the next <see cref="PageSize"/> textures.</summary>
    [RelayCommand]
    public void LoadMore() => ShowNextPage();

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            _ = LoadAsync();
        }
    }

    partial void OnSelectedItemChanged(GroupTextureItem? value)
    {
        if (value is not null)
        {
            _preview(value);
        }
    }

    private void ShowNextPage()
    {
        foreach (var (primary, normal) in _all.Skip(Items.Count).Take(PageSize))
        {
            Items.Add(new GroupTextureItem(primary, normal));
        }

        Summary = _all.Count == 0
            ? "No textures (apply the group, or rescan)."
            : string.Create(CultureInfo.CurrentCulture, $"{Items.Count:N0} of {_all.Count:N0} textures");
        RaiseMore();
    }

    private void RaiseMore()
    {
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(LoadMoreText));
    }
}
