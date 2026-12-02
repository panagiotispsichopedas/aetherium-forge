using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Supplies the image chain that the output's mip levels at and below the source size are spliced from (IMPLEMENTATION_GUIDE §9a Q3).
/// </summary>
/// <remarks>
/// The default, <see cref="VanillaMipDetailSource"/>, returns the decoded source mips unchanged. A later restoration pass (Q6) can plug in a
/// cleaned-up source here; it may return just a level 0 at the source size, and <see cref="MipChain.Build"/> generates the rest.
/// </remarks>
public interface IMipDetailSource
{
    /// <summary>
    /// Gets the detail chain for <paramref name="job"/>.
    /// </summary>
    /// <param name="job">The job being processed.</param>
    /// <param name="sourceLevels">The decoded source chain: level 0 at the source size, then the source's own mips (possibly none).</param>
    /// <returns>The chain to splice, level 0 first, or <see langword="null"/> to generate every level from the processed image.</returns>
    IReadOnlyList<RgbaImage>? GetLevels(TextureJob job, IReadOnlyList<RgbaImage> sourceLevels);
}

/// <summary>
/// The default <see cref="IMipDetailSource"/>: the source texture's own decoded mip chain.
/// </summary>
public sealed class VanillaMipDetailSource : IMipDetailSource
{
    /// <summary>Gets the shared instance.</summary>
    public static VanillaMipDetailSource Instance { get; } = new();

    /// <inheritdoc/>
    public IReadOnlyList<RgbaImage>? GetLevels(TextureJob job, IReadOnlyList<RgbaImage> sourceLevels)
    {
        ArgumentNullException.ThrowIfNull(sourceLevels);
        return sourceLevels;
    }
}
