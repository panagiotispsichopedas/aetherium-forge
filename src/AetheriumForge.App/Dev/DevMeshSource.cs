using AetheriumForge.Core.Discovery;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Core.Projects;

namespace AetheriumForge.App.Dev;

/// <summary>
/// The real-mesh side of the dev 3D window: one project's load order, texture-to-mesh index and output folder. The project's
/// <c>forge.db</c> is only read: the index lives in a private copy under <c>%LOCALAPPDATA%\AetheriumForge\dev-3d</c> (made with SQLite's
/// backup API from a read-only connection), so the window works while the app holds the project lock and never writes to the project.
/// </summary>
internal sealed class DevMeshSource : IDisposable
{
    private readonly Lazy<Task<LoadOrderTextureLocator>> _locator;

    private DevMeshSource(ProjectLayout project, string dataFolder, GameProfile profile, string shadowDatabase, ShadowState shadowState, TextureMeshIndex index, string workFolder)
    {
        ShadowState = shadowState;
        Project = project;
        DataFolder = dataFolder;
        Profile = profile;
        ShadowDatabase = shadowDatabase;
        Index = index;
        WorkFolder = workFolder;
        _locator = new Lazy<Task<LoadOrderTextureLocator>>(() => Task.Run(() => LoadOrderTextureLocator.Build(profile).Locator));
    }

    /// <summary>Gets the project.</summary>
    public ProjectLayout Project { get; }

    /// <summary>Gets the game's Data folder.</summary>
    public string DataFolder { get; }

    /// <summary>Gets the load order.</summary>
    public GameProfile Profile { get; }

    /// <summary>Gets the private database copy that holds the mesh index.</summary>
    public string ShadowDatabase { get; }

    /// <summary>Gets how the shadow copy was prepared when the project was opened.</summary>
    public ShadowState ShadowState { get; }

    /// <summary>Gets the texture-to-mesh index.</summary>
    public TextureMeshIndex Index { get; }

    /// <summary>Gets the scratch folder for decoding.</summary>
    public string WorkFolder { get; }

    /// <summary>Opens a project.</summary>
    /// <param name="projectFolder">The project folder.</param>
    /// <param name="shadowRoot">Where the shadow copies live (default <see cref="DevShadowDatabase.DefaultRoot"/>).</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <returns>The source.</returns>
    /// <exception cref="InvalidOperationException">The folder is not a scanned project or the game is missing.</exception>
    public static async Task<DevMeshSource> OpenAsync(string projectFolder, string? shadowRoot = null, CancellationToken cancellationToken = default)
    {
        var project = ProjectLayout.For(projectFolder);
        if (!File.Exists(project.DatabasePath))
        {
            throw new InvalidOperationException($"{project.Root} has no {ProjectLayout.DatabaseFileName}; scan the game into it first.");
        }

        var gamePath = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GamePath, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The project {project.Root} has no game path; scan it first.");
        var dataFolder = Path.Combine(gamePath, GameProfileLoader.DataFolderName);
        if (!Directory.Exists(dataFolder))
        {
            throw new InvalidOperationException($"The game's Data folder {dataFolder} does not exist.");
        }

        var storeName = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GameStore, cancellationToken).ConfigureAwait(false);
        var store = Enum.TryParse<GameStore>(storeName, ignoreCase: true, out var parsed) ? parsed : GameStore.Steam;
        var paths = new ProfileLocator().Locate(store);
        var profile = await GameProfileLoader.LoadAsync(gamePath, paths.IniFolder, paths.PluginsTxtPath, null, cancellationToken).ConfigureAwait(false);

        var folder = DevShadowDatabase.FolderFor(shadowRoot ?? DevShadowDatabase.DefaultRoot, project.Root);
        var shadow = Path.Combine(folder, ProjectLayout.DatabaseFileName);
        var (state, _) = await DevShadowDatabase.PrepareAsync(project.DatabasePath, shadow, cancellationToken).ConfigureAwait(false);
        var index = await TextureMeshIndex.OpenAsync(shadow, dataFolder, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new DevMeshSource(project, dataFolder, profile, shadow, state, index, Path.Combine(folder, "work"));
    }

    /// <summary>Counts the indexed meshes.</summary>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>All meshes and vanilla meshes.</returns>
    public Task<(long Meshes, long Vanilla)> CountMeshesAsync(CancellationToken cancellationToken = default) =>
        DevShadowDatabase.CountAsync(ShadowDatabase, readOnly: false, cancellationToken);

    /// <summary>Gets the load-order texture locator (built in the background on first use: it reads every archive's directory).</summary>
    /// <returns>The locator.</returns>
    public Task<LoadOrderTextureLocator> GetLocatorAsync() => _locator.Value;

    /// <summary>Loads and decodes the textures of a mesh.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="codec">The DDS codec.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>Per part, the decoded slots.</returns>
    public async Task<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>> LoadTexturesAsync(PreviewMesh mesh, ITextureCodec codec, CancellationToken cancellationToken = default)
    {
        var locator = await GetLocatorAsync().ConfigureAwait(false);
        var loader = new MeshPreviewTextureLoader(locator, codec, WorkFolder, Project.OutputRoot);
        return await loader.LoadAsync(mesh, Rendering.Textures.MeshTextureSets.DrawnSlots, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Index.Dispose();
        if (_locator.IsValueCreated && _locator.Value.IsCompletedSuccessfully)
        {
            _locator.Value.Result.Dispose();
        }
    }
}
