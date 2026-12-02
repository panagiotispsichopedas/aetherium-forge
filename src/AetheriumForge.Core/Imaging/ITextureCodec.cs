namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Decodes game DDS textures to RGBA and encodes RGBA to BC7 DDS. <see cref="Texconv"/> is the production implementation.
/// </summary>
public interface ITextureCodec
{
    /// <summary>
    /// Decodes the top mip of <paramref name="ddsPath"/> to 8-bit RGBA without changing pixel values.
    /// </summary>
    /// <param name="ddsPath">Source DDS file.</param>
    /// <param name="workFolder">Folder for temporary files.</param>
    /// <param name="ct">Cancels the decode.</param>
    /// <returns>The decoded image.</returns>
    Task<RgbaImage> DecodeAsync(string ddsPath, string workFolder, CancellationToken ct = default);

    /// <summary>
    /// Encodes <paramref name="image"/> as BC7 with a full mip chain and moves the result to <paramref name="outputDdsPath"/>.
    /// </summary>
    /// <param name="image">The image to encode.</param>
    /// <param name="outputDdsPath">Final output path; directories are created.</param>
    /// <param name="workFolder">Folder for temporary files.</param>
    /// <param name="srgb"><see langword="true"/> to tag the output as <c>BC7_UNORM_SRGB</c> (keeps an sRGB source's format).</param>
    /// <param name="ct">Cancels the encode.</param>
    /// <returns>A task that completes when the output file is in place.</returns>
    Task EncodeBc7Async(RgbaImage image, string outputDdsPath, string workFolder, bool srgb, CancellationToken ct = default);

    /// <summary>
    /// Decodes every mip level stored in <paramref name="ddsPath"/> to 8-bit RGBA without changing pixel values (IMPLEMENTATION_GUIDE §9a Q3).
    /// </summary>
    /// <remarks>The default decodes only the top level; <see cref="MipChain.Build"/> then generates the missing levels.</remarks>
    /// <param name="ddsPath">Source DDS file.</param>
    /// <param name="workFolder">Folder for temporary files.</param>
    /// <param name="ct">Cancels the decode.</param>
    /// <returns>The decoded chain, level 0 first.</returns>
    async Task<IReadOnlyList<RgbaImage>> DecodeMipChainAsync(string ddsPath, string workFolder, CancellationToken ct = default) =>
        [await DecodeAsync(ddsPath, workFolder, ct).ConfigureAwait(false)];

    /// <summary>
    /// Encodes a ready-made mip chain as one BC7 DDS, keeping every level as given, and moves the result to <paramref name="outputDdsPath"/>.
    /// </summary>
    /// <remarks>
    /// The default handles only a single-level chain (through <see cref="EncodeBc7Async"/>); it throws for longer chains rather than drop
    /// levels. Codecs that take part in the pipeline must override it (<see cref="Texconv"/> does).
    /// </remarks>
    /// <param name="levels">The chain, level 0 first.</param>
    /// <param name="outputDdsPath">Final output path; directories are created.</param>
    /// <param name="workFolder">Folder for temporary files.</param>
    /// <param name="srgb"><see langword="true"/> to tag the output as <c>BC7_UNORM_SRGB</c>.</param>
    /// <param name="ct">Cancels the encode.</param>
    /// <returns>A task that completes when the output file is in place.</returns>
    /// <exception cref="NotSupportedException">The default implementation was given more than one level.</exception>
    Task EncodeBc7MipChainAsync(IReadOnlyList<RgbaImage> levels, string outputDdsPath, string workFolder, bool srgb, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(levels);
        if (levels.Count != 1)
        {
            throw new NotSupportedException($"{GetType().Name} cannot encode a {levels.Count}-level mip chain; override EncodeBc7MipChainAsync.");
        }

        return EncodeBc7Async(levels[0], outputDdsPath, workFolder, srgb, ct);
    }
}
