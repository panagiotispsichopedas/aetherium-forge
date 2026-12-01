using AetheriumForge.App.Services;
using AetheriumForge.Core.Projects;

namespace AetheriumForge.App.Dev;

/// <summary>
/// Finds the project the <c>--dev-3d</c> window opens without <c>--project</c>, the way the main app does: the shell's last project
/// (<see cref="IAppSettingsStore"/>, the same store and key <see cref="ProjectSession"/> reopens at start), then the most recent project
/// in its recent list, then the folder the dev window itself opened last. Only folders that hold a <c>forge.db</c> count.
/// </summary>
internal static class DevLastProject
{
    /// <summary>The app settings key where the dev window remembers the project it opened last.</summary>
    public const string DevKey = "preview.devLastProject";

    /// <summary>Resolves the project folder.</summary>
    /// <param name="store">The shell's settings store (last and recent projects), or <see langword="null"/>.</param>
    /// <param name="database">The app settings table (the dev window's own key), or <see langword="null"/>.</param>
    /// <param name="isProject">Tells whether a folder is a project; defaults to "has a forge.db".</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The folder, or <see langword="null"/> when no candidate is a project.</returns>
    public static async Task<string?> ResolveAsync(IAppSettingsStore? store, IAppSettingsDatabase? database, Func<string, bool>? isProject = null, CancellationToken cancellationToken = default)
    {
        isProject ??= IsProjectFolder;
        var candidates = new List<string>();
        if (store is not null)
        {
            var settings = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (settings.LastProject is { } last)
            {
                candidates.Add(last);
            }

            candidates.AddRange(settings.RecentProjects);
        }

        if (database is not null && await database.GetAsync(DevKey, cancellationToken).ConfigureAwait(false) is { } dev)
        {
            candidates.Add(dev);
        }

        return candidates.Where(c => !string.IsNullOrWhiteSpace(c)).FirstOrDefault(isProject);
    }

    /// <summary>Remembers the project the dev window opened.</summary>
    /// <param name="database">The app settings table.</param>
    /// <param name="projectFolder">The folder.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the folder is stored.</returns>
    public static Task RememberAsync(IAppSettingsDatabase database, string projectFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        return database.SetAsync(new Dictionary<string, string?> { [DevKey] = projectFolder }, cancellationToken);
    }

    /// <summary>Gets whether a folder holds a project database.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns><see langword="true"/> when <c>forge.db</c> exists in it.</returns>
    public static bool IsProjectFolder(string folder) => File.Exists(Path.Combine(folder, ProjectLayout.DatabaseFileName));
}
