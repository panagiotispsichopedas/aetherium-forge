using System.ComponentModel;
using System.Globalization;
using AetheriumForge.Core.Discovery;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Core.Projects;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Services;

/// <summary>The state of the open project's texture-to-mesh index (M9d).</summary>
public enum MeshIndexState
{
    /// <summary>No project is open.</summary>
    NoProject,

    /// <summary>A project is open; the index has not been checked yet.</summary>
    Unknown,

    /// <summary>The project has no mesh index yet.</summary>
    Missing,

    /// <summary>The index is being built or updated.</summary>
    Building,

    /// <summary>The index exists.</summary>
    Ready,

    /// <summary>The last build failed (see <see cref="IProjectMeshes.BuildText"/>).</summary>
    Failed,
}

/// <summary>Starts the background build of the open project's mesh index (the Scan page calls it after a scan).</summary>
public interface IMeshIndexBuilder
{
    /// <summary>
    /// Starts an incremental build of the open project's mesh index in the background, unless one is already running. Progress shows in
    /// the status bar; <see cref="IProjectMeshes.CancelBuild"/> stops it. Does nothing without a project.
    /// </summary>
    void StartBuild();
}

/// <summary>
/// The open project's meshes for the Style page's 3D preview (M9d): the texture-to-mesh index in the project's own <c>forge.db</c>, mesh
/// loading and the before/after textures of a mesh. Property changes are raised on the UI thread.
/// </summary>
public interface IProjectMeshes : IMeshIndexBuilder, INotifyPropertyChanged
{
    /// <summary>Gets the index state.</summary>
    MeshIndexState State { get; }

    /// <summary>Gets the number of indexed meshes (0 until known).</summary>
    long MeshCount { get; }

    /// <summary>Gets a value indicating whether a build is running.</summary>
    bool IsBuilding { get; }

    /// <summary>Gets the status bar text of the index build, or <see langword="null"/> when there is nothing to say.</summary>
    string? BuildText { get; }

    /// <summary>Gets a value indicating whether <see cref="BuildText"/> is shown.</summary>
    bool HasBuildText { get; }

    /// <summary>Gets the build progress, 0 to 1.</summary>
    double BuildProgress { get; }

    /// <summary>Gets the status bar's Cancel button command (<see cref="CancelBuild"/>).</summary>
    IRelayCommand CancelBuildCommand { get; }

    /// <summary>Stops a running build; the index keeps what it had before.</summary>
    void CancelBuild();

    /// <summary>Reads whether the open project has a mesh index (updates <see cref="State"/> and <see cref="MeshCount"/>).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The state.</returns>
    Task<MeshIndexState> RefreshStateAsync(CancellationToken cancellationToken);

    /// <summary>Gets the meshes that use a texture, vanilla first, Skyrim LE meshes last.</summary>
    /// <param name="texturePath">The texture path.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The usages.</returns>
    Task<IReadOnlyList<MeshUsage>> FindMeshesAsync(string texturePath, CancellationToken cancellationToken);

    /// <summary>Finds indexed meshes by name (any part of the path).</summary>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most meshes to return.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The meshes, vanilla first.</returns>
    Task<IReadOnlyList<MeshEntry>> SearchMeshesAsync(string text, int limit, CancellationToken cancellationToken);

    /// <summary>Loads and parses a mesh.</summary>
    /// <param name="meshPath">The mesh path.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>The mesh.</returns>
    /// <exception cref="InvalidDataException">The mesh cannot be drawn (Skyrim LE, unsupported data) or is not in the index.</exception>
    Task<PreviewMesh> LoadMeshAsync(string meshPath, CancellationToken cancellationToken);

    /// <summary>Decodes a mesh's textures: before from the load order, after from the project's output, else from <paramref name="previews"/>.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="previews">On-demand preview upscales by canonical texture path.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>Per part, the decoded slots.</returns>
    Task<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>> LoadTexturesAsync(
        PreviewMesh mesh,
        IReadOnlyDictionary<string, RgbaImage> previews,
        CancellationToken cancellationToken);

    /// <summary>Gets the project's jobs for some textures: the ones the rules take (a group, not skipped).</summary>
    /// <param name="texturePaths">Canonical texture paths.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The jobs.</returns>
    Task<IReadOnlyList<JobRecord>> FindJobsAsync(IReadOnlyCollection<string> texturePaths, CancellationToken cancellationToken);
}

