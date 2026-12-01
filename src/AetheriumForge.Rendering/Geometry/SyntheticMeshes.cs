using System.Numerics;
using AetheriumForge.Core.Meshes;

namespace AetheriumForge.Rendering.Geometry;

/// <summary>
/// Procedural test meshes for the viewport (used until the NIF reader lands, and for the dev window). No tangents are set, so the
/// renderer's UV-derived tangents are exercised. Triangles wind counter-clockwise seen from outside.
/// </summary>
public static class SyntheticMeshes
{
    /// <summary>Gets a plain opaque material with typical Skyrim specular values.</summary>
    public static MeshMaterial DefaultMaterial { get; } = new(
        new Dictionary<TextureSlot, string>
        {
            [TextureSlot.Diffuse] = @"textures\synthetic\diffuse.dds",
            [TextureSlot.Normal] = @"textures\synthetic\diffuse_n.dds",
        },
        SpecularColor: Vector3.One,
        SpecularStrength: 1f,
        Glossiness: 40f,
        EmissiveColor: Vector3.Zero,
        EmissiveMultiple: 0f,
        Alpha: 1f,
        AlphaTestThreshold: null,
        AlphaBlend: false,
        TwoSided: false,
        ModelSpaceNormals: false);

    /// <summary>Builds a UV sphere centred on the origin.</summary>
    /// <param name="radius">Radius.</param>
    /// <param name="segments">Segments around the equator (at least 3).</param>
    /// <param name="rings">Rings from pole to pole (at least 2). Triangle count is <c>2 × segments × (rings - 1)</c>.</param>
    /// <returns>The mesh.</returns>
    public static PreviewMesh Sphere(float radius = 50f, int segments = 64, int rings = 32)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 3);
        ArgumentOutOfRangeException.ThrowIfLessThan(rings, 2);

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        for (var r = 0; r <= rings; r++)
        {
            var v = (float)r / rings;
            var theta = v * MathF.PI;
            for (var s = 0; s <= segments; s++)
            {
                var u = (float)s / segments;
                var phi = u * MathF.PI * 2f;
                var n = new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Sin(theta) * MathF.Sin(phi), MathF.Cos(theta));
                positions.Add(n * radius);
                normals.Add(n);

                // Wrap the texture twice around so the texel density is roughly square.
                uvs.Add(new Vector2(u * 2f, v));
            }
        }

        var indices = new List<int>();
        var stride = segments + 1;
        for (var r = 0; r < rings; r++)
        {
            for (var s = 0; s < segments; s++)
            {
                var a = (r * stride) + s;
                var b = a + stride;

                // Skip the degenerate triangle at each pole.
                if (r != 0)
                {
                    indices.AddRange([a, b, a + 1]);
                }

                if (r != rings - 1)
                {
                    indices.AddRange([a + 1, b, b + 1]);
                }
            }
        }

        return Wrap("synthetic:sphere", positions, normals, uvs, indices, new Vector3(-radius), new Vector3(radius));
    }

    /// <summary>Builds an axis-aligned cube centred on the origin, each face mapped to the full texture.</summary>
    /// <param name="size">Edge length.</param>
    /// <returns>The mesh.</returns>
    public static PreviewMesh Cube(float size = 80f)
    {
        var h = size / 2f;
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();

        // (normal, U axis, V axis): V points down the texture, as in D3D.
        (Vector3 N, Vector3 U, Vector3 V)[] faces =
        [
            (Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ),
            (-Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ),
            (Vector3.UnitY, -Vector3.UnitX, -Vector3.UnitZ),
            (-Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
            (Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitY),
            (-Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
        ];

        foreach (var (n, u, v) in faces)
        {
            var start = positions.Count;
            foreach (var (su, sv) in new[] { (0f, 0f), (1f, 0f), (1f, 1f), (0f, 1f) })
            {
                positions.Add((n * h) + (u * ((su * 2f) - 1f) * h) + (v * ((sv * 2f) - 1f) * h));
                normals.Add(n);
                uvs.Add(new Vector2(su, sv));
            }

            // U × V = -N for these faces, so (0, 2, 1) is counter-clockwise seen from outside.
            indices.AddRange([start, start + 2, start + 1, start, start + 3, start + 2]);
        }

        return Wrap("synthetic:cube", positions, normals, uvs, indices, new Vector3(-h), new Vector3(h));
    }

    /// <summary>Builds a square plane in the XY plane with a bumpy height field, facing +Z.</summary>
    /// <param name="size">Edge length.</param>
    /// <param name="divisions">Grid divisions per side (at least 1).</param>
    /// <param name="bumpHeight">Amplitude of the bumps.</param>
    /// <returns>The mesh.</returns>
    public static PreviewMesh BumpyPlane(float size = 120f, int divisions = 96, float bumpHeight = 6f)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(divisions, 1);

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var h = size / 2f;
        var k = MathF.PI * 2f * 3f / size;

        float Height(float x, float y) => bumpHeight * MathF.Sin(x * k) * MathF.Cos(y * k * 0.75f);

        for (var j = 0; j <= divisions; j++)
        {
            for (var i = 0; i <= divisions; i++)
            {
                var u = (float)i / divisions;
                var v = (float)j / divisions;
                var x = -h + (u * size);
                var y = h - (v * size);
                positions.Add(new Vector3(x, y, Height(x, y)));

                // Analytic normal of z = f(x, y).
                var dx = bumpHeight * k * MathF.Cos(x * k) * MathF.Cos(y * k * 0.75f);
                var dy = -bumpHeight * k * 0.75f * MathF.Sin(x * k) * MathF.Sin(y * k * 0.75f);
                normals.Add(Vector3.Normalize(new Vector3(-dx, -dy, 1f)));
                uvs.Add(new Vector2(u * 2f, v * 2f));
            }
        }

        var indices = new List<int>();
        var stride = divisions + 1;
        for (var j = 0; j < divisions; j++)
        {
            for (var i = 0; i < divisions; i++)
            {
                var a = (j * stride) + i;
                var b = a + stride;

                // Rows go towards -Y, so (a, b, a+1) is counter-clockwise seen from +Z.
                indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
            }
        }

        return Wrap("synthetic:bumpy-plane", positions, normals, uvs, indices, new Vector3(-h, -h, -bumpHeight), new Vector3(h, h, bumpHeight));
    }

    private static PreviewMesh Wrap(string name, List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, List<int> indices, Vector3 min, Vector3 max)
    {
        var part = new MeshPart(name, positions, normals, [], [], uvs, [], indices, DefaultMaterial);
        return new PreviewMesh(name, [part], min, max, []);
    }
}
