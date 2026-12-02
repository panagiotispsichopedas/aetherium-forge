using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// How <see cref="MipChain.Build"/> filters generated levels.
/// </summary>
/// <param name="Kind">The texture kind: colour kinds average in linear light, normal maps average and renormalise their vectors, every other kind averages the stored values.</param>
/// <param name="PreserveCoverage">Whether the alpha channel is alpha-tested, so every level's alpha is scaled to keep level 0's coverage at <paramref name="AlphaThreshold"/>.</param>
/// <param name="AlphaThreshold">The alpha-test threshold, 0–1. Skyrim's usual reference is 128/255; 0.5 is used.</param>
public sealed record MipChainOptions(TextureKind Kind, bool PreserveCoverage = false, float AlphaThreshold = MipChain.DefaultAlphaThreshold);

/// <summary>
/// Builds the full mip chain of an output texture (IMPLEMENTATION_GUIDE §9a Q3, "mip splice").
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The chain follows D3D/texconv layout: level <c>k</c> is <c>max(1, w &gt;&gt; k) × max(1, h &gt;&gt; k)</c>, down to 1×1, so a
/// non-square texture keeps halving its long side after the short side reaches 1.</item>
/// <item>Levels larger than the detail source (in either dimension) are box-downsampled from the previous level: in linear light for colour
/// kinds, as renormalised vectors for normal maps, plain values otherwise.</item>
/// <item>Levels at or below the detail source's size come from the detail chain (the decoded source mips). Missing detail levels are
/// generated from the last one with the same box filter; a level whose size matches no detail level is resampled (Lanczos-3) from the
/// next larger one.</item>
/// <item>For alpha-tested textures every level's alpha is scaled so its coverage at the threshold stays at level 0's (DirectXTex's
/// <c>ScaleMipMapsAlphaForCoverage</c> approach; levels already within <see cref="CoverageTolerance"/> are not scaled). Then exactly
/// <c>round(coverage × pixels)</c> pixels are made to pass by flipping those nearest the threshold, and alphas near the threshold are pushed
/// <see cref="ThresholdMargin"/> away from it so BC7 cannot flip them.</item>
/// </list>
/// </remarks>
public static class MipChain
{
    /// <summary>The default alpha-test threshold (0.5, the usual 128/255 reference).</summary>
    public const float DefaultAlphaThreshold = 0.5f;

    /// <summary>Levels whose coverage differs from level 0 by at most this much (absolute fraction) keep their alpha unchanged.</summary>
    public const double CoverageTolerance = 0.005;

    /// <summary>
    /// On coverage-kept levels 1 and below, alpha values closer than this (in 8-bit steps) to the threshold are pushed to the threshold ± this
    /// value, keeping their side. BC7 alpha error on small levels would otherwise flip them across the threshold (measured on hay01 and doll_d: up to ±9 % coverage on
    /// 8×8 levels without it).
    /// </summary>
    public const int ThresholdMargin = 24;

    private const int LinearLutSize = 65536;

    private static readonly float[] SrgbToLinearLut = BuildSrgbToLinear();
    private static readonly byte[] LinearToSrgbLut = BuildLinearToSrgb();

    /// <summary>
    /// Gets the number of levels in a full chain for a texture of the given size (down to 1×1).
    /// </summary>
    /// <param name="width">The width, at least 1.</param>
    /// <param name="height">The height, at least 1.</param>
    /// <returns><c>floor(log2(max(width, height))) + 1</c>.</returns>
    public static int LevelCount(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        return System.Numerics.BitOperations.Log2((uint)Math.Max(width, height)) + 1;
    }

    /// <summary>
    /// Gets the size of a level in a full chain.
    /// </summary>
    /// <param name="width">Level 0 width.</param>
    /// <param name="height">Level 0 height.</param>
    /// <param name="level">The level index.</param>
    /// <returns>The level size, each side at least 1.</returns>
    public static (int Width, int Height) LevelSize(int width, int height, int level) =>
        (Math.Max(1, width >> level), Math.Max(1, height >> level));

