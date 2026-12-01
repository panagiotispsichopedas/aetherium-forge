using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Services;

/// <summary>
/// Something in this app that keeps GPU sessions (ONNX Runtime / DirectML) and the video memory behind them alive between uses, for
/// example the Style preview.
/// </summary>
public interface IGpuSessionOwner
{
    /// <summary>Gets a short description of the owner that follows "a" or "the", for example <c>Style preview</c>.</summary>
    string GpuOwnerName { get; }

    /// <summary>Gets a value indicating whether the owner holds GPU sessions right now.</summary>
    bool HoldsGpuSessions { get; }

    /// <summary>Waits for the owner's GPU work in flight, then disposes its GPU sessions. The next use creates them again.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when the sessions are released.</returns>
    Task ReleaseGpuSessionsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Frees the video memory this app holds, so a calibration or a forge run measures and uses the whole GPU. The user never has to
/// restart the app to get the GPU back.
/// </summary>
public interface IAppGpuReleaser
{
    /// <summary>Gets the names of the owners that hold GPU sessions right now (for messages such as "the Style preview is using the GPU").</summary>
    IReadOnlyList<string> ActiveOwners { get; }

    /// <summary>Releases every owner's GPU sessions.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when all sessions are released.</returns>
    Task ReleaseAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The app's <see cref="IAppGpuReleaser"/>: asks every registered <see cref="IGpuSessionOwner"/> to release its sessions. Owners are
/// resolved on each call, so registration order does not matter.
/// </summary>
public sealed partial class AppGpuReleaser : IAppGpuReleaser
{
    private readonly Func<IEnumerable<IGpuSessionOwner>> _owners;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="AppGpuReleaser"/> class.</summary>
    /// <param name="owners">Returns the current owners.</param>
    /// <param name="logger">Logger; <see langword="null"/> disables logging.</param>
    public AppGpuReleaser(Func<IEnumerable<IGpuSessionOwner>> owners, ILogger<AppGpuReleaser>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(owners);
        _owners = owners;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ActiveOwners => [.. _owners().Where(owner => owner.HoldsGpuSessions).Select(owner => owner.GpuOwnerName)];

    /// <inheritdoc />
    public async Task ReleaseAsync(CancellationToken cancellationToken)
    {
        foreach (var owner in _owners())
        {
            if (!owner.HoldsGpuSessions)
            {
                continue;
            }

            await owner.ReleaseGpuSessionsAsync(cancellationToken).ConfigureAwait(false);
            LogReleased(_logger, owner.GpuOwnerName);
        }
    }

    [LoggerMessage(EventId = 900, Level = LogLevel.Information, Message = "Released the GPU sessions of the {Owner}")]
    private static partial void LogReleased(ILogger logger, string owner);
}
