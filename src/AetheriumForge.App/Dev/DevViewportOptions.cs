namespace AetheriumForge.App.Dev;

/// <summary>
/// Command-line options of the <c>--dev-3d</c> window.
/// </summary>
/// <param name="CapturePath">With <c>--capture &lt;file.png&gt;</c>: run the scripted capture, save frames next to this path and exit.</param>
/// <param name="ProjectFolder">With <c>--project &lt;dir&gt;</c>: the project to open (default: the last project from app.db).</param>
/// <param name="MeshPaths">With <c>--mesh &lt;path&gt;</c> (repeatable): the meshes the capture script loads.</param>
internal sealed record DevViewportOptions(string? CapturePath, string? ProjectFolder, IReadOnlyList<string> MeshPaths)
{
    /// <summary>Parses the process arguments.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The options.</returns>
    public static DevViewportOptions Parse(string[]? args)
    {
        args ??= [];
        string? capture = null;
        string? project = null;
        var meshes = new List<string>();
        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--capture":
                    capture = args[++i];
                    break;
                case "--project":
                    project = args[++i];
                    break;
                case "--mesh":
                    meshes.Add(args[++i]);
                    break;
                default:
                    break;
            }
        }

        return new DevViewportOptions(capture, project, meshes);
    }
}
