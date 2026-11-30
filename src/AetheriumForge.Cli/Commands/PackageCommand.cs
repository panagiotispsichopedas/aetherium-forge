using System.CommandLine;
using System.Globalization;
using AetheriumForge.Cli.Hosting;
using AetheriumForge.Core.Concurrency;
using AetheriumForge.Core.Packaging;
using AetheriumForge.Core.Projects;
using Microsoft.Extensions.DependencyInjection;

namespace AetheriumForge.Cli.Commands;

/// <summary>
/// <c>package</c>: plans the installable mod from the finished textures, prints the plan, then builds the zip (IMPLEMENTATION_GUIDE §13).
/// </summary>
internal sealed class PackageCommand
{
    /// <summary>The default fill limit per archive in MiB.</summary>
    public const int DefaultMaxArchiveMb = (int)(PackageOptions.DefaultMaxArchiveBytes / BytesPerMb);

    /// <summary>The largest accepted <c>--max-archive-mb</c>: archives must stay under 2 GiB (§6).</summary>
    public const int MaxArchiveMb = (int)(ArchivePlanner.MaxAllowedArchiveBytes / BytesPerMb);

    private const long BytesPerMb = 1024 * 1024;

    private const string OwnerDescription = "aetherium-forge package";

    private static readonly PackageOptions Defaults = new();

    private readonly GlobalOptions _globals;