    /// <summary>
    /// Builds the full chain for <paramref name="top"/>.
    /// </summary>
    /// <param name="top">The processed level 0.</param>
    /// <param name="options">The filter options.</param>
    /// <param name="detail">
    /// The detail chain to splice (level 0 at the source size, then its mips; may be just level 0), or <see langword="null"/> to generate every
    /// level from <paramref name="top"/>. A detail chain is used only when it is not larger than <paramref name="top"/> in either dimension,
    /// smaller in at least one, and has the same aspect ratio (within one pixel of rounding); otherwise it is ignored.
    /// </param>
    /// <returns>The chain; element 0 is <paramref name="top"/> itself.</returns>
    public static IReadOnlyList<RgbaImage> Build(RgbaImage top, MipChainOptions options, IReadOnlyList<RgbaImage>? detail = null)
    {
        ArgumentNullException.ThrowIfNull(top);
        ArgumentNullException.ThrowIfNull(options);

        int count = LevelCount(top.Width, top.Height);
        var levels = new RgbaImage[count];
        levels[0] = top;

        List<RgbaImage>? details = null;
        if (detail is { Count: > 0 } && detail[0].Width <= top.Width && detail[0].Height <= top.Height
            && (detail[0].Width < top.Width || detail[0].Height < top.Height)
            && SameAspect(detail[0], top))
        {
            details = CompleteChain(detail, options.Kind);
        }

        bool opaqueTop = IsOpaque(top);
        for (int k = 1; k < count; k++)
        {
            (int width, int height) = LevelSize(top.Width, top.Height, k);
            if (details is not null && width <= details[0].Width && height <= details[0].Height)
            {
                RgbaImage spliced = FromDetail(details, width, height, options.Kind);
                levels[k] = opaqueTop && !IsOpaque(spliced) ? WithOpaqueAlpha(spliced) : spliced;
            }
            else
            {
                levels[k] = Downsample(levels[k - 1], width, height, options.Kind);
            }
        }

        if (options.PreserveCoverage && !opaqueTop)
        {
            double target = Coverage(top, options.AlphaThreshold);
            for (int k = 1; k < count; k++)
            {
                RgbaImage scaled = ScaleAlphaForCoverage(levels[k], target, options.AlphaThreshold);
                levels[k] = WithThresholdMargin(MatchCoverageCount(scaled, target, options.AlphaThreshold), options.AlphaThreshold);
            }
        }

        return levels;
    }

