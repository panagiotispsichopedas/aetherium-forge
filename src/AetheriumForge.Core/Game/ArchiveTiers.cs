using AetheriumForge.Core.Common;

namespace AetheriumForge.Core.Game;

/// <summary>
/// Splits a profile's archives into the base tier (shipped with the game) and the mod tier (IMPLEMENTATION_GUIDE §5).
/// </summary>
/// <remarks>
/// Base archives are the INI archive list, then the archives of the implicit masters and of the Creation Club plugins listed in
/// <c>Skyrim.ccc</c>, in load order. Mod archives are the archives of every other active plugin, in load order. Within each tier a later
/// archive wins over an earlier one, every mod archive wins over every base archive, and loose files win over both.
/// </remarks>
public static class ArchiveTiers
{
    /// <summary>
    /// Splits the archives of <paramref name="profile"/> into the base and mod tiers.
    /// </summary>
    /// <param name="profile">The loaded game profile.</param>
    /// <returns>The base archives and the mod archives, each in priority order (lowest first).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is <see langword="null"/>.</exception>
    public static (IReadOnlyList<string> BaseArchives, IReadOnlyList<string> ModArchives) Split(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var gameFolder = Path.GetDirectoryName(Path.GetFullPath(profile.DataFolder)) ?? profile.DataFolder;
        var cccPath = Path.Combine(gameFolder, GameProfileLoader.CccFileName);
        var basePlugins = new HashSet<string>(LoadOrderBuilder.ImplicitMasters, GamePath.Comparer);
        if (File.Exists(cccPath))
        {
            basePlugins.UnionWith(PluginListParser.ParseCcc(File.ReadAllText(cccPath)));
        }

        bool Exists(string name) => File.Exists(Path.Combine(profile.DataFolder, name));

        var baseLoadOrder = profile.LoadOrder.Where(basePlugins.Contains).ToList();
        var baseArchives = new List<string>(profile.IniArchives);
        foreach (var archive in PluginArchives.For(baseLoadOrder, Exists))
        {
            if (!baseArchives.Contains(archive, GamePath.Comparer))
            {
                baseArchives.Add(archive);
            }
        }

        var modArchives = profile.PluginArchives
            .Where(a => !baseArchives.Contains(a, GamePath.Comparer))
            .ToList();

        return (baseArchives, modArchives);
    }
}