    /// <summary>Initializes a new instance of the <see cref="PackageCommand"/> class.</summary>
    /// <param name="globals">The global options.</param>
    public PackageCommand(GlobalOptions globals)
    {
        ArgumentNullException.ThrowIfNull(globals);

        _globals = globals;
        MaxArchiveMbOption.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && int.TryParse(result.Tokens[0].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                && (value < 1 || value > MaxArchiveMb))
            {
                result.AddError($"--max-archive-mb must be between 1 and {MaxArchiveMb}.");
            }
        });
        Name.Validators.Add(result => RejectBlank(result, "--name"));
        Version.Validators.Add(result => RejectBlank(result, "--version"));

        Command = new Command("package", "Package the finished textures as an installable mod (BSA archives, ESL plugins, FOMOD info, readme) in one zip.")
        {
            Project,
            Name,
            Version,
            MaxArchiveMbOption,
        };
        Command.SetAction((parseResult, ct) => CliRunner.RunAsync(parseResult, _globals, session => RunAsync(parseResult, session), ct));
    }

    /// <summary>Gets the command.</summary>
    public Command Command { get; }

    /// <summary>Gets <c>--project</c>.</summary>
    public Option<string?> Project { get; } = new("--project") { Description = "Project folder. Default: the project of the discovered game.", HelpName = "dir" };

    /// <summary>Gets <c>--name</c>.</summary>
    public Option<string> Name { get; } = new("--name") { Description = "Mod name (FOMOD name and zip name).", DefaultValueFactory = _ => Defaults.ModName, HelpName = "text" };

    /// <summary>Gets <c>--version</c>. Named for the mod version; the root command has no <c>--version</c> of its own here.</summary>
    public Option<string> Version { get; } = new("--version") { Description = "Mod version written to the FOMOD info and the zip name.", DefaultValueFactory = _ => Defaults.Version, HelpName = "x.y.z" };

    /// <summary>Gets <c>--max-archive-mb</c>.</summary>
    public Option<int> MaxArchiveMbOption { get; } = new("--max-archive-mb")
    {
        Description = "Fill limit per archive in MiB.",
        DefaultValueFactory = _ => DefaultMaxArchiveMb,
        HelpName = "mb",
    };

    /// <summary>Builds the package options from a parse result.</summary>
    /// <param name="parseResult">The parse result.</param>
    /// <returns>The options.</returns>
    internal PackageOptions OptionsFrom(ParseResult parseResult) => new(
        parseResult.GetValue(Name)!.Trim(),
        parseResult.GetValue(Version)!.Trim(),
        parseResult.GetValue(MaxArchiveMbOption) * BytesPerMb);

    /// <summary>Writes a plan to <paramref name="output"/>.</summary>
    /// <param name="output">The writer.</param>
    /// <param name="plan">The plan.</param>
    internal static void WritePlan(TextWriter output, PackagePlan plan)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(plan);

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Textures: {plan.TextureCount:N0} ({ProjectLocator.FormatBytes(plan.TotalBytes)})"));
        foreach (var plugin in plan.Plugins)
        {
            output.WriteLine($"  {plugin.PluginName}");
            foreach (var archive in plugin.Archives)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    {archive.ArchiveName,-48} {archive.Files.Count,8:N0} files  {ProjectLocator.FormatBytes(archive.TotalBytes),10}"));
            }
        }

        output.WriteLine($"Zip:      {plan.OutputZipPath}");
        output.WriteLine($"Free:     {ProjectLocator.FormatBytes(plan.FreeBytesAtOutput)} (needs about {ProjectLocator.FormatBytes(PackageBuilder.EstimateRequiredBytes(plan.TotalBytes))})");
        foreach (var warning in plan.Warnings)
        {
            output.WriteLine($"warning: {warning}");
        }
    }

    private static void RejectBlank(System.CommandLine.Parsing.OptionResult result, string name)
    {
        if (result.Tokens.Count == 1 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
        {
            result.AddError($"{name} must not be empty.");
        }
        else if (result.Tokens.Count == 1 && !PackageNames.IsValidText(result.Tokens[0].Value))
        {
            result.AddError($"{name} must not contain control characters.");
        }
    }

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

    private static IPackageBuilder ResolveBuilder(IServiceProvider services)
    {
        try
        {
            return services.GetRequiredService<IPackageBuilder>();
        }
        catch (InvalidOperationException ex)
        {
            // The archive and plugin writers are registered separately; a build without them cannot package.
            throw new CliException($"Packaging is not available in this build: {ex.Message}", ex);
        }
    }

    private async Task<int> RunAsync(ParseResult parseResult, CliSession session)
    {
        var ct = session.Cancellation.Token;
        var output = session.Out;
        var options = OptionsFrom(parseResult);

        var project = await ForgeCommand.ResolveExistingProjectAsync(parseResult.GetValue(Project), session, ct).ConfigureAwait(false);
        var gamePath = await ProjectDatabaseReader.ReadProjectValueAsync(project.DatabasePath, ProjectKeys.GamePath, ct).ConfigureAwait(false);
        if (gamePath is not null)
        {
            ProjectLocator.EnsureOutsideGame(project, gamePath);
        }

        // One process per project: refuse while the app (or another command) has it open. The builder itself never takes the lock.
        using var projectLock = AcquireProjectLock(project.Root);
        session.AttachLog(project, gamePath);

        using var host = CompositionRoot.Build(session.Logging);
        var builder = ResolveBuilder(host.Services);

        output.WriteLine($"Project:  {project.Root}");
        output.WriteLine($"Mod:      {options.ModName} {options.Version} (archives up to {ProjectLocator.FormatBytes(options.MaxArchiveBytes)})");
        var plan = await builder.PlanAsync(project.Root, options, ct).ConfigureAwait(false);
        WritePlan(output, plan);
        output.WriteLine();

        if (plan.TextureCount == 0)
        {
            output.WriteLine("Nothing to package.");
            return ExitCodes.Ok;
        }

        var reporter = new StepReporter(output);
        var result = await builder.BuildAsync(project.Root, plan, options, reporter, ct).ConfigureAwait(false);

        output.WriteLine();
        output.WriteLine($"Built in {Rendering.ProgressFormatter.FormatElapsed(result.Elapsed)}: {result.ZipPath} ({ProjectLocator.FormatBytes(result.ZipLength)})");
        output.WriteLine($"Install it with Vortex or Mod Organizer 2. {PackageDocuments.LoadEarlyGuidance}");
        output.WriteLine(PackageDocuments.ToolsReminder);
        output.WriteLine(PackageDocuments.VortexPluginGuidance);
        output.WriteLine(PackageDocuments.LicenceNote);
        return ExitCodes.Ok;
    }

    /// <summary>Prints one line per step and per 10% of overall progress.</summary>
    /// <param name="output">The writer.</param>
    private sealed class StepReporter(TextWriter output) : IProgress<PackageProgress>
    {
        private PackageStep? _step;
        private int _decile = -1;

        public void Report(PackageProgress value)
        {
            var decile = (int)Math.Floor(Math.Clamp(value.Fraction, 0, 1) * 10);
            if (value.Step == _step && decile == _decile)
            {
                return;
            }

            _step = value.Step;
            _decile = decile;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  [{value.Fraction,4:P0}] {value.Step,-8} {value.Detail}"));
        }
    }
}