    /// <summary>
    /// Gets the share of pixels whose alpha is at or above <paramref name="threshold"/> (alpha-test coverage).
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="threshold">The threshold, 0–1.</param>
    /// <returns>The coverage, 0–1.</returns>
    public static double Coverage(RgbaImage image, float threshold)
    {
        ArgumentNullException.ThrowIfNull(image);
        int reference = AlphaReference(threshold);
        ReadOnlySpan<byte> pixels = image.Pixels;
        long covered = 0;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] >= reference)
            {
                covered++;
            }
        }

        return covered / (double)(image.Width * image.Height);
    }

    /// <summary>
    /// Box-downsamples <paramref name="source"/> to <paramref name="width"/>×<paramref name="height"/> (each at most the source size and at
    /// least half of it): each output pixel averages the 1, 2 or 4 source pixels it covers (an odd last row or column is dropped).
    /// </summary>
    /// <param name="source">The source level.</param>
    /// <param name="width">The target width.</param>
    /// <param name="height">The target height.</param>
    /// <param name="kind">Decides the averaging domain (linear light, renormalised vectors or plain values).</param>
    /// <returns>The downsampled level.</returns>
    public static RgbaImage Downsample(RgbaImage source, int width, int height, TextureKind kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        int stepX = source.Width > width ? 2 : 1;
        int stepY = source.Height > height ? 2 : 1;
        if (width < 1 || height < 1 || ((width - 1) * stepX) + stepX > source.Width || ((height - 1) * stepY) + stepY > source.Height)
        {
            throw new ArgumentException($"{width}×{height} is not a box step down from {source.Width}×{source.Height}.", nameof(width));
        }

        var target = new RgbaImage(width, height);
        bool color = LookRenderer.IsColorKind(kind);
        bool normal = kind == TextureKind.Normal;
        byte[] src = source.Pixels;
        byte[] dst = target.Pixels;
        int srcStride = source.Width * 4;
        float inverse = 1f / (stepX * stepY);

        Parallel.For(0, height, y =>
        {
            Span<float> sum = stackalloc float[4];
            for (int x = 0; x < width; x++)
            {
                sum.Clear();
                for (int dy = 0; dy < stepY; dy++)
                {
                    int row = ((y * stepY) + dy) * srcStride;
                    for (int dx = 0; dx < stepX; dx++)
                    {
                        int i = row + (((x * stepX) + dx) * 4);
                        if (color)
                        {
                            sum[0] += SrgbToLinearLut[src[i]];
                            sum[1] += SrgbToLinearLut[src[i + 1]];
                            sum[2] += SrgbToLinearLut[src[i + 2]];
                        }
                        else if (normal)
                        {
                            sum[0] += (src[i] / 127.5f) - 1f;
                            sum[1] += (src[i + 1] / 127.5f) - 1f;
                            sum[2] += (src[i + 2] / 127.5f) - 1f;
                        }
                        else
                        {
                            sum[0] += src[i];
                            sum[1] += src[i + 1];
                            sum[2] += src[i + 2];
                        }

                        sum[3] += src[i + 3];
                    }
                }

                int o = ((y * width) + x) * 4;
                if (color)
                {
                    dst[o] = EncodeLinear(sum[0] * inverse);
                    dst[o + 1] = EncodeLinear(sum[1] * inverse);
                    dst[o + 2] = EncodeLinear(sum[2] * inverse);
                }
                else if (normal)
                {
                    float nx = sum[0];
                    float ny = sum[1];
                    float nz = sum[2];
                    float length = MathF.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
                    if (length < 1e-6f)
                    {
                        (nx, ny, nz, length) = (0f, 0f, 1f, 1f);
                    }

                    dst[o] = ToByte(((nx / length) + 1f) * 127.5f);
                    dst[o + 1] = ToByte(((ny / length) + 1f) * 127.5f);
                    dst[o + 2] = ToByte(((nz / length) + 1f) * 127.5f);
                }
                else
                {
                    dst[o] = ToByte(sum[0] * inverse);
                    dst[o + 1] = ToByte(sum[1] * inverse);
                    dst[o + 2] = ToByte(sum[2] * inverse);
                }

                dst[o + 3] = ToByte(sum[3] * inverse);
            }
        });

        return target;
    }

    /// <summary>
    /// Scales the alpha of <paramref name="level"/> so its coverage at <paramref name="threshold"/> is as close as possible to
    /// <paramref name="target"/>. Returns the level itself when it is already within <see cref="CoverageTolerance"/>.
    /// </summary>
    /// <param name="level">The level.</param>
    /// <param name="target">The coverage to keep (level 0's).</param>
    /// <param name="threshold">The alpha-test threshold, 0–1.</param>
    /// <returns>The level, or a copy with scaled alpha.</returns>
    public static RgbaImage ScaleAlphaForCoverage(RgbaImage level, double target, float threshold)
    {
        ArgumentNullException.ThrowIfNull(level);
        if (Math.Abs(Coverage(level, threshold) - target) <= CoverageTolerance)
        {
            return level;
        }

        // Coverage grows monotonically with the scale; search the scale whose coverage is closest to the target.
        int reference = AlphaReference(threshold);
        int[] histogram = new int[256];
        byte[] pixels = level.Pixels;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            histogram[pixels[i]]++;
        }

        double total = level.Width * (double)level.Height;
        double CoverageAt(double scale)
        {
            long covered = 0;
            for (int a = 0; a < 256; a++)
            {
                if (histogram[a] != 0 && ScaleAlpha((byte)a, scale) >= reference)
                {
                    covered += histogram[a];
                }
            }

            return covered / total;
        }

        double low = 0.0;
        double high = 4.0;
        while (CoverageAt(high) < target && high < 256.0)
        {
            high *= 2.0;
        }

        for (int i = 0; i < 40; i++)
        {
            double mid = (low + high) / 2.0;
            if (CoverageAt(mid) < target)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        double best = Math.Abs(CoverageAt(low) - target) < Math.Abs(CoverageAt(high) - target) ? low : high;
        var scaled = new RgbaImage(level.Width, level.Height, (byte[])pixels.Clone());
        byte[] output = scaled.Pixels;
        for (int i = 3; i < output.Length; i += 4)
        {
            output[i] = ScaleAlpha(output[i], best);
        }

        return scaled;
    }

    /// <summary>
    /// Makes exactly <c>round(target × pixels)</c> pixels pass the alpha test. Scaling alone moves coverage in jumps when many pixels share
    /// an alpha value (doll_d 16×16: +3 %); this flips only the pixels nearest the threshold (ties in pixel order), to the threshold itself
    /// or one step below it.
    /// </summary>
    private static RgbaImage MatchCoverageCount(RgbaImage level, double target, float threshold)
    {
        int reference = AlphaReference(threshold);
        int total = level.Width * level.Height;
        int wanted = (int)Math.Round(target * total, MidpointRounding.AwayFromZero);
        byte[] pixels = level.Pixels;
        int covered = 0;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] >= reference)
            {
                covered++;
            }
        }

        if (covered == wanted || reference == 0)
        {
            return level;
        }

        var copy = new RgbaImage(level.Width, level.Height, (byte[])pixels.Clone());
        byte[] output = copy.Pixels;
        if (covered < wanted)
        {
            // Raise the highest uncovered alphas.
            int[] order = [.. Enumerable.Range(0, total).Where(p => output[(p * 4) + 3] < reference).OrderByDescending(p => output[(p * 4) + 3]).ThenBy(p => p)];
            foreach (int p in order.Take(wanted - covered))
            {
                output[(p * 4) + 3] = (byte)reference;
            }
        }
        else
        {
            // Lower the lowest covered alphas.
            int[] order = [.. Enumerable.Range(0, total).Where(p => output[(p * 4) + 3] >= reference).OrderBy(p => output[(p * 4) + 3]).ThenBy(p => p)];
            foreach (int p in order.Take(covered - wanted))
            {
                output[(p * 4) + 3] = (byte)(reference - 1);
            }
        }

        return copy;
    }

    private static RgbaImage WithThresholdMargin(RgbaImage level, float threshold)
    {
        int reference = AlphaReference(threshold);
        int below = Math.Max(0, reference - ThresholdMargin);
        int above = Math.Min(255, reference + ThresholdMargin);
        RgbaImage? copy = null;
        byte[] pixels = level.Pixels;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i];
            if (alpha > below && alpha < above && alpha != (alpha >= reference ? above : below))
            {
                copy ??= new RgbaImage(level.Width, level.Height, (byte[])pixels.Clone());
                copy.Pixels[i] = (byte)(alpha >= reference ? above : below);
            }
        }

        return copy ?? level;
    }

    private static byte ScaleAlpha(byte alpha, double scale) => (byte)Math.Clamp((int)Math.Round(alpha * scale, MidpointRounding.AwayFromZero), 0, 255);

    private static int AlphaReference(float threshold) => Math.Clamp((int)MathF.Round(threshold * 255f, MidpointRounding.AwayFromZero), 0, 255);

    private static List<RgbaImage> CompleteChain(IReadOnlyList<RgbaImage> detail, TextureKind kind)
    {
        var chain = new List<RgbaImage>(detail);
        RgbaImage top = chain[0];
        int count = LevelCount(top.Width, top.Height);
        for (int k = chain.Count; k < count; k++)
        {
            (int width, int height) = LevelSize(top.Width, top.Height, k);
            chain.Add(Downsample(chain[k - 1], width, height, kind));
        }

        return chain;
    }

    // The tolerance is in detail units, so a tiny detail level with the wrong aspect (2×2 under 1024×512) is rejected.
    private static bool SameAspect(RgbaImage detail, RgbaImage top) =>
        Math.Abs((detail.Height * (double)top.Width) - (detail.Width * (double)top.Height)) <= Math.Max(detail.Width, detail.Height);

    private static RgbaImage FromDetail(List<RgbaImage> details, int width, int height, TextureKind kind)
    {
        // The smallest detail level that still covers the requested size.
        RgbaImage best = details[0];
        foreach (RgbaImage candidate in details)
        {
            if (candidate.Width >= width && candidate.Height >= height)
            {
                best = candidate;
            }
        }

        if (best.Width == width && best.Height == height)
        {
            return best;
        }

        PlanarImage rgb = ImageOps.Resize(ImageOps.ToPlanarRgb(best), width, height, ResizeFilter.Lanczos3);
        if (kind == TextureKind.Normal)
        {
            // Resampling leaves non-unit vectors (and Lanczos ringing); renormalise like every other normal level.
            ImageOps.RenormalizeNormals(rgb, 1.0);
        }

        PlanarImage? alpha = ImageOps.ExtractAlpha(best) is { } a ? ImageOps.Resize(a, width, height, ResizeFilter.Bicubic) : null;
        return ImageOps.ToRgba(rgb, alpha);
    }

    private static bool IsOpaque(RgbaImage image)
    {
        ReadOnlySpan<byte> pixels = image.Pixels;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 255)
            {
                return false;
            }
        }

        return true;
    }

    private static RgbaImage WithOpaqueAlpha(RgbaImage image)
    {
        var copy = new RgbaImage(image.Width, image.Height, (byte[])image.Pixels.Clone());
        byte[] pixels = copy.Pixels;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        return copy;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    private static byte EncodeLinear(float linear) => LinearToSrgbLut[Math.Clamp((int)MathF.Round(linear * (LinearLutSize - 1)), 0, LinearLutSize - 1)];

    private static float[] BuildSrgbToLinear()
    {
        var lut = new float[256];
        for (int i = 0; i < 256; i++)
        {
            lut[i] = (float)ImageOps.SrgbToLinear(i / 255.0);
        }

        return lut;
    }

    private static byte[] BuildLinearToSrgb()
    {
        var lut = new byte[LinearLutSize];
        for (int i = 0; i < LinearLutSize; i++)
        {
            lut[i] = (byte)Math.Clamp((int)Math.Round(ImageOps.LinearToSrgb(i / (double)(LinearLutSize - 1)) * 255.0, MidpointRounding.AwayFromZero), 0, 255);
        }

        return lut;
    }
}