/// <summary>
/// The production <see cref="IProjectMeshes"/>: opens the mesh index in the open project's <c>forge.db</c> (the file the
/// <see cref="IProjectSession"/> holds the project lock for; no shadow copy), loads the game profile and the texture locator once per
/// project in the background, and builds the index on request (after a scan, or from the Style page) on the thread pool.
/// </summary>
public sealed partial class ProjectMeshService : ObservableObject, IProjectMeshes, IDisposable
{
    /// <summary>How long the "index ready" or "cancelled" text stays in the status bar.</summary>
    public static readonly TimeSpan DoneTextDuration = TimeSpan.FromSeconds(15);

    private readonly IProjectSession _session;
    private readonly TextureMeshIndexFactory _factory;
    private readonly INifReader _reader;
    private readonly Func<ITextureCodec?> _codec;
    private readonly ILogger _logger;
    private readonly Action<Action> _postToUi;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ProjectContext? _context;

    // The project this service works for: the session's project when it last changed, or the one a build was started for.
    private string? _root;
    private CancellationTokenSource? _build;
    private Task _buildTask = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="ProjectMeshService"/> class.</summary>
    /// <param name="session">The project session.</param>
    /// <param name="factory">Opens mesh indexes.</param>
    /// <param name="reader">Parses meshes.</param>
    /// <param name="codec">Returns the DDS codec (texconv), or <see langword="null"/> when it is missing.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="postToUi">Runs an action on the UI thread; <see langword="null"/> uses <see cref="Dispatcher.UIThread"/>. Tests pass an inline runner.</param>
    public ProjectMeshService(
        IProjectSession session,
        TextureMeshIndexFactory factory,
        INifReader reader,
        Func<ITextureCodec?> codec,
        ILogger<ProjectMeshService>? logger = null,
        Action<Action>? postToUi = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(codec);

        _session = session;
        _factory = factory;
        _reader = reader;
        _codec = codec;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _postToUi = postToUi ?? (action => Dispatcher.UIThread.Post(action));
        _session.Changed += OnSessionChanged;
        _root = session.Current?.Root;
        State = session.Current is null ? MeshIndexState.NoProject : MeshIndexState.Unknown;
    }

    /// <inheritdoc />
    [ObservableProperty]
    public partial MeshIndexState State { get; private set; }

    /// <inheritdoc />
    [ObservableProperty]
    public partial long MeshCount { get; private set; }

