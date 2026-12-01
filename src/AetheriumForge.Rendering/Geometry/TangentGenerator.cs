using System.Numerics;

namespace AetheriumForge.Rendering.Geometry;

/// <summary>
/// Derives per-vertex tangent frames from UVs (Lengyel's method) for meshes whose NIF carries no tangents.
/// </summary>
public static class TangentGenerator
{
    /// <summary>
    /// Computes one tangent per vertex: <c>xyz</c> is the unit tangent (along +U), orthogonal to the normal, and <c>w</c> is the
    /// handedness (+1 or -1) so that <c>bitangent = cross(normal, tangent) × w</c> points along +V.
    /// </summary>
    /// <param name="positions">Vertex positions.</param>
    /// <param name="normals">Unit vertex normals (same count as positions).</param>
    /// <param name="texCoords">UVs (same count as positions).</param>
    /// <param name="indices">Triangle list indices.</param>
    /// <returns>The tangents.</returns>
    /// <exception cref="ArgumentException">The arrays have different lengths or the index count is not a multiple of 3.</exception>
    public static Vector4[] Generate(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> texCoords, IReadOnlyList<int> indices)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(normals);
        ArgumentNullException.ThrowIfNull(texCoords);
        ArgumentNullException.ThrowIfNull(indices);
        if (normals.Count != positions.Count || texCoords.Count != positions.Count)
        {
            throw new ArgumentException("Positions, normals and UVs must have the same length.", nameof(normals));
        }

        if (indices.Count % 3 != 0)
        {
            throw new ArgumentException("The index count must be a multiple of 3.", nameof(indices));
        }

        var count = positions.Count;
        var tan = new Vector3[count];
        var bitan = new Vector3[count];

        for (var i = 0; i < indices.Count; i += 3)
        {
            int i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            var e1 = positions[i1] - positions[i0];
            var e2 = positions[i2] - positions[i0];
            var d1 = texCoords[i1] - texCoords[i0];
            var d2 = texCoords[i2] - texCoords[i0];
            var det = (d1.X * d2.Y) - (d2.X * d1.Y);
            if (MathF.Abs(det) < 1e-12f)
            {
                continue;
            }

            // Area weighting comes for free: the unnormalised vectors scale with the triangle size.
            var r = 1f / det;
            var sdir = ((e1 * d2.Y) - (e2 * d1.Y)) * r;
            var tdir = ((e2 * d1.X) - (e1 * d2.X)) * r;
            if (!float.IsFinite(sdir.X + sdir.Y + sdir.Z + tdir.X + tdir.Y + tdir.Z))
            {
                continue;
            }

            tan[i0] += sdir;
            tan[i1] += sdir;
            tan[i2] += sdir;
            bitan[i0] += tdir;
            bitan[i1] += tdir;
            bitan[i2] += tdir;
        }

        var result = new Vector4[count];
        for (var v = 0; v < count; v++)
        {
            var n = normals[v];

            // Gram-Schmidt: remove the normal component.
            var t = tan[v] - (n * Vector3.Dot(n, tan[v]));
            if (t.LengthSquared() < 1e-12f)
            {
                t = AnyPerpendicular(n);
            }

            t = Vector3.Normalize(t);
            var w = Vector3.Dot(Vector3.Cross(n, t), bitan[v]) < 0f ? -1f : 1f;
            result[v] = new Vector4(t, w);
        }

        return result;
    }

    /// <summary>
    /// Builds tangents from a NIF's tangent and bitangent arrays: orthogonalises the tangent against the normal and derives the handedness.
    /// </summary>
    /// <param name="normals">Unit normals.</param>
    /// <param name="tangents">Tangents from the file.</param>
    /// <param name="bitangents">Bitangents from the file, or empty (handedness +1).</param>
    /// <returns>The tangents.</returns>
    public static Vector4[] FromExisting(IReadOnlyList<Vector3> normals, IReadOnlyList<Vector3> tangents, IReadOnlyList<Vector3> bitangents)
    {
        ArgumentNullException.ThrowIfNull(normals);
        ArgumentNullException.ThrowIfNull(tangents);
        ArgumentNullException.ThrowIfNull(bitangents);

        var result = new Vector4[normals.Count];
        for (var v = 0; v < result.Length; v++)
        {
            var n = normals[v];
            var t = tangents[v] - (n * Vector3.Dot(n, tangents[v]));
            t = t.LengthSquared() < 1e-12f ? AnyPerpendicular(n) : Vector3.Normalize(t);
            var w = bitangents.Count == normals.Count && Vector3.Dot(Vector3.Cross(n, t), bitangents[v]) < 0f ? -1f : 1f;
            result[v] = new Vector4(t, w);
        }

        return result;
    }

    private static Vector3 AnyPerpendicular(Vector3 n)
    {
        var axis = MathF.Abs(n.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
        var p = Vector3.Cross(n, axis);
        return p.LengthSquared() < 1e-12f ? Vector3.UnitX : Vector3.Normalize(p);
    }
}
