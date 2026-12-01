using System.Globalization;
using System.Numerics;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Textures;

namespace AetheriumForge.Rendering.Geometry;

/// <summary>
/// Measures the data conventions of real meshes and textures (M9c): triangle winding, which of the NIF's tangent arrays follows +U,
/// the green-channel direction of a tangent-space normal map, and the channel order of a model-space (<c>_msn</c>) normal map. The
/// viewport defaults were chosen from these measurements on vanilla assets; the dev window prints them for any loaded mesh.
/// </summary>
public static class MeshConventionProbe
{
    /// <summary>
    /// Gets the share of triangle area whose counter-clockwise face normal agrees with the stored vertex normals: near 1 means
    /// counter-clockwise front faces, near 0 clockwise.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <returns>The share 0..1, or <see cref="float.NaN"/> when the part has no triangles with area.</returns>
    public static float CounterClockwiseShare(MeshPart part)
    {
        ArgumentNullException.ThrowIfNull(part);

        double agree = 0;
        double total = 0;
        for (var i = 0; i + 2 < part.Indices.Count; i += 3)
        {
            int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
            var face = Vector3.Cross(part.Positions[b] - part.Positions[a], part.Positions[c] - part.Positions[a]);
            var area = face.Length();
            if (area < 1e-12f)
            {
                continue;
            }

            var normal = part.Normals[a] + part.Normals[b] + part.Normals[c];
            total += area;
            if (Vector3.Dot(face, normal) > 0f)
            {
                agree += area;
            }
        }

        return total > 0 ? (float)(agree / total) : float.NaN;
    }

    /// <summary>
    /// Compares the NIF's tangent arrays with the UV directions derived from the geometry: the mean cosine between each stored array and
    /// dP/dU (the direction in which U grows) and dP/dV.
    /// </summary>
    /// <param name="part">The part (must have tangents and bitangents).</param>
    /// <returns>The four mean cosines, or <see langword="null"/> when the part has no stored tangent frame.</returns>
    public static TangentAlignment? MeasureTangents(MeshPart part)
    {
        ArgumentNullException.ThrowIfNull(part);

        var count = part.Positions.Count;
        if (part.Tangents.Count != count || part.Bitangents.Count != count || part.TexCoords.Count != count)
        {
            return null;
        }

        var dpdu = new Vector3[count];
        var dpdv = new Vector3[count];
        for (var i = 0; i + 2 < part.Indices.Count; i += 3)
        {
            int i0 = part.Indices[i], i1 = part.Indices[i + 1], i2 = part.Indices[i + 2];
            var e1 = part.Positions[i1] - part.Positions[i0];
            var e2 = part.Positions[i2] - part.Positions[i0];
            var d1 = part.TexCoords[i1] - part.TexCoords[i0];
            var d2 = part.TexCoords[i2] - part.TexCoords[i0];
            var det = (d1.X * d2.Y) - (d2.X * d1.Y);
            if (MathF.Abs(det) < 1e-12f)
            {
                continue;
            }

            var u = ((e1 * d2.Y) - (e2 * d1.Y)) / det;
            var v = ((e2 * d1.X) - (e1 * d2.X)) / det;
            foreach (var index in (ReadOnlySpan<int>)[i0, i1, i2])
            {
                dpdu[index] += u;
                dpdv[index] += v;
            }
        }

        double tu = 0, tv = 0, bu = 0, bv = 0;
        var n = 0;
        for (var v = 0; v < count; v++)
        {
            if (dpdu[v].LengthSquared() < 1e-20f || dpdv[v].LengthSquared() < 1e-20f || part.Tangents[v].LengthSquared() < 1e-12f || part.Bitangents[v].LengthSquared() < 1e-12f)
            {
                continue;
            }

            var u = Vector3.Normalize(dpdu[v]);
            var w = Vector3.Normalize(dpdv[v]);
            var t = Vector3.Normalize(part.Tangents[v]);
            var b = Vector3.Normalize(part.Bitangents[v]);
            if (!float.IsFinite(u.X + u.Y + u.Z + w.X + w.Y + w.Z + t.X + t.Y + t.Z + b.X + b.Y + b.Z))
            {
                continue;
            }

            tu += Vector3.Dot(t, u);
            tv += Vector3.Dot(t, w);
            bu += Vector3.Dot(b, u);
            bv += Vector3.Dot(b, w);
            n++;
        }

        return n == 0 ? null : new TangentAlignment((float)(tu / n), (float)(tv / n), (float)(bu / n), (float)(bv / n), n);
    }

