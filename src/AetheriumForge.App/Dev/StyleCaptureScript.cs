using System.Globalization;
using System.Text;
using AetheriumForge.App.Pages.Style;
using AetheriumForge.App.Services;
using AetheriumForge.App.Shell;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Viewport;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;

namespace AetheriumForge.App.Dev;

/// <summary>
/// A scripted check of the Style page's 3D view in the real main window (<c>--capture-style &lt;dir&gt;\shot.png [--project &lt;dir&gt;]
/// [--texture &lt;path&gt;]... [--mesh &lt;path&gt;]...</c>): opens the project, builds the mesh index when it is missing, shows each
/// texture (or mesh) in 3D mode, saves the GL frame, the window layer and a report, then closes the app. It runs no GPU upscale.
/// </summary>
internal static class StyleCaptureScript
{
    /// <summary>The command-line flag.</summary>
    public const string Flag = "--capture-style";

    /// <summary>Runs the script when the flag is present.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="services">The app services.</param>
    /// <param name="window">The main window.</param>
    /// <returns><see langword="true"/> when the script was started.</returns>
    public static bool TryStart(IReadOnlyList<string> args, IServiceProvider services, Window window)
    {
        var index = args.ToList().FindIndex(a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Count)
        {
            return false;
        }

        var shot = Path.GetFullPath(args[index + 1]);

        // The layout rules are for 1080p: check at that size.
        window.WindowState = WindowState.Normal;
        window.Width = 1920;
        window.Height = 1050;
        var project = Value(args, "--project");
        var textures = Values(args, "--texture");
        var meshes = Values(args, "--mesh");
        window.Opened += async (_, _) => await RunAsync(services, window, shot, project, textures, meshes).ConfigureAwait(true);
        return true;
    }

