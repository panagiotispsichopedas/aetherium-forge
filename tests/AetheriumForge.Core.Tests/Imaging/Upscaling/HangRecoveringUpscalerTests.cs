using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.Core.Tests.Imaging.Upscaling;

public sealed class HangRecoveringUpscalerTests
{
    private static readonly HangRecoveryOptions _noDelay = new() { RecreateDelay = TimeSpan.Zero, MinTileSize = 16 };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PlanarImage Image() => new(3, 8, 8);

    private static HResultException Hung() => new("The GPU device instance has been suspended.", DeviceLostErrors.DeviceHung);

    [Fact]
    public async Task UpscaleAsync_DeviceHungOnce_RecreatesAtHalfTileAndSucceeds()
    {
        // Arrange
        var created = new List<int>();
        using var upscaler = new HangRecoveringUpscaler(384, tile => { created.Add(tile); return new HangingUpscaler(hangs: created.Count == 1); }, _noDelay);
        var reductions = new List<(int, int)>();
        upscaler.TileSizeReduced += (_, r) => reductions.Add((r.OldTileSize, r.NewTileSize));

        // Act
        var output = await upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct);

        // Assert
        Assert.Equal((32, 384, 192, 192, 1), (output.Width, created[0], created[1], upscaler.TileSize, reductions.Count));
    }

    [Fact]
    public async Task UpscaleAsync_ThreeHangs_ThrowsGpuHangWithReason()
    {
        // Arrange
        var created = new List<int>();
        using var upscaler = new HangRecoveringUpscaler(384, tile => { created.Add(tile); return new HangingUpscaler(hangs: true); }, _noDelay);

        // Act
        var exception = await Record.ExceptionAsync(() => upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct));

        // Assert
        Assert.Equal(
            (true, true, "384,192,96", 48),
            (exception is GpuHangException, exception!.Message.StartsWith(GpuHangException.Reason, StringComparison.Ordinal), string.Join(',', created), upscaler.TileSize));
    }

    [Fact]
    public async Task UpscaleAsync_AfterGpuHang_NextImageRunsOnFreshSession()
    {
        // Arrange: three hangs fail the first image; the fourth session works.
        var created = 0;
        using var upscaler = new HangRecoveringUpscaler(384, _ => new HangingUpscaler(hangs: ++created <= 3), _noDelay);
        await Record.ExceptionAsync(() => upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct));

        // Act
        var output = await upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct);

        // Assert
        Assert.Equal((32, 4), (output.Width, created));
    }

    [Fact]
    public async Task UpscaleAsync_OutOfMemory_PassesThroughWithoutRecreating()
    {
        // Arrange
        var created = 0;
        using var upscaler = new HangRecoveringUpscaler(384, _ => { created++; return new HangingUpscaler(hangs: false, error: new VideoMemoryExhaustedException()); }, _noDelay);

        // Act
        var exception = await Record.ExceptionAsync(() => upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct));

        // Assert
        Assert.Equal((true, 1), (exception is VideoMemoryExhaustedException, created));
    }

    [Fact]
    public async Task UpscaleAsync_HungSession_IsDisposed()
    {
        // Arrange
        var sessions = new List<HangingUpscaler>();
        using var upscaler = new HangRecoveringUpscaler(384, _ => { var s = new HangingUpscaler(hangs: sessions.Count == 0); sessions.Add(s); return s; }, _noDelay);

        // Act
        await upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct);

        // Assert
        Assert.Equal((true, false), (sessions[0].Disposed, sessions[1].Disposed));
    }

    [Theory]
    [InlineData("[ErrorCode:Fail] ... 887A0006 The GPU will not respond to more commands", true)]
    [InlineData("DXGI_ERROR_DEVICE_REMOVED", true)]
    [InlineData("Status Message: 887A0007", true)]
    [InlineData("8007000E Not enough memory resources are available", false)]
    public void IsDeviceLost_Message_RecognisesDeviceLoss(string message, bool expected)
    {
        // Act
        var lost = DeviceLostErrors.IsDeviceLost(new InvalidOperationException("outer", new InvalidOperationException(message)));

        // Assert
        Assert.Equal(expected, lost);
    }

    [Fact]
    public void IsDeviceLost_HResultOnly_IsTrue()
    {
        // Act
        var lost = DeviceLostErrors.IsDeviceLost(new HResultException("device lost", DeviceLostErrors.DeviceRemoved));

        // Assert
        Assert.True(lost);
    }

    [Fact]
    public async Task UpscalerFactory_RunnerHangsAtLargeTile_ReportsReductionAndFinishes()
    {
        // Arrange: tiles wider than 40 px input "hang" the device; 64 → 32 (+8 overlap = 40) works.
        var tiling = new TilingOptions { TileSize = 64, Overlap = 8, MinTileSize = 16 };
        var model = new ModelInfo("x4", @"C:\models\x4.onnx", "x4", 4, "fp32", null, []);
        using var factory = new UpscalerFactory(
            [model],
            _ => new FakeModelRunner(4) { FailWhen = tile => tile.Width > 40, ThrowFactory = () => new InvalidOperationException("[ErrorCode:Fail] 887A0006") },
            tiling,
            hangRecovery: _noDelay);
        var reductions = new List<TileSizeReduction>();
        factory.TileSizeReduced += (_, r) => reductions.Add(r);

        // Act
        var output = await factory.Get("x4").UpscaleAsync(new PlanarImage(3, 64, 64), null, PauseToken.None, Ct);

        // Assert
        Assert.Equal((256, "x4", 64, 32), (output.Width, reductions.Single().ModelName, reductions[0].OldTileSize, reductions[0].NewTileSize));
    }

    /// <summary>A ×4 upscaler session that either throws DXGI_ERROR_DEVICE_HUNG (or <paramref name="error"/>) or returns a blank image.</summary>
    private sealed class HangingUpscaler(bool hangs, Exception? error = null) : IUpscaler
    {
        public bool Disposed { get; private set; }

        public string ModelName => "fake";

        public int Scale => 4;

        public Task<PlanarImage> UpscaleAsync(PlanarImage rgb, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken) =>
            error is not null ? Task.FromException<PlanarImage>(error)
            : hangs ? Task.FromException<PlanarImage>(Hung())
            : Task.FromResult(new PlanarImage(3, rgb.Width * 4, rgb.Height * 4));

        public void Dispose() => Disposed = true;
    }

    /// <summary>An exception that carries an HRESULT, like a <c>COMException</c> from a DirectX call.</summary>
    internal sealed class HResultException : Exception
    {
        public HResultException(string message, int hresult)
            : base(message) => HResult = hresult;
    }

    [Fact]
    public async Task Dispose_WhileUpscaling_DisposesSessionOnlyAfterTheCallReturns()
    {
        // Arrange
        var release = new TaskCompletionSource();
        var session = new BlockingUpscaler(release.Task);
        var upscaler = new HangRecoveringUpscaler(384, _ => session, _noDelay);
        var running = upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct);

        // Act
        upscaler.Dispose();
        var disposedDuringCall = session.Disposed;
        release.SetResult();
        await running;

        // Assert
        Assert.Equal((false, true), (disposedDuringCall, session.Disposed));
    }

    [Fact]
    public async Task UpscaleAsync_ThirdImageInARowHangs_ReportsDeviceLost()
    {
        // Arrange
        using var upscaler = new HangRecoveringUpscaler(384, _ => new HangingUpscaler(hangs: true), _noDelay);
        var results = new List<bool>();

        // Act
        for (var image = 0; image < 3; image++)
        {
            var exception = await Assert.ThrowsAsync<GpuHangException>(() => upscaler.UpscaleAsync(Image(), null, PauseToken.None, Ct));
            results.Add(exception.DeviceLost);
        }

        // Assert
        Assert.Equal("False,False,True", string.Join(',', results));
    }

    [Fact]
    public async Task UpscalerFactory_RecoveryMinimumBelowTilingMinimum_IsHonoured()
    {
        // Arrange: the tiling minimum is the start tile (64), the recovery minimum 16; a 64 tile hangs, 32 works.
        var tiling = new TilingOptions { TileSize = 64, Overlap = 8, MinTileSize = 64 };
        var model = new ModelInfo("x4", @"C:\models\x4.onnx", "x4", 4, "fp32", null, []);
        using var factory = new UpscalerFactory(
            [model],
            _ => new FakeModelRunner(4) { FailWhen = tile => tile.Width > 40, ThrowFactory = () => new InvalidOperationException("887A0006") },
            tiling,
            hangRecovery: _noDelay);

        // Act
        var output = await factory.Get("x4").UpscaleAsync(new PlanarImage(3, 64, 64), null, PauseToken.None, Ct);

        // Assert
        Assert.Equal(256, output.Width);
    }

    /// <summary>A session whose upscale waits for <paramref name="gate"/>.</summary>
    private sealed class BlockingUpscaler(Task gate) : IUpscaler
    {
        public bool Disposed { get; private set; }

        public string ModelName => "fake";

        public int Scale => 4;

        public async Task<PlanarImage> UpscaleAsync(PlanarImage rgb, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken)
        {
            await gate;
            ObjectDisposedException.ThrowIf(Disposed, this);
            return new PlanarImage(3, rgb.Width * 4, rgb.Height * 4);
        }

        public void Dispose() => Disposed = true;
    }
}