    /// <summary>
    /// Estimates the green-channel direction of a tangent-space normal map from the integrability of its slope field: a normal map of a
    /// real surface is the gradient of a height field, which has no curl. With the wrong green direction the field picks up curl
    /// wherever the relief is not separable in X and Y, so the convention with the smaller relative curl is the right one.
    /// </summary>
    /// <param name="normalMap">The normal map (RGB = XYZ).</param>
    /// <returns>The relative curl for "green up" (+Y towards the top of the image) and "green down", lower is better.</returns>
    public static (float GreenUpCurl, float GreenDownCurl) MeasureGreenCurl(TextureImage normalMap)
    {
        ArgumentNullException.ThrowIfNull(normalMap);

        int width = normalMap.Width, height = normalMap.Height;
        if (width < 3 || height < 3)
        {
            return (float.NaN, float.NaN);
        }

        // Slopes in image coordinates (x right, y up): p = dh/dx, q = dh/dy_up for a green-up map.
        var p = new float[width * height];
        var q = new float[width * height];
        for (var i = 0; i < p.Length; i++)
        {
            var nx = (normalMap.Rgba[i * 4] / 127.5f) - 1f;
            var ny = (normalMap.Rgba[(i * 4) + 1] / 127.5f) - 1f;
            var nz = MathF.Sqrt(MathF.Max(1f - (nx * nx) - (ny * ny), 0.05f));
            p[i] = -nx / nz;
            q[i] = -ny / nz;
        }

        double curlUp = 0, curlDown = 0, slope = 0;
        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                var i = (y * width) + x;

                // d/dy_up = -d/drow.
                var dqdx = (q[i + 1] - q[i - 1]) / 2f;
                var dpdy = -(p[i + width] - p[i - width]) / 2f;
                curlUp += (dqdx - dpdy) * (dqdx - dpdy);
                curlDown += (-dqdx - dpdy) * (-dqdx - dpdy);
                var dpdx = (p[i + 1] - p[i - 1]) / 2f;
                var dqdy = -(q[i + width] - q[i - width]) / 2f;
                slope += (dpdx * dpdx) + (dqdy * dqdy) + (dpdy * dpdy) + (dqdx * dqdx);
            }
        }

        return slope <= 0 ? (float.NaN, float.NaN) : ((float)Math.Sqrt(curlUp / slope), (float)Math.Sqrt(curlDown / slope));
    }

    /// <summary>
    /// Finds the channel mapping of a model-space normal map: tries every signed permutation of R, G and B as X, Y and Z and returns them
    /// ordered by the mean cosine between the decoded map normal (sampled at each vertex's UV) and the vertex normal.
    /// </summary>
    /// <param name="part">The part (its normals are in model space).</param>
    /// <param name="normalMap">The model-space normal map.</param>
    /// <returns>The mappings, best first, as text like <c>X=+R Y=+B Z=+G</c> with their mean cosine.</returns>
    public static IReadOnlyList<(string Mapping, float MeanCosine)> FitModelSpaceChannels(MeshPart part, TextureImage normalMap)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(normalMap);

        var samples = new List<(Vector3 Map, Vector3 Normal)>();
        for (var v = 0; v < part.Positions.Count && v < part.TexCoords.Count; v++)
        {
            var uv = part.TexCoords[v];
            var x = (int)Math.Clamp((uv.X - MathF.Floor(uv.X)) * normalMap.Width, 0, normalMap.Width - 1);
            var y = (int)Math.Clamp((uv.Y - MathF.Floor(uv.Y)) * normalMap.Height, 0, normalMap.Height - 1);
            var o = ((y * normalMap.Width) + x) * 4;
            var map = new Vector3(normalMap.Rgba[o], normalMap.Rgba[o + 1], normalMap.Rgba[o + 2]) / 127.5f - Vector3.One;
            if (map.LengthSquared() > 1e-4f)
            {
                samples.Add((Vector3.Normalize(map), part.Normals[v]));
            }
        }

        var results = new List<(string, float)>();
        if (samples.Count == 0)
        {
            return results;
        }

        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        const string Channels = "RGB";
        foreach (var order in orders)
        {
            for (var signs = 0; signs < 8; signs++)
            {
                var sx = (signs & 1) != 0 ? -1f : 1f;
                var sy = (signs & 2) != 0 ? -1f : 1f;
                var sz = (signs & 4) != 0 ? -1f : 1f;
                double sum = 0;
                foreach (var (map, normal) in samples)
                {
                    var mapped = new Vector3(sx * Component(map, order[0]), sy * Component(map, order[1]), sz * Component(map, order[2]));
                    sum += Vector3.Dot(mapped, normal);
                }

                var name = string.Create(CultureInfo.InvariantCulture, $"X={Sign(sx)}{Channels[order[0]]} Y={Sign(sy)}{Channels[order[1]]} Z={Sign(sz)}{Channels[order[2]]}");
                results.Add((name, (float)(sum / samples.Count)));
            }
        }

        return [.. results.OrderByDescending(r => r.Item2)];
    }

    private static float Component(Vector3 v, int index) => index switch
    {
        0 => v.X,
        1 => v.Y,
        _ => v.Z,
    };

    private static char Sign(float s) => s < 0 ? '-' : '+';
}

/// <summary>
/// Mean cosines between the NIF's stored tangent arrays and the UV directions of the geometry.
/// </summary>
/// <param name="TangentVsU">Stored "tangent" array vs dP/dU.</param>
/// <param name="TangentVsV">Stored "tangent" array vs dP/dV.</param>
/// <param name="BitangentVsU">Stored "bitangent" array vs dP/dU.</param>
/// <param name="BitangentVsV">Stored "bitangent" array vs dP/dV.</param>
/// <param name="Vertices">Vertices measured.</param>
public sealed record TangentAlignment(float TangentVsU, float TangentVsV, float BitangentVsU, float BitangentVsV, int Vertices);
