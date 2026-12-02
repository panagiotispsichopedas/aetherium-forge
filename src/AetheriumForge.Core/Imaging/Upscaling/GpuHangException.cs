namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Thrown when the GPU device was lost on the same image more often than recovery allows (IMPLEMENTATION_GUIDE §9a). The pipeline marks
/// the job <c>Failed</c> ("GPU hang") without further attempts and the run continues with the next texture, unless <see cref="DeviceLost"/>
/// is set: then the run stops ("GPU lost").
/// </summary>
public sealed class GpuHangException : Exception
{
    /// <summary>The message prefix shown in the queue.</summary>
    public const string Reason = "GPU hang";

    /// <summary>The message prefix when the device is considered lost for the run (<see cref="DeviceLost"/>).</summary>
    public const string DeviceLostReason = "GPU lost";

    /// <summary>Initializes a new instance of the <see cref="GpuHangException"/> class.</summary>
    public GpuHangException()
        : base(Reason)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="GpuHangException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public GpuHangException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="GpuHangException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The last device-lost error.</param>
    public GpuHangException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="GpuHangException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The last device-lost error.</param>
    /// <param name="deviceLost">Whether the device is considered lost for the run (the pipeline stops instead of failing the job).</param>
    public GpuHangException(string message, Exception innerException, bool deviceLost)
        : base(message, innerException) => DeviceLost = deviceLost;

    /// <summary>
    /// Gets a value indicating whether several textures in a row hung the GPU, so the device is considered lost: the pipeline stops the
    /// run with this message (the texture returns to Queued) instead of failing every remaining texture.
    /// </summary>
    public bool DeviceLost { get; }
}
