using AetheriumForge.Core.Imaging;

namespace AetheriumForge.App.Pages.Forge;

/// <summary>The GPU calibration state of the model families a run needs.</summary>
/// <param name="AdapterName">The adapter a run would use, or <see langword="null"/> when none was found.</param>
/// <param name="Uncalibrated">The families without a GPU profile for that adapter and driver; empty when all are calibrated.</param>
/// <param name="Concerns">Calibrated families whose profile looks unreliable (see <see cref="Core.Gpu.GpuProfileQuality.Concern"/>); <see langword="null"/> for none.</param>
public sealed record GpuCalibrationStatus(string? AdapterName, IReadOnlyList<string> Uncalibrated, IReadOnlyList<GpuProfileConcern>? Concerns = null);

/// <summary>A calibrated model family whose profile looks unreliable.</summary>
/// <param name="Family">The model family.</param>
/// <param name="Reason">Why, phrased to follow "The profile …".</param>
public sealed record GpuProfileConcern(string Family, string Reason);

/// <summary>
/// What the Forge pre-flight checklist reads from the machine: installed models, texconv, GPU profiles and free disk space. A seam so the
/// checks are unit-testable; <see cref="PreflightProbe"/> is the real one.
/// </summary>
public interface IPreflightProbe
{
    /// <summary>Lists the installed models.</summary>
    /// <returns>The models.</returns>
    IReadOnlyList<ModelInfo> DiscoverModels();

    /// <summary>Finds texconv.</summary>
    /// <param name="problem">Why it was not found (the paths tried and how to get it), or <see langword="null"/>.</param>
    /// <returns>The full path, or <see langword="null"/> when texconv was not found.</returns>
    string? FindTexconv(out string? problem);

    /// <summary>Checks which of <paramref name="families"/> have a GPU profile on the adapter a run would use.</summary>
    /// <param name="families">The model families.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The status.</returns>
    Task<GpuCalibrationStatus> GetCalibrationAsync(IReadOnlyCollection<string> families, CancellationToken cancellationToken);

    /// <summary>Gets the free space available to this user on the drive of <paramref name="folder"/>.</summary>
    /// <param name="folder">A folder (it may not exist yet).</param>
    /// <returns>The free bytes, or <see langword="null"/> when they cannot be read.</returns>
    long? GetAvailableFreeSpace(string folder);
}
