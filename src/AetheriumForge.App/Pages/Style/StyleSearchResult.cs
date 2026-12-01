using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Meshes;

namespace AetheriumForge.App.Pages.Style;

/// <summary>One result of the Style page's search box: a finished texture or a mesh (M9d).</summary>
public sealed class StyleSearchResult
{
    private StyleSearchResult(CompareSampleViewModel? texture, MeshEntry? mesh)
    {
        Texture = texture;
        Mesh = mesh;
    }

    /// <summary>Gets the texture, or <see langword="null"/> for a mesh.</summary>
    public CompareSampleViewModel? Texture { get; }

    /// <summary>Gets the mesh, or <see langword="null"/> for a texture.</summary>
    public MeshEntry? Mesh { get; }

    /// <summary>Gets a value indicating whether this result is a mesh.</summary>
    public bool IsMesh => Mesh is not null;

    /// <summary>Gets the file name.</summary>
    public string Name => Texture?.Name ?? Path.GetFileName(Mesh!.MeshPath);

    /// <summary>Gets the full path, for the tooltip.</summary>
    public string FullPath => Texture?.FullPath ?? $"{Mesh!.MeshPath} ({Mesh.Origin}{(Mesh.IsVanilla ? ", vanilla" : string.Empty)})";

    /// <summary>Gets the kind label shown before the name.</summary>
    public string KindText => IsMesh ? "Mesh" : "Texture";

    /// <summary>Wraps a finished texture.</summary>
    /// <param name="texture">The texture.</param>
    /// <returns>The result.</returns>
    public static StyleSearchResult ForTexture(CompareSampleViewModel texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return new StyleSearchResult(texture, null);
    }

    /// <summary>Wraps a mesh.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <returns>The result.</returns>
    public static StyleSearchResult ForMesh(MeshEntry mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return new StyleSearchResult(null, mesh);
    }

    /// <inheritdoc />
    public override string ToString() => $"{KindText}: {Name}";
}
