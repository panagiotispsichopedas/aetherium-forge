using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Lighting;
using AetheriumForge.Rendering.Textures;
using AetheriumForge.Rendering.Viewport;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Pages.Style;

/// <summary>The action button of the 3D preview's one notice.</summary>
public enum MeshNoticeAction
{
    /// <summary>No button.</summary>
    None,

    /// <summary>Build (or update) the project's mesh index.</summary>
    BuildIndex,

    /// <summary>Switch the preview to the 2D texture view.</summary>
    ShowTexture,

    /// <summary>Show the next mesh of the list.</summary>
    NextMesh,

    /// <summary>Upscale the textures of the shown mesh for a preview.</summary>
    Upscale,
}

/// <summary>What the "after" half of the 3D preview shows for the shown mesh.</summary>
public enum MeshAfterState
{
    /// <summary>No mesh is shown.</summary>
    None,

    /// <summary>Every drawn texture of the rules has a finished upscaled file.</summary>
    Finished,

    /// <summary>Some textures come from on-demand preview upscales (the rest are finished files, if any).</summary>
    Preview,

    /// <summary>Some textures are upscaled; others have no upscaled version yet.</summary>
    Partial,

    /// <summary>No texture of the mesh has an upscaled version yet: after looks like before.</summary>
    NotUpscaled,
}

/// <summary>One mesh in the 3D preview's mesh list.</summary>
public sealed class MeshListItem
{
    /// <summary>Initializes a new instance of the <see cref="MeshListItem"/> class.</summary>
    /// <param name="meshPath">The canonical mesh path.</param>
    /// <param name="origin">The archive or <c>loose</c>.</param>
    /// <param name="isVanilla">Whether the winning copy is vanilla.</param>
    /// <param name="detail">The slot the texture is bound to, or <see langword="null"/>.</param>
    public MeshListItem(string meshPath, string origin, bool isVanilla, string? detail)
    {
        ArgumentNullException.ThrowIfNull(meshPath);
        ArgumentNullException.ThrowIfNull(origin);

        MeshPath = meshPath;
        Origin = origin;
        IsVanilla = isVanilla;
        Detail = detail;
    }

    /// <summary>Gets the canonical mesh path.</summary>
    public string MeshPath { get; }

    /// <summary>Gets the archive the mesh comes from, or <c>loose</c>.</summary>
    public string Origin { get; }

    /// <summary>Gets a value indicating whether the winning copy is vanilla.</summary>
    public bool IsVanilla { get; }

    /// <summary>Gets the slot the texture is bound to, or <see langword="null"/>.</summary>
    public string? Detail { get; }

    /// <summary>Gets the file name.</summary>
    public string Name => Path.GetFileName(MeshPath);

    /// <summary>Gets the folder under <c>meshes\</c>, which tells meshes with the same file name apart.</summary>
    public string Folder
    {
        get
        {
            var folder = Path.GetDirectoryName(MeshPath) ?? string.Empty;
            return folder.StartsWith(MeshPaths.MeshesPrefix.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? folder[Math.Min(folder.Length, MeshPaths.MeshesPrefix.Length)..] : folder;
        }
    }

    /// <summary>Gets the list text: a star for vanilla meshes, the file name and its folder.</summary>
    public string Display => $"{(IsVanilla ? "★ " : string.Empty)}{Name}{(Folder.Length == 0 ? string.Empty : $"  ·  {Folder}")}";

    /// <summary>Gets the tooltip: path, origin and slot.</summary>
    public string ToolTip => Detail is null ? $"{MeshPath}\n{Origin}{(IsVanilla ? " (vanilla)" : string.Empty)}" : $"{MeshPath}\n{Origin}{(IsVanilla ? " (vanilla)" : string.Empty)} · {Detail}";

    /// <inheritdoc />
    public override string ToString() => Display;
}

/// <summary>
/// The Style page's 3D mesh preview (IMPLEMENTATION_GUIDE §M9d): for the texture the preview shows, the meshes that use it (vanilla first),
/// the picked mesh with its before/after textures, one notice with a fix (build the index, show 2D, next mesh, upscale), the on-demand
/// "Upscale this mesh's textures" action and the viewport's settings. The view hands <see cref="Mesh"/> and <see cref="PartTextures"/>
/// to the GL viewport; nothing here touches GL.
/// </summary>
/// <remarks>
/// "After" per texture: the project's finished output file, else an on-demand preview upscale made here, else the texture as it is.
/// Work runs only while <see cref="IsActive"/> (3D mode is shown); a texture picked meanwhile is loaded when 3D mode opens.
/// </remarks>
public sealed partial class MeshPreviewViewModel : ObservableObject
{
    /// <summary>The notice when no texture of the shown mesh has an upscaled version.</summary>
    public const string NotUpscaledNotice = "No upscaled version yet";

