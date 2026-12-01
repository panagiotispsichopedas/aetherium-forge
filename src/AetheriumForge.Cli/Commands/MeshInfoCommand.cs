using System.CommandLine;
using System.Globalization;
using AetheriumForge.Cli.Hosting;
using AetheriumForge.Core.Meshes;
using Microsoft.Extensions.DependencyInjection;

namespace AetheriumForge.Cli.Commands;

/// <summary>
/// <c>mesh-info &lt;texture&gt;</c>: lists the meshes that use a texture (vanilla first) and parses the first one.
/// </summary>
internal sealed class MeshInfoCommand
{
    private readonly GlobalOptions _globals;

    /// <summary>Initializes a new instance of the <see cref="MeshInfoCommand"/> class.</summary>
    /// <param name="globals">The global options.</param>
    public MeshInfoCommand(GlobalOptions globals)
    {
        ArgumentNullException.ThrowIfNull(globals);

        _globals = globals;
        Command = new Command("mesh-info", "List the meshes that use a texture and describe the first one (needs 'mesh-index').") { Texture, Project };
        Command.SetAction((parseResult, ct) => CliRunner.RunAsync(parseResult, _globals, session => RunAsync(parseResult, session), ct));
    }

    /// <summary>Gets the command.</summary>
    public Command Command { get; }

    /// <summary>Gets the texture argument.</summary>
    public Argument<string> Texture { get; } = new("texture") { Description = @"Texture path, for example textures\clutter\hay\hay01.dds." };

    /// <summary>Gets <c>--project</c>.</summary>
    public Option<string?> Project { get; } = new("--project") { Description = "Project folder. Default: the project of the discovered game.", HelpName = "dir" };

    private async Task<int> RunAsync(ParseResult parseResult, CliSession session)
    {
        var ct = session.Cancellation.Token;
        var output = session.Out;
        var (project, gamePath, dataFolder) = await MeshIndexCommand.ResolveAsync(parseResult.GetValue(Project), session, ct).ConfigureAwait(false);
        session.AttachLog(project, gamePath);

        using var host = CompositionRoot.Build(session.Logging);
        var services = host.Services;
        var texture = MeshPaths.CanonicalTexture(parseResult.GetValue(Texture) ?? string.Empty);

        using var index = await services.GetRequiredService<TextureMeshIndexFactory>().OpenAsync(project.DatabasePath, dataFolder, ct).ConfigureAwait(false);
        var usages = await index.FindMeshesAsync(texture, ct).ConfigureAwait(false);
        output.WriteLine($"Texture:  {texture}");
        if (usages.Count == 0)
        {
            output.WriteLine("No indexed mesh uses this texture. Run 'aetherium-forge mesh-index' first if the index is empty.");
            return ExitCodes.Ok;
        }

        output.WriteLine($"Meshes:   {usages.Count:N0}");
        foreach (var usage in usages)
        {
            output.WriteLine($"  {(usage.IsVanilla ? "vanilla" : "mod    ")}  {usage.Slot,-15} {usage.MeshPath}  [{usage.Origin}]");
        }

        var first = usages[0];
        var bytes = await index.LoadMeshAsync(first.MeshPath, ct).ConfigureAwait(false);
        output.WriteLine();
        if (bytes is null)
        {
            output.WriteLine($"{first.MeshPath}: not found in {first.Origin}.");
            return ExitCodes.Ok;
        }

        var mesh = services.GetRequiredService<INifReader>().Read(first.MeshPath, bytes);
        output.WriteLine($"{mesh.SourcePath}: {mesh.Parts.Count} part(s), {mesh.Parts.Sum(p => p.Positions.Count):N0} vertices, {mesh.Parts.Sum(p => p.Indices.Count / 3):N0} triangles");
        output.WriteLine($"  Bounds: {Format(mesh.BoundsMin)} .. {Format(mesh.BoundsMax)}");
        foreach (var part in mesh.Parts)
        {
            var material = part.Material;
            output.WriteLine($"  {part.Name}: {part.Positions.Count:N0} vertices, {part.Indices.Count / 3:N0} triangles"
                + $"{(part.Tangents.Count > 0 ? ", tangents" : string.Empty)}{(part.VertexColors.Count > 0 ? ", vertex colours" : string.Empty)}"
                + $"{(material.TwoSided ? ", two-sided" : string.Empty)}{(material.AlphaBlend ? ", alpha blend" : string.Empty)}"
                + $"{(material.AlphaTestThreshold is { } t ? $", alpha test {t}" : string.Empty)}{(material.ModelSpaceNormals ? ", model-space normals" : string.Empty)}");
            foreach (var (slot, path) in material.Textures.OrderBy(t => t.Key))
            {
                output.WriteLine($"    {slot,-15} {path}");
            }
        }

        foreach (var warning in mesh.Warnings)
        {
            output.WriteLine($"  Warning: {warning}");
        }

        return ExitCodes.Ok;
    }

    private static string Format(System.Numerics.Vector3 value) =>
        string.Create(CultureInfo.InvariantCulture, $"({value.X:F1}, {value.Y:F1}, {value.Z:F1})");
}
