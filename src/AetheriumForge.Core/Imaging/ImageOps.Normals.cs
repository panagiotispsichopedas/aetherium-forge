namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Normal-map helpers for models that read and write only R and G (IMPLEMENTATION_GUIDE §9a, Normal-RG0-BC1).
/// </summary>
public static partial class ImageOps
{
    /// <summary>
    /// Returns a copy of <paramref name="rgb"/> with the third channel (B) set to 0: the input an <c>rg0</c> normal-map model expects.
    /// </summary>
    /// <param name="rgb">The planar RGB image, values 0–1; not modified.</param>
    /// <returns>A new image with B = 0.</returns>
    /// <exception cref="ArgumentException"><paramref name="rgb"/> has fewer than three channels.</exception>
    public static PlanarImage WithZeroBlue(PlanarImage rgb)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        if (rgb.Channels < 3)
        {
            throw new ArgumentException($"A normal map needs at least 3 channels, got {rgb.Channels}.", nameof(rgb));
        }

        var copy = new PlanarImage(rgb.Channels, rgb.Width, rgb.Height, (float[])rgb.Data.Clone());
        int plane = rgb.Width * rgb.Height;
        Array.Clear(copy.Data, 2 * plane, plane);
        return copy;
    }

    /// <summary>
    /// Rebuilds the Z component of a tangent-space normal map from X and Y, in place: with <c>x = 2R − 1</c> and <c>y = 2G − 1</c>,
    /// <c>B = (sqrt(max(0, 1 − x² − y²)) + 1) / 2</c>. R and G are kept as they are; <see cref="RenormalizeNormals"/> applies the normal
    /// strength and normalises afterwards (§10 step 6).
    /// </summary>
    /// <param name="rgb">The planar RGB normal map, values 0–1.</param>
    /// <exception cref="ArgumentException"><paramref name="rgb"/> has fewer than three channels.</exception>
    public static void RebuildNormalBlue(PlanarImage rgb)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        if (rgb.Channels < 3)
        {
            throw new ArgumentException($"A normal map needs at least 3 channels, got {rgb.Channels}.", nameof(rgb));
        }

        int width = rgb.Width;
        int plane = width * rgb.Height;
        float[] data = rgb.Data;
        Parallel.For(0, rgb.Height, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int p = row + x;
                float vx = (2f * data[p]) - 1f;
                float vy = (2f * data[plane + p]) - 1f;
                float vz = MathF.Sqrt(MathF.Max(0f, 1f - (vx * vx) - (vy * vy)));
                data[(2 * plane) + p] = (vz + 1f) * 0.5f;
            }
        });
    }

    /// <summary>
    /// Normalises a model-space normal map to unit vectors, in place: <c>v = 2·rgb − 1</c>, <c>v / |v|</c>, back to 0–1. Unlike
    /// <see cref="RenormalizeNormals"/> it applies no strength and no Z clamp, because a model-space normal may point any way. A zero
    /// vector is left as it is.
    /// </summary>
    /// <param name="rgb">The planar RGB normal map, values 0–1.</param>
    /// <exception cref="ArgumentException"><paramref name="rgb"/> has fewer than three channels.</exception>
    public static void NormalizeModelSpaceNormals(PlanarImage rgb)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        if (rgb.Channels < 3)
        {
            throw new ArgumentException($"A normal map needs at least 3 channels, got {rgb.Channels}.", nameof(rgb));
        }

        int width = rgb.Width;
        int plane = width * rgb.Height;
        float[] data = rgb.Data;
        Parallel.For(0, rgb.Height, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int p = row + x;
                float vx = (2f * data[p]) - 1f;
                float vy = (2f * data[plane + p]) - 1f;
                float vz = (2f * data[(2 * plane) + p]) - 1f;
                float length = MathF.Sqrt((vx * vx) + (vy * vy) + (vz * vz));
                if (length > 1e-6f)
                {
                    data[p] = ((vx / length) + 1f) * 0.5f;
                    data[plane + p] = ((vy / length) + 1f) * 0.5f;
                    data[(2 * plane) + p] = ((vz / length) + 1f) * 0.5f;
                }
            }
        });
    }
}