    /// <summary>The most meshes a name search returns.</summary>
    public const int SearchLimit = 50;

    private readonly IProjectMeshes _meshes;
    private readonly IMeshTextureUpscaler? _upscaler;
    private readonly ILogger _logger;
    private readonly Dictionary<string, RgbaImage> _previews = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _finished = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _listLoad;
    private CancellationTokenSource? _meshLoad;
    private bool _dirty = true;
    private bool _settingList;
    private string? _pinnedMesh;

    /// <summary>Initializes a new instance of the <see cref="MeshPreviewViewModel"/> class.</summary>
    /// <param name="meshes">The open project's meshes and mesh index.</param>
    /// <param name="upscaler">The on-demand preview upscaler; <see langword="null"/> hides the upscale action.</param>
    /// <param name="lightRigStore">Where the lighting panel keeps its rig and presets; <see langword="null"/> keeps them for the session only.</param>
    /// <param name="logger">Logger.</param>
    public MeshPreviewViewModel(IProjectMeshes meshes, IMeshTextureUpscaler? upscaler = null, ILightRigStore? lightRigStore = null, ILogger<MeshPreviewViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(meshes);

        _meshes = meshes;
        _upscaler = upscaler;
        LightRigStore = lightRigStore;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _meshes.PropertyChanged += OnIndexChanged;
    }

    /// <summary>Gets the project's mesh index (state and build progress).</summary>
    public IProjectMeshes Index => _meshes;

    /// <summary>Gets the lighting panel's store, or <see langword="null"/>.</summary>
    public ILightRigStore? LightRigStore { get; }

    /// <summary>Gets or sets what switches the Style preview to the 2D texture view (the workspace sets it).</summary>
    public Action? ShowTextureRequested { get; set; }

    /// <summary>Gets the meshes that use the shown texture (vanilla first), or the mesh picked from a search.</summary>
    public ObservableCollection<MeshListItem> Meshes { get; } = [];

    /// <summary>Gets or sets a value indicating whether the 3D view is shown; loading waits until it is.</summary>
    [ObservableProperty]
    public partial bool IsActive { get; set; }

    /// <summary>Gets or sets the texture whose meshes are listed (the texture the Style preview shows).</summary>
    [ObservableProperty]
    public partial string? TexturePath { get; set; }

    /// <summary>Gets or sets the mesh shown in the viewport.</summary>
    [ObservableProperty]
    public partial MeshListItem? SelectedMesh { get; set; }

    /// <summary>Gets the parsed mesh for the viewport, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpscaleCommand))]
    [NotifyPropertyChangedFor(nameof(HasMesh))]
    public partial PreviewMesh? Mesh { get; private set; }

    /// <summary>Gets a value indicating whether a mesh is shown.</summary>
    public bool HasMesh => Mesh is not null;

    /// <summary>Gets the per-part before/after texture sets for the viewport, or <see langword="null"/> (neutral textures).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PartTextureSets?>? PartTextures { get; private set; }

    /// <summary>Gets the list header ("3 meshes use barrel01.dds").</summary>
    [ObservableProperty]
    public partial string ListHeader { get; private set; } = "Meshes";

    /// <summary>Gets the 3D status line.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "Pick a texture (group list, Preview random or search) to see the meshes that use it.";

    /// <summary>Gets the text in the middle of an empty viewport, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; } = "Pick a texture or search for a mesh.";

    /// <summary>Gets the one notice of the 3D view, or <see langword="null"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    /// <summary>Gets the notice's action.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeActionLabel), nameof(HasNoticeAction))]
    public partial MeshNoticeAction NoticeAction { get; private set; }

    /// <summary>Gets a value indicating whether a notice shows.</summary>
    public bool HasNotice => Notice is not null;

    /// <summary>Gets a value indicating whether the notice has a button.</summary>
    public bool HasNoticeAction => NoticeAction != MeshNoticeAction.None;