    /// <inheritdoc />
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelBuildCommand))]
    public partial bool IsBuilding { get; private set; }

    /// <inheritdoc />
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBuildText))]
    public partial string? BuildText { get; private set; }

    /// <summary>Gets a value indicating whether <see cref="BuildText"/> is shown.</summary>
    public bool HasBuildText => BuildText is not null;

    /// <inheritdoc />
    [ObservableProperty]
    public partial double BuildProgress { get; private set; }

    /// <summary>Gets the task of the current or last build (tests wait for it).</summary>
    internal Task BuildTask => _buildTask;

    /// <inheritdoc />
    public void StartBuild()
    {
        if (_disposed || IsBuilding || _session.Current is not { } project)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _build = cancellation;
        _root = project.Root;
        IsBuilding = true;
        BuildProgress = 0;
        BuildText = "Mesh index: starting…";
        State = MeshIndexState.Building;
        _buildTask = Task.Run(() => BuildAsync(project.Root, cancellation));
    }

    /// <inheritdoc />
    [RelayCommand(CanExecute = nameof(IsBuilding))]
    public void CancelBuild()
    {
        if (_build is { IsCancellationRequested: false } build)
        {
            build.Cancel();
            BuildText = "Mesh index: stopping…";
        }
    }

    /// <inheritdoc />
    public async Task<MeshIndexState> RefreshStateAsync(CancellationToken cancellationToken)
    {
        if (_session.Current is null)
        {
            Post(() => State = MeshIndexState.NoProject);
            return MeshIndexState.NoProject;
        }

        if (IsBuilding)
        {
            return MeshIndexState.Building;
        }

        var context = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        var (meshes, _) = await context.Index.CountMeshesAsync(cancellationToken).ConfigureAwait(false);
        var state = meshes > 0 ? MeshIndexState.Ready : MeshIndexState.Missing;
        Post(() =>
        {
            MeshCount = meshes;
            if (!IsBuilding)
            {
                State = state;
            }
        });
        return state;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MeshUsage>> FindMeshesAsync(string texturePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texturePath);
        var context = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Index.FindMeshesAsync(texturePath, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MeshEntry>> SearchMeshesAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var context = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Index.SearchMeshesAsync(text, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PreviewMesh> LoadMeshAsync(string meshPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meshPath);
        var context = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        var canonical = MeshPaths.CanonicalMesh(meshPath);
        var bytes = await context.Index.LoadMeshAsync(canonical, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException($"{canonical} is not in the mesh index; update the index and try again.");
        return await Task.Run(() => _reader.Read(canonical, bytes), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>> LoadTexturesAsync(
        PreviewMesh mesh,
        IReadOnlyDictionary<string, RgbaImage> previews,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(previews);

        var codec = _codec() ?? throw new InvalidOperationException("texconv was not found: set it in Models & GPU → Settings to see the mesh's textures.");
        var context = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        var locator = await context.Locator.Value.ConfigureAwait(false);
        var loader = new MeshPreviewTextureLoader(locator, codec, context.WorkFolder, context.OutputRoot);
        return await loader.LoadAsync(mesh, Rendering.Textures.MeshTextureSets.DrawnSlots, previews, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JobRecord>> FindJobsAsync(IReadOnlyCollection<string> texturePaths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texturePaths);
        if (texturePaths.Count == 0 || _session.Store is not { } store)
        {
            return [];
        }

        var wanted = new HashSet<string>(texturePaths.Select(MeshPaths.CanonicalTexture), StringComparer.OrdinalIgnoreCase);
        var jobs = new List<JobRecord>();
        await foreach (var job in store.GetJobsAsync(null, cancellationToken).ConfigureAwait(false))
        {
            if (job.State != JobState.Skipped && !string.IsNullOrEmpty(job.Group) && wanted.Contains(MeshPaths.CanonicalTexture(job.Path)))
            {
                jobs.Add(job);
            }
        }

        return jobs;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.Changed -= OnSessionChanged;
        _build?.Cancel();
        var context = _context;
        _context = null;
        _ = DisposeAfterAsync(context, _buildTask);
    }

    private static async Task DisposeAfterAsync(ProjectContext? context, Task running)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            await running.ConfigureAwait(false);
        }
        finally
        {
            context.Dispose();
        }
    }

    private async Task BuildAsync(string projectRoot, CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        try
        {
            var context = await GetContextAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(context.Root, projectRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Post(() => BuildText = "Mesh index: loading the load order…");
            var profile = await context.Profile.Value.ConfigureAwait(false);
            var progress = new InlineProgress<MeshIndexProgress>(p => Post(() =>
            {
                if (IsBuilding && _build == cancellation && !cancellation.IsCancellationRequested)
                {
                    BuildProgress = p.Total == 0 ? 0 : (double)p.Done / p.Total;
                    BuildText = string.Create(CultureInfo.CurrentCulture, $"Mesh index: {PhaseText(p.Phase)} {p.Done:N0} / {p.Total:N0}");
                }
            }));
            var result = await context.Index.BuildAsync(profile, progress, cancellationToken).ConfigureAwait(false);
            LogBuilt(_logger, projectRoot, result.Meshes, result.Parsed, result.Failed, result.Elapsed.TotalSeconds);
            Post(() =>
            {
                MeshCount = result.Meshes;
                State = result.Meshes > 0 ? MeshIndexState.Ready : MeshIndexState.Missing;
                BuildText = string.Create(CultureInfo.CurrentCulture, $"Mesh index ready: {result.Meshes:N0} meshes ({result.Parsed:N0} read, {result.Elapsed.TotalSeconds:0} s)");
            });
            HideLater(cancellation);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogCancelled(_logger, projectRoot);
            Post(() =>
            {
                State = MeshCount > 0 ? MeshIndexState.Ready : MeshIndexState.Missing;
                BuildText = "Mesh index update cancelled; the previous index is kept.";
            });
            HideLater(cancellation);
            _ = RefreshAfterCancelAsync();
        }
#pragma warning disable CA1031 // The background boundary: every failure is logged and shown in the status bar, never thrown away silently.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex, projectRoot);
            Post(() =>
            {
                State = MeshIndexState.Failed;
                BuildText = $"Mesh index failed: {ex.Message}";
            });
        }
        finally
        {
            Post(() =>
            {
                if (_build == cancellation)
                {
                    IsBuilding = false;
                    BuildProgress = 0;
                    _build = null;
                }

                cancellation.Dispose();
            });
        }
    }

    private async Task RefreshAfterCancelAsync()
    {
        try
        {
            await RefreshStateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or System.Data.Common.DbException)
        {
            LogFailed(_logger, ex, _session.Current?.Root ?? string.Empty);
        }
    }

    private void HideLater(CancellationTokenSource cancellation)
    {
        _ = HideAsync();

        async Task HideAsync()
        {
            await Task.Delay(DoneTextDuration).ConfigureAwait(false);
            Post(() =>
            {
                if (!IsBuilding && (_build is null || _build == cancellation) && State != MeshIndexState.Failed)
                {
                    BuildText = null;
                }
            });
        }
    }

    private static string PhaseText(MeshIndexPhase phase) => phase switch
    {
        MeshIndexPhase.Archives => "reading archives",
        MeshIndexPhase.LooseFiles => "listing loose meshes",
        MeshIndexPhase.Parsing => "reading meshes",
        MeshIndexPhase.Writing => "saving",
        _ => phase.ToString(),
    };

    private async Task<ProjectContext> GetContextAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var project = _session.Current ?? throw new InvalidOperationException("Open a project to see its meshes.");
        if (_context is { } current && string.Equals(current.Root, project.Root, StringComparison.OrdinalIgnoreCase))
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_context is { } existing && string.Equals(existing.Root, project.Root, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }

            var layout = ProjectLayout.For(project.Root);
            var index = await _factory.OpenAsync(layout.DatabasePath, project.DataFolder, cancellationToken).ConfigureAwait(false);
            var storeName = _session.Store is { } store ? await store.GetProjectValueAsync(ProjectKeys.GameStore, cancellationToken).ConfigureAwait(false) : null;
            var gameStore = Enum.TryParse<GameStore>(storeName, ignoreCase: true, out var parsed) ? parsed : GameStore.Steam;
            var profile = new Lazy<Task<GameProfile>>(() => Task.Run(async () =>
            {
                var paths = new ProfileLocator().Locate(gameStore);
                return await GameProfileLoader.LoadAsync(project.GameFolder, paths.IniFolder, paths.PluginsTxtPath, null, CancellationToken.None).ConfigureAwait(false);
            }));
            var context = new ProjectContext(project.Root, index, profile, project.OutputRoot, Path.Combine(project.Root, "work", "preview", "mesh"));
            var old = _context;
            _context = context;
            _ = DisposeAfterAsync(old, _buildTask);
            return context;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        var root = _session.Current?.Root;
        var context = _context;
        if (string.Equals(_root, root, StringComparison.OrdinalIgnoreCase))
        {
            // The same project (a rescan, or the scan that created it and already started a build): keep the index and the build.
            return;
        }

        _root = root;

        // Another project (or none): stop a build of the old one and close its index once the build has let go of it.
        _build?.Cancel();
        _context = null;
        if (context is not null)
        {
            _ = DisposeAfterAsync(context, _buildTask);
        }

        MeshCount = 0;
        State = root is null ? MeshIndexState.NoProject : MeshIndexState.Unknown;
        if (!IsBuilding)
        {
            BuildText = null;
        }
    }

    private void Post(Action action) => _postToUi(action);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mesh index of {Project} built: {Meshes} meshes, {Parsed} read, {Failed} unreadable, {Seconds:0.0} s")]
    private static partial void LogBuilt(ILogger logger, string project, int meshes, int parsed, int failed, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mesh index build of {Project} cancelled")]
    private static partial void LogCancelled(ILogger logger, string project);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mesh index of {Project} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, string project);

    /// <summary>Reports on the calling thread (the build reports from worker threads; <see cref="Post"/> moves it to the UI).</summary>
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>One project's index, profile and texture locator.</summary>
    private sealed class ProjectContext : IDisposable
    {
        public ProjectContext(string root, TextureMeshIndex index, Lazy<Task<GameProfile>> profile, string outputRoot, string workFolder)
        {
            Root = root;
            Index = index;
            Profile = profile;
            OutputRoot = outputRoot;
            WorkFolder = workFolder;
            Locator = new Lazy<Task<LoadOrderTextureLocator>>(async () =>
            {
                var loaded = await profile.Value.ConfigureAwait(false);
                return await Task.Run(() => LoadOrderTextureLocator.Build(loaded).Locator).ConfigureAwait(false);
            });
        }

        public string Root { get; }

        public TextureMeshIndex Index { get; }

        public Lazy<Task<GameProfile>> Profile { get; }

        public Lazy<Task<LoadOrderTextureLocator>> Locator { get; }

        public string OutputRoot { get; }

        public string WorkFolder { get; }

        public void Dispose()
        {
            Index.Dispose();
            if (Locator.IsValueCreated && Locator.Value.IsCompletedSuccessfully)
            {
                Locator.Value.Result.Dispose();
            }
        }
    }
}
