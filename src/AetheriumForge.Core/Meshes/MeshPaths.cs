using AetheriumForge.Core.Common;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// Canonical forms of the texture and mesh paths stored in NIFs and in the texture-to-mesh index.
/// </summary>
public static class MeshPaths
{
    /// <summary>The folder every texture path starts with.</summary>
    public const string TexturesPrefix = @"textures\";

    /// <summary>The folder every mesh path starts with.</summary>
    public const string MeshesPrefix = @"meshes\";

    /// <summary>The NIF file extension.</summary>
    public const string NifExtension = ".nif";

    private const string DataPrefix = @"data\";

    /// <summary>
    /// Canonicalises a texture path as written in a NIF: lowercase, backslashes, a leading <c>data\</c> removed and the <c>textures\</c>
    /// prefix added when missing.
    /// </summary>
    /// <param name="path">The path, for example <c>Clutter/Hay/Hay01.dds</c> or <c>Data\Textures\Clutter\Hay\Hay01.dds</c>.</param>
    /// <returns>The canonical path (for example <c>textures\clutter\hay\hay01.dds</c>), or an empty string for an empty slot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public static string CanonicalTexture(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var canonical = GamePath.Normalize(path.Replace('\0', ' '));
        if (canonical.Length == 0)
        {
            return string.Empty;
        }

        if (canonical.StartsWith(DataPrefix, StringComparison.Ordinal))
        {
            canonical = canonical[DataPrefix.Length..];
        }

        var absoluteIndex = canonical.IndexOf(@"\" + DataPrefix + TexturesPrefix, StringComparison.Ordinal);
        if (!canonical.StartsWith(TexturesPrefix, StringComparison.Ordinal) && absoluteIndex >= 0)
        {
            // Absolute paths left by an exporter, e.g. c:\games\skyrim\data\textures\x.dds.
            canonical = canonical[(absoluteIndex + 1 + DataPrefix.Length)..];
        }

        return canonical.StartsWith(TexturesPrefix, StringComparison.Ordinal) ? canonical : TexturesPrefix + canonical;
    }

    /// <summary>
    /// Canonicalises a mesh path: lowercase, backslashes, and the <c>meshes\</c> prefix added when missing.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The canonical path.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public static string CanonicalMesh(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var canonical = GamePath.Normalize(path);
        if (canonical.StartsWith(DataPrefix, StringComparison.Ordinal))
        {
            canonical = canonical[DataPrefix.Length..];
        }

        return canonical.StartsWith(MeshesPrefix, StringComparison.Ordinal) ? canonical : MeshesPrefix + canonical;
    }

    /// <summary>Returns whether a canonical resource path is a NIF under <c>meshes\</c>.</summary>
    /// <param name="canonicalPath">A canonical path.</param>
    /// <returns><see langword="true"/> for <c>meshes\...\*.nif</c>.</returns>
    public static bool IsMesh(string canonicalPath) =>
        canonicalPath is not null
        && canonicalPath.StartsWith(MeshesPrefix, StringComparison.Ordinal)
        && canonicalPath.EndsWith(NifExtension, StringComparison.Ordinal);
}