    /// <summary>Gets the notice button's text.</summary>
    public string NoticeActionLabel => NoticeAction switch
    {
        MeshNoticeAction.BuildIndex => "Build the mesh index",
        MeshNoticeAction.ShowTexture => "Show in 2D",
        MeshNoticeAction.NextMesh => "Show the next mesh",
        MeshNoticeAction.Upscale => "Upscale this mesh's textures",
        _ => string.Empty,
    };

    /// <summary>Gets what the after half shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AfterText))]
    public partial MeshAfterState AfterState { get; private set; }

    /// <summary>Gets the after half's label.</summary>
    public string AfterText => AfterState switch
    {
        MeshAfterState.Finished => "After: finished upscale",
        MeshAfterState.Preview => "After: preview upscale",
        MeshAfterState.Partial => "After: partly upscaled",
        MeshAfterState.NotUpscaled => "After: not upscaled yet",
        _ => string.Empty,
    };

    /// <summary>Gets a value indicating whether a mesh or its list is loading.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpscaleCommand))]
    public partial bool IsLoading { get; private set; }

    /// <summary>Gets or sets a value indicating whether a forge run is active (the upscale action is locked).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpscaleCommand))]
    public partial bool IsRunActive { get; set; }

    /// <summary>Gets the upscale action's progress text, or <see langword="null"/> when it is not running.</summary>
    [ObservableProperty]
    public partial string? UpscaleText { get; private set; }

    /// <summary>Gets the upscale action's progress, 0 to 1.</summary>
    [ObservableProperty]
    public partial double UpscaleProgress { get; private set; }

    /// <summary>Gets a value indicating whether the upscale action can be offered at all.</summary>
    public bool HasUpscaler => _upscaler is not null;

    /// <summary>Gets the upscale button's tooltip: what it does, or why it is locked.</summary>
    public string UpscaleToolTip => IsRunActive || _upscaler is { IsAvailable: false }
        ? "Locked while forging: the run uses the GPU."
        : "Upscale only the textures this mesh uses (diffuse and normal maps in the project's rules), as a preview; finished textures are used as they are.";

    /// <summary>Gets or sets a value indicating whether a left drag turns the object (true) or orbits the camera (false).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DragModeIndex))]
    public partial bool RotateObject { get; set; } = true;

    /// <summary>Gets the drag modes for the toolbar.</summary>
    public IReadOnlyList<string> DragModes { get; } = ["Turn object", "Orbit camera"];

    /// <summary>Gets or sets the drag mode as an index into <see cref="DragModes"/>.</summary>
    public int DragModeIndex
    {
        get => RotateObject ? 0 : 1;
        set => RotateObject = value != 1;
    }

    /// <summary>Gets or sets a value indicating whether normal maps are read green up (Skyrim's are green down).</summary>
    [ObservableProperty]
    public partial bool NormalGreenUp { get; set; }

