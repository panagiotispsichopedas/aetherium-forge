using System.Globalization;

namespace AetheriumForge.Core.Gpu;

/// <summary>
/// Judges whether a calibration result can be trusted. A calibration that runs while other GPU work holds video memory (a game, another
/// app, a preview session) picks a far too small tile, which makes every forge run several times slower.
/// </summary>
public static class GpuProfileQuality
{
    /// <summary>The share of dedicated video memory below which the free memory at calibration counts as low.</summary>
    public const double LowFreeMemoryFraction = 0.5;

    /// <summary>A new tile at or below this share of the previous tile counts as "much smaller".</summary>
    public const double MuchSmallerTileFraction = 0.5;

    /// <summary>The tile size at or below which a profile on a standard-tier adapter is suspicious.</summary>
    public const int SuspiciousTileSize = 64;

    private const long MiB = 1024 * 1024;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="freeMiB"/> is below <see cref="LowFreeMemoryFraction"/> of the adapter's dedicated memory.
    /// </summary>
    /// <param name="freeMiB">The free video memory in MiB, or <see langword="null"/> when unknown.</param>
    /// <param name="dedicatedBytes">The adapter's dedicated video memory in bytes; 0 when unknown.</param>
    /// <returns><see langword="true"/> for a known, low value.</returns>
    public static bool IsLowFreeMemory(long? freeMiB, ulong dedicatedBytes) =>
        freeMiB is { } free && dedicatedBytes > 0 && free < dedicatedBytes / (double)MiB * LowFreeMemoryFraction;

    /// <summary>Returns <see langword="true"/> when <paramref name="tile"/> is at most <see cref="MuchSmallerTileFraction"/> of <paramref name="previousTile"/>.</summary>
    /// <param name="tile">The new tile size.</param>
    /// <param name="previousTile">The previous tile size.</param>
    /// <returns><see langword="true"/> when much smaller.</returns>
    public static bool IsMuchSmaller(int tile, int previousTile) => previousTile > 0 && tile <= previousTile * MuchSmallerTileFraction;

    /// <summary>
    /// Decides whether a new calibration must not replace an existing profile: it measured low free memory and picked a much smaller tile.
    /// </summary>
    /// <param name="existing">The stored profile for the same adapter and family, or <see langword="null"/>.</param>
    /// <param name="candidate">The new calibration result.</param>
    /// <param name="dedicatedBytes">The adapter's dedicated video memory in bytes.</param>
    /// <returns><see langword="true"/> to keep <paramref name="existing"/>.</returns>
    public static bool ShouldKeepExisting(GpuProfile? existing, GpuProfile candidate, ulong dedicatedBytes)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return existing is not null
            && IsMuchSmaller(candidate.TileSize, existing.TileSize)
            && IsLowFreeMemory(candidate.FreeVideoMemoryMiB, dedicatedBytes);
    }

    /// <summary>
    /// Returns why a stored profile looks unreliable (calibrated on low free video memory, a tile far below the previous one, or a minimum
    /// tile on a standard-tier adapter), or <see langword="null"/> when it looks fine.
    /// </summary>
    /// <param name="profile">The stored profile.</param>
    /// <param name="dedicatedBytes">The adapter's dedicated video memory in bytes; 0 when unknown.</param>
    /// <returns>A short reason that follows "The profile …", or <see langword="null"/>.</returns>
    public static string? Concern(GpuProfile profile, ulong dedicatedBytes)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var culture = CultureInfo.CurrentCulture;
        if (IsLowFreeMemory(profile.FreeVideoMemoryMiB, dedicatedBytes))
        {
            return string.Format(
                culture,
                "was calibrated with only {0:N0} MiB of {1:N0} MiB video memory free (tile {2})",
                profile.FreeVideoMemoryMiB,
                dedicatedBytes / MiB,
                profile.TileSize);
        }

        if (profile.PreviousTileSize is { } previous && IsMuchSmaller(profile.TileSize, previous))
        {
            return string.Format(culture, "uses tile {0}, far below the previous {1}", profile.TileSize, previous);
        }

        if (profile.TileSize <= SuspiciousTileSize && dedicatedBytes >= GpuProfiler.LowTierMemoryThreshold)
        {
            return string.Format(culture, "uses tile {0}, unusually small for a GPU with {1:N0} MiB of video memory", profile.TileSize, dedicatedBytes / MiB);
        }

        return null;
    }
}
