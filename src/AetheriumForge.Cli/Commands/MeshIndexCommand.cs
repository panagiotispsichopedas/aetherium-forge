using System.CommandLine;
using AetheriumForge.Cli.Hosting;
using AetheriumForge.Cli.Rendering;
using AetheriumForge.Core.Concurrency;
using AetheriumForge.Core.Discovery;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Core.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace AetheriumForge.Cli.Commands;

/// <summary>
/// <c>mesh-index</c>: builds or refreshes the project's texture-to-mesh index (M9a) and reports counts and time.
/// </summary>
internal sealed class MeshIndexCommand
{
    private const int TopShown = 15;

    private readonly GlobalOptions _globals;

    /// <summary>Initializes a new instance of the <see cref="MeshIndexCommand"/> class.</summary>
    /// <param name="globals">The global options.</param>
    public MeshIndexCommand(GlobalOptions globals)
    {
        ArgumentNullException.ThrowIfNull(globals);

        _globals = globals;
        Command = new Command("mesh-index", "Index which meshes in the load order use which textures (for the 3D preview).") { Project };
        Command.SetAction((parseResult, ct) => CliRunner.RunAsync(parseResult, _globals, session => RunAsync(parseResult, session), ct));
    }

    /// <summary>Gets the command.</summary>
    public Command Command { get; }

    /// <summary>Gets <c>--project</c>.</summary>
    public Option<string?> Project { get; } = new("--project") { Description = "Project folder. Default: the project of the discovered game.", HelpName = "dir" };

    /// <summary>
    /// Resolves an existing project, its game folder and its <c>Data</c> folder (shared with <c>mesh-info</c>).
    /// </summary>
    /// <param name="explicitProject">The <c>--project</c> value.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Cancels discovery.</param>
    /// <returns>The project, the game folder and the Data folder.</returns>
    internal static async Task<(ProjectLayout Project, string GameFolder, string DataFolder)> ResolveAsync(string? explicitProject, CliSession session, CancellationToken ct)
    {
        var project = await ForgeCommand.ResolveExistingProjectAsync(explicitProject, session, ct).ConfigureAwait(false);
        var gamePath = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GamePath, ct).ConfigureAwait(false)
            ?? throw new CliException($"The project {project.Root} has no game path. Run 'aetherium-forge scan --project \"{project.Root}\"' first.");
        ProjectLocator.EnsureOutsideGame(project, gamePath);
        var dataFolder = Path.Combine(gamePath, GameProfileLoader.DataFolderName);
        if (!Directory.Exists(dataFolder))
        {
            throw new CliException($"The game's Data folder {dataFolder} does not exist. Was the game moved? Run 'scan --game <dir>' again.");
        }

        return (project, gamePath, dataFolder);
    }

    private async Task<int> RunAsync(ParseResult parseResult, CliSession session)
    {
        var ct = session.Cancellation.Token;
        var output = session.Out;
        var (project, gamePath, dataFolder) = await ResolveAsync(parseResult.GetValue(Project), session, ct).ConfigureAwait(false);

        using var projectLock = AcquireProjectLock(project.Root);
        session.AttachLog(project, gamePath);

        using var host = CompositionRoot.Build(session.Logging);
        var services = host.Services;

        var storeName = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GameStore, ct).ConfigureAwait(false);
        var store = Enum.TryParse<GameStore>(storeName, ignoreCase: true, out var parsed) ? parsed : GameStore.Steam;
        var paths = services.GetRequiredService<ProfileLocator>().Locate(store);
        var profile = await GameProfileLoader.LoadAsync(gamePath, paths.IniFolder, paths.PluginsTxtPath, null, ct).ConfigureAwait(false);
        output.WriteLine($"Project:  {project.Root}");
        output.WriteLine($"Game:     {gamePath}");
        output.WriteLine($"Load order: {profile.LoadOrder.Count} plugins, {profile.IniArchives.Count} INI archives, {profile.PluginArchives.Count} plugin archives");

        using var index = await services.GetRequiredService<TextureMeshIndexFactory>().OpenAsync(project.DatabasePath, dataFolder, ct).ConfigureAwait(false);
        var interactive = !Console.IsOutputRedirected && ReferenceEquals(output, Console.Out);
        var progress = new MeshIndexProgressPrinter(output, interactive);
        var result = await index.BuildAsync(profile, progress, ct).ConfigureAwait(false);
        progress.Complete();

        output.WriteLine();
        output.WriteLine($"Meshes:   {result.Meshes:N0} winning ({result.VanillaMeshes:N0} vanilla, {result.Meshes - result.VanillaMeshes:N0} mod)");
        output.WriteLine($"Read:     {result.Parsed:N0} new or changed, {result.Reused:N0} unchanged, {result.Removed:N0} removed, {result.Failed:N0} unreadable");
        output.WriteLine($"Links:    {result.TextureLinks:N0} texture-to-mesh links, {result.DistinctTextures:N0} distinct textures");
        output.WriteLine($"Time:     {ProgressFormatter.FormatElapsed(result.Elapsed)}");
        if (result.MissingArchives.Count > 0)
        {
            output.WriteLine($"Missing archives: {string.Join(", ", result.MissingArchives)}");
        }

        if (result.WarningBlockTypes.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Meshes with blocks the preview skips or only partly supports (by block type):");
            foreach (var (type, count) in result.WarningBlockTypes.OrderByDescending(p => p.Value).Take(TopShown))
            {
                output.WriteLine($"  {count,8:N0}  {type}");
            }

            if (result.WarningBlockTypes.Count > TopShown)
            {
                output.WriteLine($"  ... and {result.WarningBlockTypes.Count - TopShown} more type(s)");
            }
        }

        if (result.FailureReasons.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Unreadable meshes (by reason):");
            foreach (var (reason, count) in result.FailureReasons.OrderByDescending(p => p.Value).Take(TopShown))
            {
                output.WriteLine($"  {count,8:N0}  {reason}");
            }
        }

        return ExitCodes.Ok;
    }

    private static ProjectLock AcquireProjectLock(string projectRoot)
    {
        try
        {
            return ProjectLock.Acquire(projectRoot, "aetherium-forge mesh-index");
        }
        catch (ProjectLockedException ex)
        {
            throw new CliException(ex.Message, ex);
        }
    }

    /// <summary>Prints build progress: one rewritten line when interactive, one line per phase otherwise.</summary>
    private sealed class MeshIndexProgressPrinter(TextWriter output, bool interactive) : IProgress<MeshIndexProgress>
    {
        private readonly Lock _gate = new();
        private MeshIndexPhase? _lastPhase;

        public void Report(MeshIndexProgress value)
        {
            lock (_gate)
            {
                var text = value.Total > 0 ? $"{value.Phase}: {value.Done:N0} / {value.Total:N0}" : $"{value.Phase}: {value.Done:N0}";
                if (interactive)
                {
                    output.Write($"\r{text,-60}");
                }
                else if (_lastPhase != value.Phase)
                {
                    output.WriteLine(value.Phase.ToString());
                }

                _lastPhase = value.Phase;
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                if (interactive)
                {
                    output.WriteLine();
                }
            }
        }
    }
}
