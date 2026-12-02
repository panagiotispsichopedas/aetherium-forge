namespace AetheriumForge.Core.Gpu;

/// <summary>
/// Thrown by <see cref="GpuProfiler.CalibrateAsync"/> when even the smallest tile runs longer than
/// <see cref="CalibrationOptions.MaxTileTime"/> (IMPLEMENTATION_GUIDE §9a): no profile is produced, because a tile that slow risks the
/// Windows TDR watchdog resetting the device.
/// </summary>
public sealed class TileTooSlowException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="TileTooSlowException"/> class.</summary>
    public TileTooSlowException()
        : base("Even the smallest tile runs longer than the per-tile time limit.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TileTooSlowException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public TileTooSlowException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TileTooSlowException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The inner exception.</param>
    public TileTooSlowException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
