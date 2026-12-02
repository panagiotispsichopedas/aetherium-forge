using System.CommandLine;
using System.Globalization;
using AetheriumForge.Cli.Hosting;
using AetheriumForge.Core.Common;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Imaging.Quality;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;

namespace AetheriumForge.Cli.Commands;

/// <summary>
/// <c>quality</c> (developer tool, IMPLEMENTATION_GUIDE §9a): decodes the vanilla copy of each texture from its archive and the finished
/// output, and prints the quality metrics table. It writes nothing into the project (the database is opened read-only and no log is
/// attached); the decoded images live in a temporary folder that is deleted afterwards.
/// </summary>
internal sealed class QualityCommand
{
    /// <summary>The reference textures of the 2026-12-01 quality study.</summary>
    public static readonly IReadOnlyList<string> ReferenceTextures =
    [
        @"textures\clutter\hay\hay01.dds",
        @"textures\architecture\windhelm\whroughcap.dds",
        @"textures\_byoh\architecture\hearse\coffin01.dds",
        @"textures\_byoh\clutter\doll\doll_d.dds",
        @"textures\_byoh\clutter\_byohstraw01.dds",
    ];

    private readonly GlobalOptions _globals;

    /// <summary>Initializes a new instance of the <see cref="QualityCommand"/> class.</summary>
    /// <param name="globals">The global options.</param>
    public QualityCommand(GlobalOptions globals)
    {
        ArgumentNullException.ThrowIfNull(globals);

        _globals = globals;
        Command = new Command("quality", "Developer tool: compare finished textures against vanilla and print the quality metrics.")
        {
            Project,
            Texture,
            Texconv,
            Strict,
        };
        Command.SetAction((parseResult, ct) => CliRunner.RunAsync(parseResult, _globals, session => RunAsync(parseResult, session), ct));
    }

    /// <summary>Gets the command.</summary>
    public Command Command { get; }

    /// <summary>Gets the optional project argument.</summary>
    public Argument<string?> Project { get; } = new("project")
    {
        Description = "Project folder. Default: the project of the discovered game.",
        Arity = ArgumentArity.ZeroOrOne,
    };

    /// <summary>Gets <c>--texture</c> (repeatable).</summary>
    public Option<string[]> Texture { get; } = new("--texture")
    {
        Description = "A texture to measure, for example textures\\clutter\\hay\\hay01.dds (repeatable). Default: the five reference textures.",
        HelpName = "path",
        AllowMultipleArgumentsPerToken = false,
    };

    /// <summary>Gets <c>--strict</c>: exit with an error when a texture misses the Q2 targets.</summary>
    public Option<bool> Strict { get; } = new("--strict") { Description = "Exit with code 1 when any texture misses the Q2 targets (default: only when a texture cannot be measured)." };

    /// <summary>Gets <c>--texconv</c>.</summary>
    public Option<string?> Texconv { get; } = new("--texconv") { Description = "texconv.exe. Default: <exe dir>\\tools\\texconv.exe, then <repo>\\tools\\texconv.exe.", HelpName = "path" };

