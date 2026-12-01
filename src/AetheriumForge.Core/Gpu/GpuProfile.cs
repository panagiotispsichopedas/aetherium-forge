using System.Text.Json.Serialization;

namespace AetheriumForge.Core.Gpu;

/// <summary>
/// The calibrated settings of one model family on one GPU adapter (IMPLEMENTATION_GUIDE §9, "GPU auto profile").
/// Produced by <see cref="GpuProfiler.CalibrateAsync"/> and persisted by <see cref="GpuProfileStore"/>.
/// </summary>
/// <param name="AdapterLuid">The adapter LUID at calibration time. It changes on every reboot, so it is not part of the store key.</param>
/// <param name="AdapterName">The adapter description, for example <c>NVIDIA GeForce GTX 1080</c>.</param>
/// <param name="DriverVersion">The driver version at calibration time; a different driver triggers recalibration.</param>
/// <param name="DirectMLDeviceId">
/// The DXGI adapter index at calibration time. It is a snapshot: adapter order can change between boots, so consumers must re-resolve the
/// adapter from a fresh <see cref="IGpuAdapterProvider.GetAdapters"/> list by hardware identity (<see cref="GpuProfiler.ResolveAdapter"/>)
/// before creating a session.
/// </param>
/// <param name="Model">The model family, for example <c>realesrgan-x4plus</c> (see <see cref="GpuProfiler.GetModelFamily"/>).</param>
/// <param name="Precision">The faster precision on this adapter, <c>fp32</c> or <c>fp16</c>, measured at the reference tile and applied at <paramref name="TileSize"/>.</param>
/// <param name="TileSize">The tile size in source pixels, excluding overlap (<c>TilingOptions.TileSize</c>).</param>
/// <param name="SecondsPerMegapixel">Measured seconds per source megapixel at <paramref name="TileSize"/>; seeds the ETA (§11).</param>
/// <param name="Tier">The adapter tier.</param>
/// <param name="RecommendedModelFamily">The model family recommended for <paramref name="Tier"/>.</param>
/// <param name="CalibratedAt">When the calibration finished.</param>
public sealed record GpuProfile(
    long AdapterLuid,
    string AdapterName,
    string? DriverVersion,
    int DirectMLDeviceId,
    string Model,
    string Precision,
    int TileSize,
    double SecondsPerMegapixel,
    GpuTier Tier,
    string RecommendedModelFamily,
    DateTimeOffset CalibratedAt)
{
    /// <summary>Gets the PCI vendor id of the adapter; part of the LUID-independent store key.</summary>
    public int VendorId { get; init; }

    /// <summary>Gets the PCI device id of the adapter; part of the LUID-independent store key.</summary>
    public int DeviceId { get; init; }

    /// <summary>
    /// Gets the free (available) video memory in MiB when the calibration started, or <see langword="null"/> when it was not measured
    /// (profiles saved before this was recorded, or a driver that does not report it). A low value means another process (a game, a
    /// browser) held video memory and the tile is probably too small.
    /// </summary>
    public long? FreeVideoMemoryMiB { get; init; }

    /// <summary>
    /// Gets the tile size of the profile this one replaced, or <see langword="null"/> for a first calibration (or an older file).
    /// A tile far below it hints at a calibration disturbed by other GPU work.
    /// </summary>
    public int? PreviousTileSize { get; init; }

    /// <summary>
    /// Gets a value indicating whether the profile came from an error fallback (the FP16 variant failed to load and FP32 was kept).
    /// <see cref="GpuProfileStore"/> refuses to persist provisional profiles, so the next start calibrates again.
    /// </summary>
    [JsonIgnore]
    public bool IsProvisional { get; init; }

    /// <summary>
    /// Returns <see langword="true"/> when this profile was calibrated on the same kind of adapter (vendor, device and name),
    /// ignoring the LUID and the driver version.
    /// </summary>
    /// <param name="adapter">The adapter to compare with.</param>
    /// <returns><see langword="true"/> when the hardware identity matches.</returns>
    public bool MatchesHardware(GpuAdapterInfo adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return VendorId == adapter.VendorId
            && DeviceId == adapter.DeviceId
            && string.Equals(AdapterName, adapter.Name, StringComparison.OrdinalIgnoreCase);
    }
}
