using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Runs an <see cref="IUpscaler"/> on a texture's RGB planes with the channel handling its kind needs (IMPLEMENTATION_GUIDE §9a).
/// </summary>
public static class UpscalerExtensions
{
    /// <summary>
    /// Upscales the RGB planes of a texture of <paramref name="kind"/>. For a normal map and a model with
    /// <see cref="IUpscaler.UsesRg0Normals"/>, B is set to 0 before the model and rebuilt from R and G afterwards
    /// (<see cref="ImageOps.RebuildNormalBlue"/>); every other case is a plain <see cref="IUpscaler.UpscaleAsync"/>.
    /// </summary>
    /// <param name="upscaler">The upscaler.</param>
    /// <param name="rgb">The source RGB planes, values 0–1; not modified.</param>
    /// <param name="kind">The texture kind.</param>
    /// <param name="progress">Optional per-tile progress.</param>
    /// <param name="pause">Pause gate, checked between tiles.</param>
    /// <param name="cancellationToken">Cancels between tiles.</param>
    /// <returns>The upscaled RGB planes.</returns>
    public static async Task<PlanarImage> UpscaleTextureAsync(
        this IUpscaler upscaler, PlanarImage rgb, TextureKind kind, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upscaler);
        ArgumentNullException.ThrowIfNull(rgb);

        var rg0 = kind == TextureKind.Normal && upscaler.UsesRg0Normals;
        var input = rg0 ? ImageOps.WithZeroBlue(rgb) : rgb;
        var output = await upscaler.UpscaleAsync(input, progress, pause, cancellationToken).ConfigureAwait(false);
        if (rg0)
        {
            ImageOps.RebuildNormalBlue(output);
        }

        return output;
    }
}
