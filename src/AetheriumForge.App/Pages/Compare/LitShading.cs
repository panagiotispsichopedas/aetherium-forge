using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.App.Pages.Compare;

/// <summary>
/// The "Lit" preview: a diffuse texture shaded by its tangent-space normal map under one directional light, so the before/after shows
/// roughly what the game will show (colour and relief together).
/// </summary>
public static class LitShading
{
    /// <summary>The light share that reaches every pixel regardless of its normal.</summary>
    public const double Ambient = 0.3;

    // From the top left, towards the viewer (DirectX normal maps: +Y points down the image).
    private static readonly (double X, double Y, double Z) _light = Normalize(-0.45, -0.45, 0.77);

    /// <summary>
    /// Shades <paramref name="diffuse"/> with <paramref name="normal"/>. The normal map is sampled at the matching relative position, so it
    /// may have another size than the diffuse. Z is rebuilt from X and Y (two-channel BC5 normal maps have no usable blue).
    /// </summary>
    /// <param name="diffuse">The colour texture.</param>
    /// <param name="normal">The tangent-space normal map.</param>
    /// <returns>A new opaque image the size of <paramref name="diffuse"/>.</returns>
    public static RgbaImage Shade(RgbaImage diffuse, RgbaImage normal)
    {
        ArgumentNullException.ThrowIfNull(diffuse);
        ArgumentNullException.ThrowIfNull(normal);

        var width = diffuse.Width;
        var height = diffuse.Height;
        var source = diffuse.Pixels;
        var normals = normal.Pixels;
        var pixels = new byte[source.Length];
        for (var y = 0; y < height; y++)
        {
            var ny = Math.Min(normal.Height - 1, (int)((long)y * normal.Height / height));
            for (var x = 0; x < width; x++)
            {
                var nx = Math.Min(normal.Width - 1, (int)((long)x * normal.Width / width));
                var n = ((ny * normal.Width) + nx) * 4;
                var shade = ShadeOf(normals[n], normals[n + 1]);
                var i = ((y * width) + x) * 4;
                pixels[i] = Scale(source[i], shade);
                pixels[i + 1] = Scale(source[i + 1], shade);
                pixels[i + 2] = Scale(source[i + 2], shade);
                pixels[i + 3] = 255;
            }
        }

        return new RgbaImage(width, height, pixels);
    }

    /// <summary>Returns the light factor (ambient plus diffuse) of a normal-map texel.</summary>
    /// <param name="red">The red channel (normal X).</param>
    /// <param name="green">The green channel (normal Y).</param>
    /// <returns>The factor, from <see cref="Ambient"/> to 1.</returns>
    internal static double ShadeOf(byte red, byte green)
    {
        // 128 is zero (the usual encoding of a flat normal); 255 is +1 and 0 about −1.
        var x = Math.Clamp((red - 128) / 127.0, -1.0, 1.0);
        var y = Math.Clamp((green - 128) / 127.0, -1.0, 1.0);
        var z = Math.Sqrt(Math.Max(0.0, 1.0 - (x * x) - (y * y)));
        var lambert = Math.Max(0.0, (x * _light.X) + (y * _light.Y) + (z * _light.Z));
        return Ambient + ((1.0 - Ambient) * lambert / _light.Z);
    }

    private static byte Scale(byte value, double factor) => (byte)Math.Clamp(Math.Round(value * factor), 0, 255);

    private static (double X, double Y, double Z) Normalize(double x, double y, double z)
    {
        var length = Math.Sqrt((x * x) + (y * y) + (z * z));
        return (x / length, y / length, z / length);
    }
}

/// <summary>
/// Pairs each diffuse texture with its tangent-space normal map (<c>name.dds</c> with <c>name_n.dds</c>), so the preview lists one item per
/// material instead of two.
/// </summary>
public static class TexturePairs
{
    /// <summary>
    /// Returns the textures to list: every texture except normal maps whose diffuse is in <paramref name="jobs"/>, each with its paired normal
    /// map (or <see langword="null"/>). Order follows <paramref name="jobs"/>.
    /// </summary>
    /// <param name="jobs">The jobs, for example one group's.</param>
    /// <returns>The primaries and their normal maps.</returns>
    public static IReadOnlyList<(JobRecord Primary, JobRecord? Normal)> Pair(IReadOnlyList<JobRecord> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        var normals = new Dictionary<string, JobRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in jobs)
        {
            if (DiffuseKeyOfNormal(job.Path) is { } key)
            {
                normals.TryAdd(key, job);
            }
        }

        var paired = new HashSet<long>();
        var result = new List<(JobRecord, JobRecord?)>(jobs.Count);
        foreach (var job in jobs)
        {
            if (DiffuseKeyOfNormal(job.Path) is null && normals.TryGetValue(KeyOf(job.Path), out var normal))
            {
                result.Add((job, normal));
                paired.Add(normal.Id);
            }
        }

        // Second pass keeps the original order and adds what is not paired (unpaired normals included).
        var output = new List<(JobRecord, JobRecord?)>(jobs.Count);
        var withNormal = result.ToDictionary(pair => pair.Item1.Id, pair => pair.Item2);
        foreach (var job in jobs)
        {
            if (paired.Contains(job.Id))
            {
                continue;
            }

            output.Add((job, withNormal.GetValueOrDefault(job.Id)));
        }

        return output;
    }

    /// <summary>Returns the diffuse key (<c>path without extension</c>) of a normal map path, or <see langword="null"/> when it is not one.</summary>
    /// <param name="path">The canonical path.</param>
    /// <returns>The key, or <see langword="null"/>.</returns>
    internal static string? DiffuseKeyOfNormal(string path)
    {
        if (TextureClassifier.GetKind(path) != TextureKind.Normal)
        {
            return null;
        }

        var key = KeyOf(path);
        return key.EndsWith("_n", StringComparison.OrdinalIgnoreCase) ? key[..^2] : null;
    }

    private static string KeyOf(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Length > 0 ? path[..^extension.Length] : path;
    }
}
