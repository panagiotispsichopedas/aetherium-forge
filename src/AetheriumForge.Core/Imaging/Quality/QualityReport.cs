namespace AetheriumForge.Core.Imaging.Quality;

/// <summary>
/// The quality metrics of one output texture against vanilla (IMPLEMENTATION_GUIDE §9a); see <see cref="QualityMetrics"/> for the
/// definitions.
/// </summary>
/// <param name="LumaShiftPercent">Luma shift in percent; target within ±<see cref="MaxLumaShiftPercent"/>.</param>
/// <param name="LocalContrast">Local contrast ratio; target ≥ <see cref="LanczosLocalContrast"/> − <see cref="CeilingMargin"/>.</param>
/// <param name="DetailVsLanczos">In-block detail ÷ a Lanczos round trip; target ≥ <see cref="MinDetailVsLanczos"/>.</param>
/// <param name="AtDistance">Detail of the mip at the vanilla size ÷ vanilla; target ≥ <see cref="MinAtDistance"/> (Q3).</param>
/// <param name="Ssim">SSIM at the vanilla size; target ≥ <see cref="LanczosSsim"/> − <see cref="CeilingMargin"/>.</param>
/// <param name="BlockGrid">DXT block-grid ratio; target ≤ <see cref="MaxBlockGrid"/>.</param>
/// <param name="NewDetail">Share of spectral power above the source Nyquist; reported, no target.</param>
public sealed record QualityReport(
    double LumaShiftPercent,
    double LocalContrast,
    double DetailVsLanczos,
    double AtDistance,
    double Ssim,
    double BlockGrid,
    double NewDetail)
{
    /// <summary>The largest acceptable absolute luma shift, in percent.</summary>
    public const double MaxLumaShiftPercent = 0.5;

    /// <summary>
    /// How far below the plain-Lanczos ceiling (<see cref="LanczosLocalContrast"/>, <see cref="LanczosSsim"/>) local contrast and SSIM may
    /// be. The ceiling is what a Lanczos upscale with no model scores; the Lanczos round trip in the metric itself costs near-Nyquist
    /// detail, so an absolute target is out of reach on some textures (2026-12-02 decision, §9a).
    /// </summary>
    public const double CeilingMargin = 0.01;

    /// <summary>The lowest acceptable detail ÷ Lanczos.</summary>
    public const double MinDetailVsLanczos = 0.95;

    /// <summary>The lowest acceptable at-distance detail (the Q3 target).</summary>
    public const double MinAtDistance = 0.98;

    /// <summary>The highest acceptable block-grid ratio.</summary>
    public const double MaxBlockGrid = 1.2;

    /// <summary>Gets the local contrast of a plain Lanczos upscale of vanilla to the output size (the ceiling); NaN when not measured.</summary>
    public double LanczosLocalContrast { get; init; } = double.NaN;

    /// <summary>Gets the SSIM of a plain Lanczos upscale of vanilla to the output size (the ceiling); NaN when not measured.</summary>
    public double LanczosSsim { get; init; } = double.NaN;

    /// <summary>
    /// Gets whether the Q2 targets hold: luma shift within ±0.5 %, local contrast and SSIM at least the Lanczos ceiling − 0.01, and
    /// detail ÷ Lanczos ≥ 0.95. False when the ceiling was not measured.
    /// </summary>
    public bool MeetsQ2Targets =>
        Math.Abs(LumaShiftPercent) <= MaxLumaShiftPercent
        && LocalContrast >= LanczosLocalContrast - CeilingMargin
        && DetailVsLanczos >= MinDetailVsLanczos
        && Ssim >= LanczosSsim - CeilingMargin;
}
