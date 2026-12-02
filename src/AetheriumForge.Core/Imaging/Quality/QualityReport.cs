namespace AetheriumForge.Core.Imaging.Quality;

/// <summary>
/// The quality metrics of one output texture against vanilla (IMPLEMENTATION_GUIDE §9a); see <see cref="QualityMetrics"/> for the
/// definitions.
/// </summary>
/// <param name="LumaShiftPercent">Luma shift in percent; target within ±<see cref="MaxLumaShiftPercent"/>.</param>
/// <param name="LocalContrast">Local contrast ratio; target ≥ <see cref="MinLocalContrast"/>.</param>
/// <param name="DetailVsLanczos">In-block detail ÷ a Lanczos round trip; target ≥ <see cref="MinDetailVsLanczos"/>.</param>
/// <param name="AtDistance">Detail of the mip at the vanilla size ÷ vanilla; target ≥ <see cref="MinAtDistance"/> (after Q3).</param>
/// <param name="Ssim">SSIM at the vanilla size; target ≥ <see cref="MinSsim"/>.</param>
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

    /// <summary>The lowest acceptable local contrast.</summary>
    public const double MinLocalContrast = 0.95;

    /// <summary>The lowest acceptable detail ÷ Lanczos.</summary>
    public const double MinDetailVsLanczos = 1.0;

    /// <summary>The lowest acceptable at-distance detail (the Q3 target).</summary>
    public const double MinAtDistance = 0.98;

    /// <summary>The lowest acceptable SSIM.</summary>
    public const double MinSsim = 0.98;

    /// <summary>The highest acceptable block-grid ratio.</summary>
    public const double MaxBlockGrid = 1.2;

    /// <summary>Gets whether the Q2 targets hold: luma shift, local contrast, detail ÷ Lanczos and SSIM.</summary>
    public bool MeetsQ2Targets =>
        Math.Abs(LumaShiftPercent) <= MaxLumaShiftPercent
        && LocalContrast >= MinLocalContrast
        && DetailVsLanczos >= MinDetailVsLanczos
        && Ssim >= MinSsim;
}
