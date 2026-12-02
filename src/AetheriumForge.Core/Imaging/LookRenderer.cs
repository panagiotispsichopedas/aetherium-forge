using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// The images a look is applied to, all the same size (the target size, or a smaller draft size in the preview).
/// </summary>
/// <param name="AiRgb">The model's RGB output, resized.</param>
/// <param name="LanczosRgb">A plain Lanczos upscale of the source RGB to the same size, for the frequency merge; the same instance as
/// <paramref name="AiRgb"/> when no model ran or when the merge was already applied (the texture processor merges before resizing).</param>
/// <param name="Alpha">The alpha channel, or <see langword="null"/> when the source has none.</param>
/// <param name="Kind">The texture kind; decides which controls apply.</param>
/// <param name="SourceWidth">The source width, which sets the merge's Nyquist; <see langword="null"/> skips the merge.</param>
/// <param name="SourceHeight">The source height; <see langword="null"/> skips the merge.</param>
public sealed record LookInput(PlanarImage AiRgb, PlanarImage LanczosRgb, PlanarImage? Alpha, TextureKind Kind, int? SourceWidth = null, int? SourceHeight = null);

/// <summary>
/// Applies a group's <see cref="LookSettings"/> (IMPLEMENTATION_GUIDE §8 order: frequency merge, sharpen, colour grading for colour kinds,
/// normal strength for normal maps, specular scale, merge alpha). Used by the texture processor and by the Style preview, which renders
/// from a cached upscale.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Frequency merge</b> (every kind the model ran on; the XY of normal maps, after which a model-space normal map is normalised): <see cref="FrequencyMerge"/> with
/// <see cref="LookSettings.SourceAnchor"/> and <see cref="LookSettings.AiStrength"/>, when the input carries the source size. The texture
/// processor merges at the model's output size before resizing and passes the merged image as both planes; the preview merges the
/// resized planes. The merge's frequencies are in cycles per image, so both give the same result up to the resize's rounding.</item>
/// <item><b>Sharpen</b> (colour kinds only): unsharp mask with a separable Gaussian (<see cref="ImageOps.UnsharpMask"/>).</item>
/// <item><b>Colour grading</b> (colour kinds only): brightness, contrast, saturation and temperature in linear light, then gamma on the
/// perceptual value (<see cref="ImageOps.ColorGrade"/>).</item>
/// <item><b>Normal strength</b> (<see cref="TextureKind.Normal"/> only): the existing renormalisation.</item>
/// <item><b>Specular scale</b>: the RGB of <see cref="TextureKind.Specular"/> maps and the alpha (specular) of normal maps, clamped to 0–1.
/// A normal map without an alpha plane (fully opaque source) is treated as specular 1 everywhere, so scaling below 1 adds an alpha plane.</item>
/// </list>
/// <para>Colour kinds are <see cref="TextureKind.Diffuse"/>, <see cref="TextureKind.Glow"/> and <see cref="TextureKind.Backlight"/>. Every
/// other kind (normal, model-space normal, specular, environment masks, parallax, ...) encodes data, so it is never sharpened or graded.</para>
/// <para>Every other control at its neutral value is skipped entirely, so <see cref="LookSettings.ModelOnly"/> reproduces the M2 output
/// byte for byte.</para>
/// <para><see cref="LookSettings.Denoise"/> is not applied here: it selects a model variant at load time.</para>
/// </remarks>
public static class LookRenderer
{
    /// <summary>
    /// Gets whether <paramref name="kind"/> holds colour (diffuse, glow, backlight), so sharpening and colour grading apply.
    /// </summary>
    /// <param name="kind">The texture kind.</param>
    /// <returns><see langword="true"/> for colour kinds.</returns>
    public static bool IsColorKind(TextureKind kind) => kind is TextureKind.Diffuse or TextureKind.Glow or TextureKind.Backlight;

    /// <summary>
    /// Gets whether a look runs the frequency merge, so the texture processor must keep the source RGB (every look except one with
    /// <see cref="LookSettings.SourceAnchor"/> 0 and <see cref="LookSettings.AiStrength"/> 1).
    /// </summary>
    /// <param name="look">The look; <see langword="null"/> means neutral.</param>
    /// <returns><see langword="true"/> when the model output is merged with the source.</returns>
    public static bool NeedsSource(LookSettings? look)
    {
        look ??= LookSettings.Neutral;
        return !FrequencyMerge.IsModelOnly(look.SourceAnchor, look.AiStrength);
    }

    /// <summary>
    /// Gets how many leading RGB channels the frequency merge touches for <paramref name="kind"/>: XY of tangent-space and model-space
    /// normal maps, else all three.
    /// </summary>
    /// <param name="kind">The texture kind.</param>
    /// <returns>2 or 3.</returns>
    public static int MergedChannels(TextureKind kind) => kind is TextureKind.Normal or TextureKind.ModelSpaceNormal ? 2 : 3;

