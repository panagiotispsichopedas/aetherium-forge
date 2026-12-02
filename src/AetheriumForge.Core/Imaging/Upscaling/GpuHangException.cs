namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Thrown when the GPU device was lost on the same image more often than recovery allows (IMPLEMENTATION_GUIDE §9a). The pipeline marks
/// the job <c>Failed</c> ("GPU hang") without further attempts and the run continues with the next texture.
/// </summary>
public sealed class GpuHangException : Exception
{
    /// <summary>The message prefix shown in the queue.</summary>
    public const string Reason = "GPU hang";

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
}
