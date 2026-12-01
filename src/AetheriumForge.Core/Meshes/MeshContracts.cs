using System.Numerics;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// Texture slots of a Skyrim SE <c>BSShaderTextureSet</c>, in file order (M9 3D preview).
/// </summary>
public enum TextureSlot
{
    /// <summary>Slot 0: diffuse (colour + alpha).</summary>
    Diffuse = 0,

    /// <summary>Slot 1: tangent-space normal map; specular strength in alpha.</summary>
    Normal = 1,

    /// <summary>Slot 2: glow / skin tint / detail, depending on the shader type.</summary>
    Glow = 2,

    /// <summary>Slot 3: height (parallax).</summary>
    Height = 3,

    /// <summary>Slot 4: environment cube map.</summary>
    Environment = 4,

    /// <summary>Slot 5: environment mask.</summary>
    EnvironmentMask = 5,

    /// <summary>Slot 6: multilayer inner layer / face tint.</summary>
    Inner = 6,

    /// <summary>Slot 7: backlight / specular.</summary>
    Backlight = 7,
}

/// <summary>
/// The material of one mesh part, simplified from <c>BSLightingShaderProperty</c> and <c>NiAlphaProperty</c>.
/// </summary>
/// <param name="Textures">Texture paths by slot, canonical (lowercase, backslashes, starting with <c>textures\</c>); missing slots are absent.</param>
/// <param name="SpecularColor">Specular colour (linear RGB).</param>
/// <param name="SpecularStrength">Specular strength multiplier.</param>
/// <param name="Glossiness">Specular power.</param>
/// <param name="EmissiveColor">Emissive colour (linear RGB).</param>
/// <param name="EmissiveMultiple">Emissive multiplier.</param>
/// <param name="Alpha">Material alpha (0..1).</param>
/// <param name="AlphaTestThreshold">Alpha-test cutoff 0..255, or <see langword="null"/> when alpha testing is off.</param>
/// <param name="AlphaBlend">Whether alpha blending is on.</param>
/// <param name="TwoSided">Whether back faces are drawn.</param>
/// <param name="ModelSpaceNormals">Whether the normal map is model-space (<c>_msn</c>) instead of tangent-space.</param>
public sealed record MeshMaterial(
    IReadOnlyDictionary<TextureSlot, string> Textures,
    Vector3 SpecularColor,
    float SpecularStrength,
    float Glossiness,
    Vector3 EmissiveColor,
    float EmissiveMultiple,
    float Alpha,
    byte? AlphaTestThreshold,
    bool AlphaBlend,
    bool TwoSided,
    bool ModelSpaceNormals);

/// <summary>
/// One drawable part of a mesh, already flattened to model space and ready to upload to the GPU.
/// </summary>
/// <param name="Name">Block name from the NIF (for the mesh picker and logs).</param>
/// <param name="Positions">Vertex positions (model space, after the node transforms are applied).</param>
/// <param name="Normals">Vertex normals (model space, unit length).</param>
/// <param name="Tangents">Vertex tangents (model space), or empty when the NIF has none (the renderer derives them from UVs).</param>
/// <param name="Bitangents">Vertex bitangents (model space), or empty when the NIF has none.</param>
/// <param name="TexCoords">UV coordinates, one per vertex.</param>
/// <param name="VertexColors">Vertex colours (RGBA, 0..1), or empty when the NIF has none.</param>
/// <param name="Indices">Triangle list indices.</param>
/// <param name="Material">The part's material.</param>
public sealed record MeshPart(
    string Name,
    IReadOnlyList<Vector3> Positions,
    IReadOnlyList<Vector3> Normals,
    IReadOnlyList<Vector3> Tangents,
    IReadOnlyList<Vector3> Bitangents,
    IReadOnlyList<Vector2> TexCoords,
    IReadOnlyList<Vector4> VertexColors,
    IReadOnlyList<int> Indices,
    MeshMaterial Material);

/// <summary>
/// A mesh ready for the 3D preview.
/// </summary>
/// <param name="SourcePath">Canonical mesh path, for example <c>meshes\clutter\haybale01.nif</c>.</param>
/// <param name="Parts">Drawable parts.</param>
/// <param name="BoundsMin">Minimum corner of the model-space bounding box.</param>
/// <param name="BoundsMax">Maximum corner of the model-space bounding box.</param>
/// <param name="Warnings">Blocks or features that were skipped (unsupported block types, skinning, …).</param>
public sealed record PreviewMesh(string SourcePath, IReadOnlyList<MeshPart> Parts, Vector3 BoundsMin, Vector3 BoundsMax, IReadOnlyList<string> Warnings);

/// <summary>
/// One mesh that uses a texture, from the texture-to-mesh index.
/// </summary>
/// <param name="MeshPath">Canonical mesh path.</param>
/// <param name="Origin">The archive or loose-file origin that wins for this mesh in the load order.</param>
/// <param name="IsVanilla">Whether the winning copy comes from a vanilla archive.</param>
/// <param name="Slot">The slot the texture is bound to in that mesh.</param>
public sealed record MeshUsage(string MeshPath, string Origin, bool IsVanilla, TextureSlot Slot);

/// <summary>
/// One indexed mesh, from a mesh-name search (<see cref="TextureMeshIndex.SearchMeshesAsync"/>).
/// </summary>
/// <param name="MeshPath">Canonical mesh path.</param>
/// <param name="Origin">The archive or loose-file origin that wins for this mesh in the load order.</param>
/// <param name="IsVanilla">Whether the winning copy comes from a vanilla archive.</param>
/// <param name="IsLegacy">Whether it is a Skyrim LE mesh, which the preview cannot draw.</param>
public sealed record MeshEntry(string MeshPath, string Origin, bool IsVanilla, bool IsLegacy);

/// <summary>
/// Reads a Skyrim SE NIF into a <see cref="PreviewMesh"/>.
/// </summary>
public interface INifReader
{
    /// <summary>
    /// Parses a NIF.
    /// </summary>
    /// <param name="meshPath">Canonical mesh path (stored on the result).</param>
    /// <param name="data">The NIF bytes.</param>
    /// <returns>The mesh; unsupported blocks are skipped and listed in <see cref="PreviewMesh.Warnings"/>.</returns>
    /// <exception cref="InvalidDataException">The data is not a NIF the reader understands.</exception>
    PreviewMesh Read(string meshPath, ReadOnlySpan<byte> data);
}

/// <summary>
/// Answers "which meshes use this texture" for a project (built from the load order's winning meshes).
/// </summary>
public interface ITextureMeshIndex
{
    /// <summary>
    /// Gets the meshes that use a texture, vanilla first.
    /// </summary>
    /// <param name="texturePath">Canonical texture path.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The usages; empty when no mesh uses the texture.</returns>
    Task<IReadOnlyList<MeshUsage>> FindMeshesAsync(string texturePath, CancellationToken cancellationToken);

    /// <summary>
    /// Loads the winning copy of a mesh as bytes.
    /// </summary>
    /// <param name="meshPath">Canonical mesh path.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The NIF bytes, or <see langword="null"/> when the mesh is not found.</returns>
    Task<byte[]?> LoadMeshAsync(string meshPath, CancellationToken cancellationToken);
}
