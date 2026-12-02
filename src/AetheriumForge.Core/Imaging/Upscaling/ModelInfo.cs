namespace AetheriumForge.Core.Imaging;

/// <summary>
/// A model found in the models folder (IMPLEMENTATION_GUIDE §9).
/// </summary>
/// <param name="Name">File name without extension; the key used by rules and <see cref="UpscalerFactory.Get"/>.</param>
/// <param name="Path">Full path to the <c>.onnx</c> file.</param>
/// <param name="DisplayName">Name shown in the UI; the sidecar <c>displayName</c> or <paramref name="Name"/>.</param>
/// <param name="Scale">Scale declared by the sidecar, or <see langword="null"/>; the loaded model is authoritative.</param>
/// <param name="Precision">Tensor precision, lower case: <c>fp32</c> (default) or <c>fp16</c>.</param>
/// <param name="Licence">SPDX licence identifier from the sidecar, or <see langword="null"/> when unknown.</param>
/// <param name="RecommendedFor">Texture kinds the model suits, for example <c>diffuse</c> and <c>normal</c>.</param>
public sealed record ModelInfo(string Name, string Path, string DisplayName, int? Scale, string Precision, string? Licence, IReadOnlyList<string> RecommendedFor)
{
    /// <summary>The <see cref="NormalEncoding"/> of a normal-map model that reads and writes only R and G (B is zero).</summary>
    public const string Rg0Encoding = "rg0";

    /// <summary>
    /// Gets the normal-map channel encoding from the sidecar, lower case, or <see langword="null"/> for a plain RGB model. With
    /// <see cref="Rg0Encoding"/> the processor zeroes B before the model and rebuilds it from R and G afterwards (IMPLEMENTATION_GUIDE §9a).
    /// </summary>
    public string? NormalEncoding { get; init; }

    /// <summary>Gets the quality tier from the sidecar (<c>fast</c> or <c>quality</c>), lower case, or <see langword="null"/>.</summary>
    public string? QualityTier { get; init; }

    /// <summary>Gets a value indicating whether the model reads and writes only R and G of a normal map (<see cref="Rg0Encoding"/>).</summary>
    public bool IsRg0Normal => string.Equals(NormalEncoding, Rg0Encoding, StringComparison.OrdinalIgnoreCase);
}