    /// <summary>
    /// Runs the frequency merge for <paramref name="kind"/> (§9a): XY only for normal maps, and a model-space normal map is normalised to
    /// unit length afterwards (a tangent-space one is renormalised later by the normal-strength step).
    /// </summary>
    /// <param name="merge">Runs <see cref="FrequencyMerge"/> on the given number of leading channels and returns the merged image.</param>
    /// <param name="kind">The texture kind.</param>
    /// <returns>The merged image.</returns>
    public static PlanarImage Merge(Func<int, PlanarImage> merge, TextureKind kind)
    {
        ArgumentNullException.ThrowIfNull(merge);
        PlanarImage merged = merge(MergedChannels(kind));
        if (kind == TextureKind.ModelSpaceNormal)
        {
            ImageOps.NormalizeModelSpaceNormals(merged);
        }

        return merged;
    }

    /// <summary>
    /// Renders the final RGBA image for <paramref name="input"/> with <paramref name="look"/>. The inputs are not modified.
    /// </summary>
    /// <param name="input">The resized images and kind.</param>
    /// <param name="look">The look; <see langword="null"/> means neutral.</param>
    /// <returns>The RGBA image to encode.</returns>
    /// <exception cref="ArgumentException">The images in <paramref name="input"/> differ in size.</exception>
    public static RgbaImage Render(LookInput input, LookSettings? look)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.AiRgb);
        ArgumentNullException.ThrowIfNull(input.LanczosRgb);

        look ??= LookSettings.Neutral;
        PlanarImage rgb = input.AiRgb;
        bool owned = false;

        // 1. Frequency merge (allocates a new image, which later steps may modify in place).
        if (input is { SourceWidth: { } sourceWidth, SourceHeight: { } sourceHeight }
            && NeedsSource(look)
            && !ReferenceEquals(input.AiRgb, input.LanczosRgb))
        {
            rgb = Merge(channels => FrequencyMerge.Apply(input.AiRgb, input.LanczosRgb, sourceWidth, sourceHeight, look.SourceAnchor, look.AiStrength, channels), input.Kind);
            owned = true;
        }

        if (IsColorKind(input.Kind))
        {
            // 2. Sharpen.
            if (look.Sharpen is { Amount: > 0 } sharpen)
            {
                rgb = Writable(rgb, ref owned);
                ImageOps.UnsharpMask(rgb, sharpen.Amount, sharpen.Radius);
            }

            // 3. Colour grading.
            if (HasColorGrading(look))
            {
                rgb = Writable(rgb, ref owned);
                ImageOps.ColorGrade(rgb, look.Brightness, look.Contrast, look.Gamma, look.Saturation, look.Temperature);
            }

            // TODO(denoise): look.Denoise is persisted but not rendered; it will pick a denoise model variant once one is published.
        }

        // 4. Normal strength (the renormalisation always runs for normal maps, as in M2).
        if (input.Kind == TextureKind.Normal)
        {
            rgb = Writable(rgb, ref owned);
            ImageOps.RenormalizeNormals(rgb, look.NormalStrength);
        }

        // 5. Specular scale.
        PlanarImage? alpha = input.Alpha;
        if (look.SpecularScale != 1.0)
        {
            if (input.Kind == TextureKind.Specular)
            {
                rgb = Writable(rgb, ref owned);
                ImageOps.ScaleChannels(rgb, 3, look.SpecularScale);
            }
            else if (input.Kind == TextureKind.Normal)
            {
                // A fully opaque source has no alpha plane (ExtractAlpha drops it), but its specular is still 1 everywhere: scale that.
                alpha = alpha is null ? Opaque(rgb.Width, rgb.Height) : Copy(alpha);
                ImageOps.ScaleChannels(alpha, 1, look.SpecularScale);
            }
        }

        // 6. Merge alpha.
        return ImageOps.ToRgba(rgb, alpha);
    }

    private static bool HasColorGrading(LookSettings look) =>
        look.Brightness != 0.0 || look.Contrast != 1.0 || look.Gamma != 1.0 || look.Saturation != 1.0 || look.Temperature != 0.0;

    private static PlanarImage Writable(PlanarImage image, ref bool owned)
    {
        if (owned)
        {
            return image;
        }

        owned = true;
        return Copy(image);
    }

    private static PlanarImage Opaque(int width, int height)
    {
        var plane = new PlanarImage(1, width, height);
        Array.Fill(plane.Data, 1f);
        return plane;
    }

    private static PlanarImage Copy(PlanarImage image) => new(image.Channels, image.Width, image.Height, (float[])image.Data.Clone());
}