    private static async Task RunAsync(IServiceProvider services, Window window, string shot, string? projectFolder, IReadOnlyList<string> textures, IReadOnlyList<string> meshPaths)
    {
        var folder = Path.GetDirectoryName(shot)!;
        var stem = Path.GetFileNameWithoutExtension(shot);
        Directory.CreateDirectory(folder);
        var report = new StringBuilder();
        try
        {
            var session = services.GetRequiredService<IScanProjectSession>();

            // Let the start-up reopen finish first, so it cannot switch the project back afterwards.
            for (var wait = 0; wait < 100 && session.Current is null; wait++)
            {
                await Task.Delay(100).ConfigureAwait(true);
            }

            if (projectFolder is not null)
            {
                await session.OpenAsync(projectFolder).ConfigureAwait(true);
            }

            report.AppendLine(CultureInfo.InvariantCulture, $"Project: {session.Current?.Root ?? "(none)"}");
            services.GetRequiredService<INavigationService>().NavigateTo(AppPage.Style);
            var workspace = services.GetRequiredService<StyleWorkspaceViewModel>();
            var mesh = workspace.Mesh ?? throw new InvalidOperationException("The Style page has no 3D view.");
            var index = services.GetRequiredService<IProjectMeshes>();
            if (await index.RefreshStateAsync(CancellationToken.None).ConfigureAwait(true) != MeshIndexState.Ready)
            {
                index.StartBuild();
                report.AppendLine("Mesh index missing: started the build (from the status bar path).");
                await Task.Delay(200).ConfigureAwait(true);
                for (var wait = 0; wait < 9000 && index.IsBuilding; wait++)
                {
                    await Task.Delay(100).ConfigureAwait(true);
                }

                report.AppendLine(CultureInfo.InvariantCulture, $"Index build: {index.BuildText}");
            }

            report.AppendLine(CultureInfo.InvariantCulture, $"Index: {index.State}, {index.MeshCount:N0} meshes");
            workspace.PreviewMode = StylePreviewMode.Mesh;
            await Task.Delay(500).ConfigureAwait(true);
            MeshViewport? viewport = null;
            for (var wait = 0; wait < 100 && viewport is null; wait++)
            {
                viewport = window.GetVisualDescendants().OfType<MeshViewport>().FirstOrDefault();
                await Task.Delay(100).ConfigureAwait(true);
            }

            if (viewport is null)
            {
                throw new InvalidOperationException("The Style page's 3D viewport was not found.");
            }
            var step = 0;
            foreach (var texture in textures)
            {
                var jobs = await index.FindJobsAsync([MeshPaths.CanonicalTexture(texture)], CancellationToken.None).ConfigureAwait(true);
                if (jobs.Count == 0)
                {
                    report.AppendLine(CultureInfo.InvariantCulture, $"SKIPPED {texture}: no job in the project.");
                    continue;
                }

                workspace.Compare.ShowJob(jobs[0]);
                await SettleAsync(mesh).ConfigureAwait(true);
                await SaveAsync(window, viewport, folder, $"{stem}-{++step}", mesh, report, $"texture {texture}").ConfigureAwait(true);
            }

            foreach (var path in meshPaths)
            {
                var found = await index.SearchMeshesAsync(Path.GetFileNameWithoutExtension(path), 10, CancellationToken.None).ConfigureAwait(true);
                var entry = found.FirstOrDefault(m => string.Equals(m.MeshPath, MeshPaths.CanonicalMesh(path), StringComparison.OrdinalIgnoreCase))
                    ?? new MeshEntry(MeshPaths.CanonicalMesh(path), "?", false, false);
                workspace.SearchText = Path.GetFileNameWithoutExtension(path);
                await workspace.SearchCommand.ExecuteAsync(null).ConfigureAwait(true);
                report.AppendLine(CultureInfo.InvariantCulture, $"Search '{workspace.SearchText}': {workspace.SearchResults.Count} result(s): {string.Join(", ", workspace.SearchResults.Take(6))}");
                await mesh.ShowMeshAsync(entry).ConfigureAwait(true);
                await SettleAsync(mesh).ConfigureAwait(true);
                await SaveAsync(window, viewport, folder, $"{stem}-{++step}", mesh, report, $"mesh {path}").ConfigureAwait(true);
            }

            if (viewport.Mesh is not null)
            {
                // Mouse input through the window's real input pipeline (hit testing, routing, capture), as a user's mouse would.
                await StyleInputCheck.RunAsync(window, viewport, workspace, report).ConfigureAwait(true);
                await SaveFrameAsync(viewport, Path.Combine(folder, $"{stem}-input-frame.png")).ConfigureAwait(true);
            }

            // The 2D view afterwards: the mode switch must not move the layout.
            workspace.PreviewMode = StylePreviewMode.Texture;
            await Task.Delay(800).ConfigureAwait(true);
            SaveWindow(window, Path.Combine(folder, $"{stem}-2d-window.png"));
        }
        catch (Exception ex)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"FAILED: {ex}");
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(folder, $"{stem}-report.txt"), report.ToString()).ConfigureAwait(true);
            window.Close();
        }
    }

    private static async Task SettleAsync(MeshPreviewViewModel mesh)
    {
        await Task.Delay(300).ConfigureAwait(true);
        for (var wait = 0; wait < 600 && (mesh.IsLoading || (mesh.Mesh is not null && mesh.PartTextures is null && mesh.Notice is null)); wait++)
        {
            await Task.Delay(100).ConfigureAwait(true);
        }

        await mesh.LastLoad.ConfigureAwait(true);
        await Task.Delay(500).ConfigureAwait(true);
    }

    private static async Task SaveAsync(Window window, MeshViewport viewport, string folder, string name, MeshPreviewViewModel mesh, StringBuilder report, string what)
    {
        report.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"== {what}");
        report.AppendLine(CultureInfo.InvariantCulture, $"List: {mesh.ListHeader}: {string.Join(" | ", mesh.Meshes.Select(m => m.Display))}");
        report.AppendLine(CultureInfo.InvariantCulture, $"Shown: {mesh.SelectedMesh?.MeshPath ?? "(none)"}; parts {mesh.Mesh?.Parts.Count ?? 0}; textures {(mesh.PartTextures is null ? "none" : "loaded")}");
        report.AppendLine(CultureInfo.InvariantCulture, $"After: {mesh.AfterState} ({mesh.AfterText}); notice: {mesh.Notice ?? "(none)"} [{mesh.NoticeAction}]");
        report.AppendLine(CultureInfo.InvariantCulture, $"Status: {mesh.Status}");
        if (mesh.Mesh is null)
        {
            SaveWindow(window, Path.Combine(folder, $"{name}-window.png"));
            return;
        }

        await SaveFrameAsync(viewport, Path.Combine(folder, $"{name}-frame.png")).ConfigureAwait(true);
        SaveWindow(window, Path.Combine(folder, $"{name}-window.png"));
    }

    private static async Task SaveFrameAsync(MeshViewport viewport, string path)
    {
        var frame = await viewport.CaptureNextFrameAsync().ConfigureAwait(true);
        using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(
            new PixelSize(frame.Width, frame.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
        using (var buffer = bitmap.Lock())
        {
            for (var y = 0; y < frame.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(frame.Rgba, y * frame.Width * 4, buffer.Address + (y * buffer.RowBytes), frame.Width * 4);
            }
        }

        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static void SaveWindow(Window window, string path)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
        bitmap.Render(window);
        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static string? Value(IReadOnlyList<string> args, string name) => Values(args, name).FirstOrDefault();

    private static List<string> Values(IReadOnlyList<string> args, string name)
    {
        var values = new List<string>();
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                values.Add(args[i + 1]);
            }
        }

        return values;
    }
}
