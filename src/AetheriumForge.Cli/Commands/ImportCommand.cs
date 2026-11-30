using System.CommandLine;
using System.Globalization;
using AetheriumForge.Cli.Hosting;
using AetheriumForge.Core.Concurrency;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace AetheriumForge.Cli.Commands;

/// <summary>
/// <c>import &lt;project&gt; --prototype &lt;folder&gt; [--force] [--dry-run]</c>: imports the <c>TextureGapUpscale</c> prototype's finished
/// textures as Done and its <c>failed.txt</c> as Failed (IMPLEMENTATION_GUIDE §12, "Import").
/// </summary>
internal sealed class ImportCommand
{
    private const string OwnerDescription = "aetherium-forge import";

    private readonly GlobalOptions _globals;

    /// <summary>Initializes a new instance of the <see cref="ImportCommand"/> class.</summary>
    /// <param name="globals">The global options.</param>
    public ImportCommand(GlobalOptions globals)
    {
        ArgumentNullException.ThrowIfNull(globals);

        _globals = globals;
        Command = new Command("import", "Import the finished textures (mod\\textures) and failed.txt of the TextureGapUpscale prototype into a project.")
        {
            Project,
            Prototype,
            Force,
            DryRun,
        };
        Command.SetAction((parseResult, ct) => CliRunner.RunAsync(parseResult, _globals, session => RunAsync(parseResult, session), ct));
    }

    /// <summary>Gets the command.</summary>
    public Command Command { get; }

    /// <summary>Gets the <c>&lt;project&gt;</c> argument.</summary>
    public Argument<string> Project { get; } = new("project") { Description = "Project folder (scanned already)." };

    /// <summary>Gets <c>--prototype</c>.</summary>
    public Option<string> Prototype { get; } = new("--prototype")
    {
        Description = "The prototype folder (holding mod\\textures and failed.txt), or its mod folder.",
        Required = true,
        HelpName = "folder",
    };

    /// <summary>Gets <c>--force</c>.</summary>
    public Option<bool> Force { get; } = new("--force") { Description = "Replace textures of jobs that are already done." };

    /// <summary>Gets <c>--dry-run</c>.</summary>
    public Option<bool> DryRun { get; } = new("--dry-run") { Description = "Only report what would be imported; change nothing." };

    /// <summary>Builds the import request from a parse result.</summary>
    /// <param name="parseResult">The parse result.</param>
    /// <returns>The request.</returns>
    internal PrototypeImportRequest RequestFrom(ParseResult parseResult) =>
        new(parseResult.GetValue(Prototype)!, parseResult.GetValue(Force), parseResult.GetValue(DryRun));

    private static ProjectLock AcquireProjectLock(string projectRoot)
    {
        try
        {
            return ProjectLock.Acquire(projectRoot, OwnerDescription);
        }
        catch (ProjectLockedException ex)
        {
            throw new CliException(ex.Message, ex);
        }
    }

    private async Task<int> RunAsync(ParseResult parseResult, CliSession session)
    {
        var ct = session.Cancellation.Token;
        var output = session.Out;
        var request = RequestFrom(parseResult);

        var project = await ForgeCommand.ResolveExistingProjectAsync(parseResult.GetValue(Project), session, ct).ConfigureAwait(false);
        var gamePath = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GamePath, ct).ConfigureAwait(false);
        if (gamePath is not null)
        {
            ProjectLocator.EnsureOutsideGame(project, gamePath);
        }

        // One process per project: refuse while the app (or another command) has it open. The importer itself never takes the lock.
        using var projectLock = AcquireProjectLock(project.Root);
        session.AttachLog(project, gamePath);

        using var host = CompositionRoot.Build(session.Logging);
        var importer = host.Services.GetRequiredService<IPrototypeImporter>();

        output.WriteLine($"Project:   {project.Root}");
        if (request.DryRun)
        {
            output.WriteLine("Dry run: nothing is written.");
        }
        else if (request.Force)
        {
            output.WriteLine("Force: finished textures are replaced.");
        }

        PrototypeImportReport report;
        var store = await JobStore.OpenAsync(project.DatabasePath, ct).ConfigureAwait(false);
        await using (store.ConfigureAwait(false))
        {
            try
            {
                report = await importer.ImportAsync(store, project, request, new StageReporter(output), ct).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException ex)
            {
                throw new CliException(ex.Message, ex);
            }
            catch (ArgumentException ex) when (ex.ParamName == "request")
            {
                throw new CliException(ex.Message, ex);
            }
        }

        output.WriteLine();
        output.Write(PrototypeImporter.FormatSummary(report));
        if (report.ReportPath is not null)
        {
            output.WriteLine($"Report:    {report.ReportPath}");
        }

        return report.Cancelled ? ExitCodes.Stopped : ExitCodes.Ok;
    }

    /// <summary>Prints one line per stage and per 10% of it.</summary>
    /// <param name="output">The writer.</param>
    private sealed class StageReporter(TextWriter output) : IProgress<PrototypeImportProgress>
    {
        private PrototypeImportStage? _stage;
        private int _decile = -1;

        public void Report(PrototypeImportProgress value)
        {
            var decile = (int)Math.Floor(value.Fraction * 10);
            if (value.Stage == _stage && decile == _decile)
            {
                return;
            }

            _stage = value.Stage;
            _decile = decile;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  [{value.Fraction,4:P0}] {value.Stage,-12} {value.Completed:N0}/{value.Total:N0}"));
        }
    }
}
