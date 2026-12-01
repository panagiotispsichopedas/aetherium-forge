using System.Numerics;
using AetheriumForge.Core.Meshes;

namespace AetheriumForge.Rendering.Geometry;

/// <summary>
/// One mesh part flattened to an interleaved vertex buffer and a 32-bit index buffer, ready for upload.
/// </summary>
/// <param name="Vertices">Interleaved vertices, <see cref="FloatsPerVertex"/> floats each (see <see cref="Build"/>).</param>
/// <param name="Indices">Triangle list indices.</param>
/// <param name="Material">The part's material.</param>
/// <param name="Name">The part's name.</param>
public sealed record GpuMeshData(float[] Vertices, uint[] Indices, MeshMaterial Material, string Name)
{
    /// <summary>Floats per vertex: position 3, normal 3, tangent 4, UV 2, colour 4.</summary>
    public const int FloatsPerVertex = 16;

    /// <summary>Byte stride of one vertex.</summary>
    public const int StrideBytes = FloatsPerVertex * sizeof(float);

    /// <summary>Float offset of the normal.</summary>
    public const int NormalOffset = 3;

    /// <summary>Float offset of the tangent.</summary>
    public const int TangentOffset = 6;

    /// <summary>Float offset of the UV.</summary>
    public const int TexCoordOffset = 10;

    /// <summary>Float offset of the vertex colour.</summary>
    public const int ColorOffset = 12;

    /// <summary>Gets the number of vertices.</summary>
    public int VertexCount => Vertices.Length / FloatsPerVertex;

    /// <summary>
    /// Flattens a mesh part. Tangents come from the part when present, otherwise they are derived from UVs; missing UVs become (0, 0)
    /// and missing vertex colours become white.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <param name="nifTangentsSwapped">
    /// Whether the part's <see cref="MeshPart.Bitangents"/> array holds the +U tangent and <see cref="MeshPart.Tangents"/> the +V
    /// direction, as Skyrim SE NIFs store them (measured in M9c: the stored "bitangent" follows dP/dU with a mean cosine of 0.98 on
    /// vanilla meshes). Turn it off only to debug.
    /// </param>
    /// <returns>The GPU data.</returns>
    /// <exception cref="ArgumentException">The part's normals do not match its positions, or an index is out of range.</exception>
    public static GpuMeshData Build(MeshPart part, bool nifTangentsSwapped = true)
    {
        ArgumentNullException.ThrowIfNull(part);

        var count = part.Positions.Count;
        if (part.Normals.Count != count)
        {
            throw new ArgumentException($"Part '{part.Name}' has {part.Normals.Count} normals for {count} positions.", nameof(part));
        }

        var indices = new uint[part.Indices.Count];
        for (var i = 0; i < indices.Length; i++)
        {
            var index = part.Indices[i];
            if ((uint)index >= (uint)count)
            {
                throw new ArgumentException($"Part '{part.Name}' index {index} is out of range (vertex count {count}).", nameof(part));
            }

            indices[i] = (uint)index;
        }

        var uvs = part.TexCoords.Count == count ? part.TexCoords : new Vector2[count];
        var tangents = part.Tangents.Count == count
            ? nifTangentsSwapped && part.Bitangents.Count == count
                ? TangentGenerator.FromExisting(part.Normals, part.Bitangents, part.Tangents)
                : TangentGenerator.FromExisting(part.Normals, part.Tangents, part.Bitangents)
            : TangentGenerator.Generate(part.Positions, part.Normals, uvs, part.Indices);
        var hasColors = part.VertexColors.Count == count;

        var vertices = new float[count * FloatsPerVertex];
        for (var v = 0; v < count; v++)
        {
            var o = v * FloatsPerVertex;
            var p = part.Positions[v];
            var n = part.Normals[v];
            var t = tangents[v];
            var uv = uvs[v];
            var c = hasColors ? part.VertexColors[v] : Vector4.One;
            vertices[o] = p.X;
            vertices[o + 1] = p.Y;
            vertices[o + 2] = p.Z;
            vertices[o + 3] = n.X;
            vertices[o + 4] = n.Y;
            vertices[o + 5] = n.Z;
            vertices[o + 6] = t.X;
            vertices[o + 7] = t.Y;
            vertices[o + 8] = t.Z;
            vertices[o + 9] = t.W;
            vertices[o + 10] = uv.X;
            vertices[o + 11] = uv.Y;
            vertices[o + 12] = c.X;
            vertices[o + 13] = c.Y;
            vertices[o + 14] = c.Z;
            vertices[o + 15] = c.W;
        }

        return new GpuMeshData(vertices, indices, part.Material, part.Name);
    }
}