    /// <summary>Formats the metrics table.</summary>
    /// <param name="rows">One row per texture: its path and its report, or the reason it could not be measured.</param>
    /// <returns>The table lines.</returns>
    internal static IReadOnlyList<string> FormatTable(IReadOnlyList<(string Path, QualityReport? Report, string? Problem)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"{"Texture",-28} {"Luma %",7} {"Contrast",8} {"(Lz)",6} {"Det/Lz",7} {"SSIM",6} {"(Lz)",6} {"Dist",6} {"Block",6} {"New",6}  Q2"),
            string.Create(CultureInfo.InvariantCulture, $"{"(target)",-28} {"+-0.5",7} {">=Lz-.01",8} {"",6} {">=0.95",7} {">=Lz-.01",6} {"",6} {"(Q3)",6} {"<=1.2",6} {"",6}"),
        };
        foreach (var (path, report, problem) in rows)
        {
            string name = Path.GetFileName(path);
            if (report is null)
            {
                lines.Add($"{name,-28} {problem}");
                continue;
            }

            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{name,-28} {report.LumaShiftPercent,7:+0.00;-0.00} {report.LocalContrast,8:0.000} {report.LanczosLocalContrast,6:0.000} {report.DetailVsLanczos,7:0.000} {report.Ssim,6:0.000} {report.LanczosSsim,6:0.000} {report.AtDistance,6:0.000} {report.BlockGrid,6:0.00} {report.NewDetail,6:0.000}  {(report.MeetsQ2Targets ? "ok" : "MISS")}"));
        }

        return lines;
    }

    private async Task<int> RunAsync(ParseResult parseResult, CliSession session)
    {
        var ct = session.Cancellation.Token;
        var output = session.Out;
        var project = await ForgeCommand.ResolveExistingProjectAsync(parseResult.GetValue(Project), session, ct).ConfigureAwait(false);
        var gamePath = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GamePath, ct).ConfigureAwait(false)
            ?? throw new CliException($"The project {project.Root} has no game path. Run 'aetherium-forge scan --project \"{project.Root}\"' again.");
        ProjectLocator.EnsureOutsideGame(project, gamePath);

        var requested = parseResult.GetValue(Texture) is { Length: > 0 } paths ? paths : ReferenceTextures;
        var texconvPath = ToolLocator.FindTexconv(parseResult.GetValue(Texconv), AppContext.BaseDirectory, File.Exists);
        var codec = new Texconv(new TexconvOptions { ExecutablePath = texconvPath, ProcessTracker = session.Cancellation.Processes });
        var dataFolder = Path.Combine(gamePath, GameProfileLoader.DataFolderName);
        var work = Path.Combine(Path.GetTempPath(), $"aetherium-quality-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var rows = new List<(string Path, QualityReport? Report, string? Problem)>();
        try
        {
            using var source = new ArchiveTextureSource(dataFolder);
            foreach (string requestedPath in requested)
            {
                string path = GamePath.Normalize(requestedPath);
                output.WriteLine($"Measuring {path} ...");
                rows.Add(await MeasureAsync(source, codec, project, path, work, ct).ConfigureAwait(false));
            }
        }
        finally
        {
            TryDelete(work, session.Logging.Logger.ForContext<QualityCommand>());
        }

        output.WriteLine();
        foreach (string line in FormatTable(rows))
        {
            output.WriteLine(line);
        }

        return ExitCodeFor(rows, parseResult.GetValue(Strict));
    }

    /// <summary>
    /// Gets the exit code: an error when a texture could not be measured, or (with <paramref name="strict"/>) when one misses the Q2
    /// targets; otherwise OK.
    /// </summary>
    /// <param name="rows">The measured rows.</param>
    /// <param name="strict">Whether a target miss is an error.</param>
    /// <returns>The exit code.</returns>
    internal static int ExitCodeFor(IReadOnlyList<(string Path, QualityReport? Report, string? Problem)> rows, bool strict)
    {
        ArgumentNullException.ThrowIfNull(rows);
        bool problem = rows.Any(r => r.Problem is not null || r.Report is null);
        bool miss = rows.Any(r => r.Report is { MeetsQ2Targets: false });
        return problem || (strict && miss) ? ExitCodes.Error : ExitCodes.Ok;
    }

    private static async Task<(string Path, QualityReport? Report, string? Problem)> MeasureAsync(
        ArchiveTextureSource source,
        Texconv codec,
        ProjectLayout project,
        string path,
        string work,
        CancellationToken ct)
    {
        JobSourceRecord? job = await ProjectDatabaseReader.ReadJobSourceAsync(project.DatabasePath, path, ct).ConfigureAwait(false);
        if (job is null)
        {
            return (path, null, "not in the project");
        }

        string finished = Path.Combine(project.OutputRoot, path);
        if (!File.Exists(finished))
        {
            return (path, null, $"no finished output ({job.State})");
        }

        string folder = Path.Combine(work, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string vanillaPath = Path.Combine(folder, "vanilla.dds");
        await File.WriteAllBytesAsync(vanillaPath, await source.ReadAsync(path, job.Archive, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        RgbaImage vanilla = await codec.DecodeAsync(vanillaPath, folder, ct).ConfigureAwait(false);
        RgbaImage output = await codec.DecodeAsync(finished, folder, ct).ConfigureAwait(false);
        return (path, await Task.Run(() => QualityMetrics.Measure(vanilla, output), ct).ConfigureAwait(false), null);
    }

    private static void TryDelete(string folder, Serilog.ILogger log)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: the measurements are already printed. Logged so a leftover folder in %TEMP% can be traced.
            log.Warning(ex, "Could not delete the temporary folder {Folder}", folder);
        }
    }
}
