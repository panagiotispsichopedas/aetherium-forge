using AetheriumForge.Core.Imaging;

namespace AetheriumForge.Core.Tests.Imaging;

/// <summary>
/// Synthetic textures for the quality tests (never Bethesda data): a textured source and a fake model output that drifts darker,
/// loses local contrast and adds detail above the source Nyquist, like the measured realesrgan-x4plus behaviour.
/// </summary>
internal static class SyntheticTexture
{
    /// <summary>
    /// Builds a textured RGB source: a few sinusoids below the Nyquist plus per-pixel noise, values about 0.15–0.85.
    /// </summary>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="seed">The noise seed.</param>
    /// <returns>A 3-channel planar image.</returns>
    public static PlanarImage Source(int width, int height, int seed = 7)
    {
        var random = new Random(seed);
        var noise = new float[3 * width * height];
        for (int i = 0; i < noise.Length; i++)
        {
            noise[i] = (float)(random.NextDouble() - 0.5);
        }

        return ImagingTestData.Planar(3, width, height, (c, x, y) =>
        {
            double u = (double)x / width;
            double v = (double)y / height;
            double value = 0.5
                + (0.12 * Math.Sin(2 * Math.PI * ((3 * u) + (2 * v) + c)))
                + (0.08 * Math.Sin(2 * Math.PI * ((width / 5.0 * u) - (height / 7.0 * v))))
                + (0.1 * noise[(((c * height) + y) * width) + x]);
            return (float)Math.Clamp(value - (0.05 * c), 0.0, 1.0);
        });
    }

    /// <summary>
    /// Builds a fake model output at <paramref name="scale"/>× the source: the Lanczos upscale darkened by 4 % and pulled towards its
    /// local mean (lower contrast), plus fine noise at the output resolution (new detail).
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="scale">The integer scale.</param>
    /// <param name="seed">The noise seed.</param>
    /// <returns>The fake model output.</returns>
    public static PlanarImage FakeModel(PlanarImage source, int scale, int seed = 11)
    {
        PlanarImage lanczos = ImageOps.Resize(source, source.Width * scale, source.Height * scale, ResizeFilter.Lanczos3);
        PlanarImage blurred = ImageOps.Resize(ImageOps.Resize(source, Math.Max(1, source.Width / 2), Math.Max(1, source.Height / 2), ResizeFilter.Bicubic), lanczos.Width, lanczos.Height, ResizeFilter.Bicubic);
        var random = new Random(seed);
        float[] data = lanczos.Data;
        for (int i = 0; i < data.Length; i++)
        {
            float flattened = (0.7f * data[i]) + (0.3f * blurred.Data[i]);
            data[i] = Math.Clamp((0.96f * flattened) + (0.04f * (float)(random.NextDouble() - 0.5)), 0f, 1f);
        }

        return lanczos;
    }

    /// <summary>Gets the Rec.709 luma of a 3-channel planar image.</summary>
    /// <param name="rgb">The image.</param>
    /// <returns>A 1-channel image.</returns>
    public static PlanarImage Luma(PlanarImage rgb)
    {
        int plane = rgb.Width * rgb.Height;
        var luma = new PlanarImage(1, rgb.Width, rgb.Height);
        for (int i = 0; i < plane; i++)
        {
            luma.Data[i] = (0.2126f * rgb.Data[i]) + (0.7152f * rgb.Data[plane + i]) + (0.0722f * rgb.Data[(2 * plane) + i]);
        }

        return luma;
    }

    /// <summary>Gets the mean of every sample.</summary>
    /// <param name="image">The image.</param>
    /// <returns>The mean.</returns>
    public static double Mean(PlanarImage image) => image.Data.Average(v => (double)v);
}
