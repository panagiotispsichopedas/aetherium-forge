using AetheriumForge.Core.Pipeline;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Imaging;

/// <summary>
/// Options of <see cref="HangRecoveringUpscaler"/> (IMPLEMENTATION_GUIDE §9a, device-hang recovery).
/// </summary>
public sealed record HangRecoveryOptions
{
    /// <summary>Gets how many lost devices one image may cause before it fails with <see cref="GpuHangException"/>. Default 3.</summary>
    public int MaxHangsPerImage { get; init; } = 3;

    /// <summary>Gets how long to wait after disposing the lost session before creating a new one (the driver resets the device). Default 2 s.</summary>
    public TimeSpan RecreateDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Gets the smallest tile size a hang may reduce to. Default 64.</summary>
    public int MinTileSize { get; init; } = 64;
}

/// <summary>
/// A tile size change made after the GPU hung (IMPLEMENTATION_GUIDE §9a): the caller persists <see cref="NewTileSize"/> in the GPU profile.
/// </summary>
/// <param name="ModelName">The model whose session hung.</param>
/// <param name="OldTileSize">The tile size that hung.</param>
/// <param name="NewTileSize">The halved tile size used from now on.</param>
/// <param name="Error">The device-lost error.</param>
public sealed record TileSizeReduction(string ModelName, int OldTileSize, int NewTileSize, Exception Error);

/// <summary>
/// Recovers from a lost GPU device (IMPLEMENTATION_GUIDE §9a: HRESULT <c>887A0006</c> hung, <c>887A0005</c> removed, <c>887A0007</c> reset).
/// On a lost device it disposes the session, waits <see cref="HangRecoveryOptions.RecreateDelay"/>, creates the session again with half the
/// tile size and retries the same image. The smaller tile stays for later images and is reported through <see cref="TileSizeReduced"/>
/// so the GPU profile can keep it. After <see cref="HangRecoveryOptions.MaxHangsPerImage"/> hangs on one image it throws
/// <see cref="GpuHangException"/>; the next image starts on a fresh session.
/// </summary>
/// <remarks>Other errors (out of memory included, which <see cref="TiledUpscaler"/> handles itself) pass through unchanged.</remarks>
public sealed partial class HangRecoveringUpscaler : IUpscaler
{
    private readonly Func<int, IUpscaler> _create;
    private readonly HangRecoveryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private IUpscaler? _inner;
    private int _tileSize;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="HangRecoveringUpscaler"/> class and creates the first session.
    /// </summary>
    /// <param name="tileSize">The starting tile size.</param>
    /// <param name="create">Creates an upscaler (a new session) for a tile size. This instance owns and disposes what it returns.</param>
    /// <param name="options">Recovery options; defaults when <see langword="null"/>.</param>
    /// <param name="timeProvider">The clock for the recreate delay; defaults to <see cref="TimeProvider.System"/>.</param>
    /// <param name="logger">Optional logger.</param>
    public HangRecoveringUpscaler(int tileSize, Func<int, IUpscaler> create, HangRecoveryOptions? options = null, TimeProvider? timeProvider = null, ILogger<HangRecoveringUpscaler>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        _options = options ?? new HangRecoveryOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxHangsPerImage, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MinTileSize, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(tileSize, 1);
        _create = create;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<HangRecoveringUpscaler>.Instance;
        _tileSize = tileSize;

        var first = create(tileSize) ?? throw new InvalidOperationException("The upscaler factory returned null.");
        _inner = first;
        ModelName = first.ModelName;
        Scale = first.Scale;
        UsesRg0Normals = first.UsesRg0Normals;
    }

    /// <summary>Raised (on the upscaling thread) after a hang halved the tile size.</summary>
    public event EventHandler<TileSizeReduction>? TileSizeReduced;

    /// <inheritdoc />
    public string ModelName { get; }

    /// <inheritdoc />
    public int Scale { get; }

    /// <inheritdoc />
    public bool UsesRg0Normals { get; }

    /// <summary>Gets the tile size the next session uses; it only shrinks after hangs.</summary>
    public int TileSize
    {
        get
        {
            lock (_gate)
            {
                return _tileSize;
            }
        }
    }

    /// <inheritdoc />
    /// <exception cref="GpuHangException">The device was lost <see cref="HangRecoveryOptions.MaxHangsPerImage"/> times on this image.</exception>
    public async Task<PlanarImage> UpscaleAsync(PlanarImage rgb, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        var hangs = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IUpscaler? inner = null;
            int tile;
            try
            {
                (inner, tile) = Current();
                return await inner.UpscaleAsync(rgb, progress, pause, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException && DeviceLostErrors.IsDeviceLost(exception))
            {
                hangs++;
                var (hung, reduced) = Reduce(inner);
                LogDeviceLost(_logger, exception, ModelName, hung, reduced, rgb.Width, rgb.Height, hangs, _options.MaxHangsPerImage);
                if (reduced < hung)
                {
                    TileSizeReduced?.Invoke(this, new TileSizeReduction(ModelName, hung, reduced, exception));
                }

                if (hangs >= _options.MaxHangsPerImage)
                {
                    throw new GpuHangException(
                        $"{GpuHangException.Reason}: the GPU device was lost {hangs} times upscaling this texture with {ModelName} (last tile {hung}).", exception);
                }

                await Task.Delay(_options.RecreateDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        IUpscaler? inner;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            inner = _inner;
            _inner = null;
        }

        inner?.Dispose();
    }

    private (IUpscaler Inner, int Tile) Current()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _inner ??= _create(_tileSize) ?? throw new InvalidOperationException("The upscaler factory returned null.");
            return (_inner, _tileSize);
        }
    }

    /// <summary>Drops the lost session and halves the tile; returns the tile that hung and the new one.</summary>
    private (int Hung, int Reduced) Reduce(IUpscaler? lost)
    {
        IUpscaler? dispose = null;
        int hung;
        int reduced;
        lock (_gate)
        {
            // A TiledUpscaler may already run below the configured size after an out-of-memory fallback.
            hung = lost is TiledUpscaler tiled ? Math.Min(_tileSize, tiled.CurrentTileSize) : _tileSize;
            reduced = Math.Max(Math.Min(_options.MinTileSize, hung), hung / 2);
            _tileSize = Math.Min(_tileSize, reduced);
            if (lost is not null && ReferenceEquals(_inner, lost))
            {
                dispose = _inner;
                _inner = null;
            }
        }

        try
        {
            dispose?.Dispose();
        }
        catch (Exception exception) when (DeviceLostErrors.IsDeviceLost(exception) || exception is ObjectDisposedException)
        {
            // Releasing a session on a lost device can report the loss again; the session is gone either way.
            LogDisposeFailed(_logger, exception, ModelName);
        }

        return (hung, reduced);
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "GPU device lost upscaling {Width}×{Height} with {Model} at tile {TileSize} (hang {Hang} of {MaxHangs}); recreating the session at tile {ReducedTileSize}")]
    private static partial void LogDeviceLost(ILogger logger, Exception exception, string model, int tileSize, int reducedTileSize, int width, int height, int hang, int maxHangs);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Disposing the lost {Model} session failed")]
    private static partial void LogDisposeFailed(ILogger logger, Exception exception, string model);
}