    /// <summary>Gets or sets a value indicating whether the NIF tangent arrays are swapped (Skyrim's are).</summary>
    [ObservableProperty]
    public partial bool NifTangentsSwapped { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether <c>_msn</c> maps use Skyrim's channel order (X=R, Y=B, Z=G).</summary>
    [ObservableProperty]
    public partial bool ModelSpaceSkyrimOrder { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether back faces of one-sided parts are culled.</summary>
    [ObservableProperty]
    public partial bool CullBackFaces { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the corner light-direction indicator shows.</summary>
    [ObservableProperty]
    public partial bool ShowLightIndicator { get; set; } = true;

    /// <summary>Gets the on-demand preview upscales by canonical texture path (tests read it).</summary>
    internal IReadOnlyDictionary<string, RgbaImage> Previews => _previews;

    /// <summary>Gets the task of the last list or mesh load (tests wait for it).</summary>
    internal Task LastLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Starts a build of the project's mesh index.</summary>
    [RelayCommand]
    public void BuildIndex()
    {
        _meshes.StartBuild();
        SetNotice("Building the mesh index… progress is in the status bar.", MeshNoticeAction.None);
    }

    /// <summary>Runs the notice's action.</summary>
    [RelayCommand]
    public void RunNoticeAction()
    {
        switch (NoticeAction)
        {
            case MeshNoticeAction.BuildIndex:
                BuildIndex();
                break;
            case MeshNoticeAction.ShowTexture:
                ShowTextureRequested?.Invoke();
                break;
            case MeshNoticeAction.NextMesh:
                NextMesh();
                break;
            case MeshNoticeAction.Upscale:
                if (UpscaleCommand.CanExecute(null))
                {
                    UpscaleCommand.Execute(null);
                }
                else
                {
                    Status = UpscaleToolTip;
                }

                break;
        }
    }

    /// <summary>Shows a lighting store failure (presets or the last rig could not be loaded or saved) in the 3D status line.</summary>
    /// <param name="message">The message.</param>
    public void ReportLightingError(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        LogLightingError(_logger, message);
        Status = message;
    }

    /// <summary>Shows the mesh after the selected one in the list.</summary>
    [RelayCommand]
    public void NextMesh()
    {
        var index = SelectedMesh is null ? -1 : Meshes.IndexOf(SelectedMesh);
        if (index + 1 < Meshes.Count)
        {
            SelectedMesh = Meshes[index + 1];
        }
    }

    /// <summary>Finds indexed meshes by name for the Style search box.</summary>
    /// <param name="text">The search text.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>The meshes (none when the project has no index).</returns>
    public async Task<IReadOnlyList<MeshEntry>> SearchMeshesAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_meshes.State is MeshIndexState.NoProject || string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        try
        {
            return await _meshes.SearchMeshesAsync(text, SearchLimit, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            LogFailed(_logger, ex, "Mesh search");
            return [];
        }
    }

    /// <summary>Shows one mesh picked by name (a search result), without a texture.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>A task that completes when the mesh is shown.</returns>
    public Task ShowMeshAsync(MeshEntry mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        _pinnedMesh = mesh.MeshPath;
        _settingList = true;
        try
        {
            TexturePath = null;
            Meshes.Clear();
            Meshes.Add(new MeshListItem(mesh.MeshPath, mesh.Origin, mesh.IsVanilla, mesh.IsLegacy ? "Skyrim LE mesh" : null));
            ListHeader = "Mesh from the search";
            SelectedMesh = Meshes[0];
        }
        finally
        {
            _settingList = false;
        }

        _dirty = false;
        LastLoad = LoadSelectedMeshAsync();
        return LastLoad;
    }

    /// <summary>Drops the on-demand preview upscales (the looks changed) and reloads the shown mesh's textures.</summary>
    public void InvalidatePreviews()
    {
        if (_previews.Count == 0)
        {
            return;
        }

        _previews.Clear();
        if (Mesh is not null && IsActive)
        {
            LastLoad = LoadTexturesAsync(Mesh, _meshLoad?.Token ?? CancellationToken.None);
        }
    }

    /// <summary>Reloads the list for the current texture now (3D mode opened, or the index finished building).</summary>
    /// <returns>A task that completes when the list and the first mesh are loaded.</returns>
    public Task ReloadAsync()
    {
        _dirty = false;
        LastLoad = _pinnedMesh is not null && TexturePath is null ? LoadSelectedMeshAsync() : LoadListAsync();
        return LastLoad;
    }

    /// <summary>Upscales the shown mesh's textures that have no finished file yet and shows them as "after".</summary>
    /// <param name="cancellationToken">Cancels the batch (the Cancel button).</param>
    /// <returns>A task that completes when the batch is done, cancelled or blocked.</returns>
    [RelayCommand(CanExecute = nameof(CanUpscale), IncludeCancelCommand = true)]
    public async Task UpscaleAsync(CancellationToken cancellationToken)
    {
        if (Mesh is not { } mesh || _upscaler is not { } upscaler)
        {
            return;
        }

        var paths = DrawnTextures(mesh);
        IReadOnlyList<JobRecord> jobs;
        try
        {
            jobs = await _meshes.FindJobsAsync(paths, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            LogFailed(_logger, ex, "Reading the mesh's jobs");
            SetNotice($"Could not read the project's textures: {ex.Message}", MeshNoticeAction.None);
            return;
        }

        if (jobs.Count == 0)
        {
            SetNotice("This mesh's textures are not in the project's rules, so there is nothing to upscale.", MeshNoticeAction.None);
            return;
        }

        var todo = jobs
            .GroupBy(job => MeshPaths.CanonicalTexture(job.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Where(job => !_finished.Contains(MeshPaths.CanonicalTexture(job.Path)) && !_previews.ContainsKey(MeshPaths.CanonicalTexture(job.Path)))
            .ToList();
        if (todo.Count == 0)
        {
            Status = "Every texture of this mesh in the rules already has an upscaled version.";
            return;
        }

        SetNotice(null, MeshNoticeAction.None);
        var done = 0;
        string? blocked = null;
        UpscaleProgress = 0;
        try
        {
            for (var index = 0; index < todo.Count; index++)
            {
                var job = todo[index];
                var name = Path.GetFileName(job.Path);
                UpscaleText = string.Create(CultureInfo.CurrentCulture, $"Upscaling {index + 1} of {todo.Count}: {name}");
                var step = index;
                var progress = new Progress<double>(value => UpscaleProgress = (step + Math.Clamp(value, 0, 1)) / todo.Count);
                var result = await upscaler.UpscaleAsync(job, progress, cancellationToken);
                if (result.Image is not { } image)
                {
                    blocked = result.UnavailableReason ?? "The upscale is not available now.";
                    break;
                }

                _previews[MeshPaths.CanonicalTexture(job.Path)] = image;
                done++;
                UpscaleProgress = (double)(index + 1) / todo.Count;
            }

            Status = blocked is null
                ? string.Create(CultureInfo.CurrentCulture, $"Upscaled {done} texture(s) of {Path.GetFileName(mesh.SourcePath)} as a preview.")
                : string.Create(CultureInfo.CurrentCulture, $"Upscaled {done} of {todo.Count} texture(s); stopped: {blocked}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = string.Create(CultureInfo.CurrentCulture, $"Upscale cancelled; {done} of {todo.Count} texture(s) done.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or Core.Imaging.TexconvException or KeyNotFoundException)
        {
            LogFailed(_logger, ex, "Upscaling the mesh's textures");
            blocked = ex.Message;
            Status = $"The upscale failed: {ex.Message}";
        }
        finally
        {
            UpscaleText = null;
            UpscaleProgress = 0;
            await ReleaseGpuAsync(upscaler);
        }

        if (done > 0 && ReferenceEquals(Mesh, mesh))
        {
            await LoadTexturesAsync(mesh, _meshLoad?.Token ?? CancellationToken.None);
        }

        if (blocked is not null)
        {
            SetNotice(blocked, MeshNoticeAction.None);
        }
    }

    /// <summary>Gets the canonical diffuse and normal map paths the mesh draws.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>The paths, each once.</returns>
    internal static IReadOnlyCollection<string> DrawnTextures(PreviewMesh mesh) =>
        mesh.Parts
            .SelectMany(part => part.Material.Textures)
            .Where(texture => texture.Key is TextureSlot.Diffuse or TextureSlot.Normal)
            .Select(texture => MeshPaths.CanonicalTexture(texture.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    partial void OnIsActiveChanged(bool value)
    {
        if (value && _dirty)
        {
            _ = ReloadAsync();
        }
    }

    partial void OnTexturePathChanged(string? value)
    {
        if (value is not null)
        {
            _pinnedMesh = null;
        }

        if (_settingList)
        {
            return;
        }

        _dirty = true;
        if (IsActive)
        {
            _ = ReloadAsync();
        }
    }

    partial void OnSelectedMeshChanged(MeshListItem? value)
    {
        if (!_settingList && value is not null)
        {
            LastLoad = LoadSelectedMeshAsync();
        }
    }

    partial void OnIsRunActiveChanged(bool value) => OnPropertyChanged(nameof(UpscaleToolTip));

    private bool CanUpscale() => _upscaler is { IsAvailable: true } && !IsRunActive && Mesh is not null && !IsLoading;

    private async Task LoadListAsync()
    {
        _listLoad?.Cancel();
        var cancellation = new CancellationTokenSource();
        _listLoad = cancellation;
        var token = cancellation.Token;
        if (TexturePath is not { } texture)
        {
            ClearList("Pick a texture (group list, Preview random or search) to see the meshes that use it.");
            return;
        }

        var name = Path.GetFileName(texture);
        IsLoading = true;
        try
        {
            var state = _meshes.State == MeshIndexState.Building ? MeshIndexState.Building : await _meshes.RefreshStateAsync(token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            switch (state)
            {
                case MeshIndexState.NoProject:
                    ClearList("Open a project to see its meshes.");
                    return;
                case MeshIndexState.Building:
                    ClearList($"The mesh index is being built; the meshes of {name} show when it is done.");
                    SetNotice("Building the mesh index… progress is in the status bar.", MeshNoticeAction.None);
                    return;
                case MeshIndexState.Missing:
                    ClearList($"The project has no mesh index yet, so the meshes of {name} are unknown.");
                    SetNotice("This project has no mesh index yet (it lists which meshes use which textures).", MeshNoticeAction.BuildIndex);
                    return;
                case MeshIndexState.Failed:
                    ClearList("The mesh index could not be built; the reason is in the status bar.");
                    SetNotice("The mesh index could not be built.", MeshNoticeAction.BuildIndex);
                    return;
            }

            var usages = await _meshes.FindMeshesAsync(texture, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var items = usages
                .GroupBy(usage => usage.MeshPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Select(usage => new MeshListItem(usage.MeshPath, usage.Origin, usage.IsVanilla, $"{usage.Slot} slot"))
                .ToList();
            _settingList = true;
            try
            {
                Meshes.Clear();
                foreach (var item in items)
                {
                    Meshes.Add(item);
                }

                SelectedMesh = Meshes.FirstOrDefault();
            }
            finally
            {
                _settingList = false;
            }

            ListHeader = items.Count == 1 ? $"1 mesh uses {name}" : string.Create(CultureInfo.CurrentCulture, $"{items.Count:N0} meshes use {name}");
            if (items.Count == 0)
            {
                ClearMesh($"No mesh uses {name}.");
                SetNotice($"No mesh uses {name} (it may be used by effects, the sky or the interface).", MeshNoticeAction.ShowTexture);
                Status = $"No mesh uses {name}.";
                return;
            }

            SetNotice(null, MeshNoticeAction.None);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or System.Data.Common.DbException)
        {
            LogFailed(_logger, ex, $"Finding the meshes of {texture}");
            ClearList($"Could not read the meshes of {name}.");
            SetNotice($"Could not read the mesh index: {ex.Message}", MeshNoticeAction.None);
            return;
        }
        finally
        {
            if (ReferenceEquals(_listLoad, cancellation))
            {
                IsLoading = false;
            }
        }

        await LoadSelectedMeshAsync();
    }

    private async Task LoadSelectedMeshAsync()
    {
        _meshLoad?.Cancel();
        var cancellation = new CancellationTokenSource();
        _meshLoad = cancellation;
        var token = cancellation.Token;
        if (SelectedMesh is not { } item)
        {
            ClearMesh("Pick a mesh.");
            return;
        }

        IsLoading = true;
        Status = $"Loading {item.Name}…";
        try
        {
            PreviewMesh mesh;
            try
            {
                mesh = await _meshes.LoadMeshAsync(item.MeshPath, token);
            }
            catch (InvalidDataException ex)
            {
                // Skyrim LE, skinned or otherwise unreadable: say why where the mesh would be, and offer the next one.
                ClearMesh($"{item.Name} cannot be drawn.");
                var hasNext = Meshes.IndexOf(item) + 1 < Meshes.Count;
                SetNotice($"Cannot draw {item.Name}: {ex.Message}", hasNext ? MeshNoticeAction.NextMesh : MeshNoticeAction.ShowTexture);
                Status = $"Cannot draw {item.Name}.";
                return;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            PartTextures = null;
            Mesh = mesh;
            EmptyText = null;
            SetNotice(null, MeshNoticeAction.None);
            await LoadTexturesAsync(mesh, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException or UnauthorizedAccessException)
        {
            LogFailed(_logger, ex, $"Loading {item.MeshPath}");
            ClearMesh($"Could not load {item.Name}.");
            SetNotice($"Could not load {item.Name}: {ex.Message}", MeshNoticeAction.None);
        }
        finally
        {
            if (ReferenceEquals(_meshLoad, cancellation))
            {
                IsLoading = false;
            }
        }
    }

    private async Task LoadTexturesAsync(PreviewMesh mesh, CancellationToken token)
    {
        var name = Path.GetFileName(mesh.SourcePath);
        Status = $"Decoding the textures of {name}…";
        IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>> loaded;
        try
        {
            loaded = await _meshes.LoadTexturesAsync(mesh, new Dictionary<string, RgbaImage>(_previews, StringComparer.OrdinalIgnoreCase), token);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or Core.Imaging.TexconvException)
        {
            LogFailed(_logger, ex, $"Decoding the textures of {mesh.SourcePath}");
            if (ReferenceEquals(Mesh, mesh))
            {
                PartTextures = null;
                AfterState = MeshAfterState.None;
                SetNotice($"The textures could not be loaded: {ex.Message}", MeshNoticeAction.None);
                Status = $"{name}: neutral textures.";
            }

            return;
        }

        if (token.IsCancellationRequested || !ReferenceEquals(Mesh, mesh))
        {
            return;
        }

        PartTextures = MeshTextureSets.Build(loaded);
        var plans = loaded
            .SelectMany(part => part.Values)
            .Where(texture => texture.Plan.Slot is TextureSlot.Diffuse or TextureSlot.Normal && texture.Plan.After != AfterTextureSource.Missing)
            .GroupBy(texture => texture.Plan.TexturePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First().Plan)
            .ToList();
        _finished.Clear();
        foreach (var plan in plans.Where(plan => plan.After == AfterTextureSource.Upscaled))
        {
            _finished.Add(plan.TexturePath);
        }

        AfterState = Summarize(plans);
        if (AfterState == MeshAfterState.NotUpscaled)
        {
            SetNotice($"{NotUpscaledNotice}: the after half shows the textures as they are.", _upscaler is null ? MeshNoticeAction.None : MeshNoticeAction.Upscale);
        }
        else if (NoticeAction == MeshNoticeAction.Upscale)
        {
            SetNotice(null, MeshNoticeAction.None);
        }

        var triangles = mesh.Parts.Sum(part => part.Indices.Count / 3);
        Status = string.Create(CultureInfo.CurrentCulture, $"{name} · {mesh.Parts.Count} part(s) · {triangles:N0} triangles · {AfterText}");
    }

    /// <summary>Summarizes where the after half's textures come from.</summary>
    /// <param name="plans">The drawn diffuse and normal plans, each texture once.</param>
    /// <returns>The state.</returns>
    internal static MeshAfterState Summarize(IReadOnlyCollection<PreviewTexturePlan> plans)
    {
        if (plans.Count == 0)
        {
            return MeshAfterState.NotUpscaled;
        }

        var finished = plans.Count(plan => plan.After == AfterTextureSource.Upscaled);
        var preview = plans.Count(plan => plan.After == AfterTextureSource.Preview);
        return (finished + preview) switch
        {
            0 => MeshAfterState.NotUpscaled,
            _ when finished + preview < plans.Count => MeshAfterState.Partial,
            _ when preview > 0 => MeshAfterState.Preview,
            _ => MeshAfterState.Finished,
        };
    }

    private async Task ReleaseGpuAsync(IMeshTextureUpscaler upscaler)
    {
        try
        {
            await upscaler.ReleaseGpuAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            LogFailed(_logger, ex, "Releasing the preview GPU sessions");
        }
    }

    private void ClearList(string emptyText)
    {
        _settingList = true;
        try
        {
            Meshes.Clear();
            SelectedMesh = null;
        }
        finally
        {
            _settingList = false;
        }

        ListHeader = "Meshes";
        ClearMesh(emptyText);
        SetNotice(null, MeshNoticeAction.None);
        Status = emptyText;
    }

    private void ClearMesh(string emptyText)
    {
        Mesh = null;
        PartTextures = null;
        AfterState = MeshAfterState.None;
        EmptyText = emptyText;
    }

    private void SetNotice(string? text, MeshNoticeAction action)
    {
        Notice = text;
        NoticeAction = text is null ? MeshNoticeAction.None : action;
    }

    private void OnIndexChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IProjectMeshes.State))
        {
            return;
        }

        switch (_meshes.State)
        {
            case MeshIndexState.NoProject:
            case MeshIndexState.Unknown:
                // Another project: its previews and meshes are not this one's.
                _previews.Clear();
                _finished.Clear();
                _pinnedMesh = null;
                _dirty = true;
                if (IsActive)
                {
                    _ = ReloadAsync();
                }

                break;
            case MeshIndexState.Ready when Mesh is null && (NoticeAction == MeshNoticeAction.BuildIndex || Notice is not null || Meshes.Count == 0):
                // The index just became available: list the meshes of the shown texture.
                _dirty = true;
                if (IsActive)
                {
                    _ = ReloadAsync();
                }

                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "3D preview lighting: {Message}")]
    private static partial void LogLightingError(ILogger logger, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "3D preview: {What} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, string what);
}
