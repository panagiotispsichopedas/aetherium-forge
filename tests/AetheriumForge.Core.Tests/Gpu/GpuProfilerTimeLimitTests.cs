using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;

namespace AetheriumForge.Core.Tests.Gpu;

/// <summary>Tile calibration by time (IMPLEMENTATION_GUIDE §9a), on the simulated GPU with its manual clock.</summary>
public sealed class GpuProfilerTimeLimitTests
{
    private const int Overlap = 24;

    private static readonly ModelInfo _model = SimulatedGpu.Model("texturedat2", "fp32");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CalibrationOptions Options() => new() { MaxTileProbes = 16, TimeBudget = TimeSpan.FromHours(1) };

    [Fact]
    public async Task CalibrateAsync_TimeLimitBelowMemoryLimit_StopsAtTimeSafeTile()
    {
        // Arrange: 2.5 µs per input pixel; memory alone would allow about 800. 560² × 2.5 µs = 0.78 s fits, 1072² would take 2.9 s.
        var gpu = new SimulatedGpu { Duration = (_, side) => TimeSpan.FromTicks(25L * side * side) };
        var profiler = gpu.CreateProfiler();

        // Act
        var profile = await profiler.CalibrateAsync(SimulatedGpu.Adapter, [_model], Options(), null, Ct);

        // Assert
        Assert.Equal(
            (512, true, true),
            (profile.TileSize, profile.SecondsPerTile is <= 1.0, gpu.Runs.All(run => run.Side <= 512 + (2 * Overlap))));
    }

    [Fact]
    public async Task CalibrateAsync_SlowModel_ShrinksReferenceAfterOneSlowRun()
    {
        // Arrange: 40 µs per input pixel (a DAT-class model): the 256 reference (input 304) takes 3.7 s, a 64 tile (input 112) 0.5 s.
        var gpu = new SimulatedGpu { Duration = (_, side) => TimeSpan.FromTicks(400L * side * side) };
        var profiler = gpu.CreateProfiler();

        // Act
        var profile = await profiler.CalibrateAsync(SimulatedGpu.Adapter, [_model], Options(), null, Ct);

        // Assert: one run at the reference size, then everything at 64; the profile keeps the time per tile.
        Assert.Equal(
            (64, 1, 0.50),
            (profile.TileSize, gpu.Runs.Count(run => run.Side == 256 + (2 * Overlap)), Math.Round(profile.SecondsPerTile!.Value, 2)));
    }

    [Fact]
    public async Task CalibrateAsync_ConfigurableLimit_AllowsLargerTile()
    {
        // Arrange: the same model as the first test with a 4 s limit is limited by memory, not time.
        var gpu = new SimulatedGpu { Duration = (_, side) => TimeSpan.FromTicks(25L * side * side) };
        var profiler = gpu.CreateProfiler();

        // Act
        var profile = await profiler.CalibrateAsync(SimulatedGpu.Adapter, [_model], Options() with { MaxTileTime = TimeSpan.FromSeconds(4) }, null, Ct);

        // Assert
        Assert.True(profile.TileSize > 512, $"tile {profile.TileSize}");
    }

    [Theory]
    [InlineData(2.5e-6, 512)]
    [InlineData(4e-5, 64)]
    [InlineData(0.0, 1024)]
    public void TimeSafeTileSize_SecondsPerPixel_FitsSafeShareOfLimit(double secondsPerInputPixel, int expected)
    {
        // Act
        var tile = GpuProfiler.TimeSafeTileSize(secondsPerInputPixel, new CalibrationOptions());

        // Assert
        Assert.Equal(expected, tile);
    }

    [Fact]
    public async Task CalibrateAsync_ThroughputOverLimit_ShrinksTileInsteadOfSavingIt()
    {
        // Arrange: the tile search picks 512 (0.78 s), then the throughput runs at 512 turn slow (+2 s), as on a busy GPU.
        var slow = false;
        var gpu = new SimulatedGpu { Duration = (_, side) => TimeSpan.FromTicks(25L * side * side) };
        gpu.BeforeRun = run =>
        {
            if (slow && gpu.Runs[run - 1].Side == 512 + (2 * Overlap))
            {
                gpu.Time.Advance(TimeSpan.FromSeconds(2));
            }
        };
        var progress = new CallbackProgress(report => slow |= report.Step == GpuProfiler.ThroughputStep);
        var profiler = gpu.CreateProfiler();

        // Act
        var profile = await profiler.CalibrateAsync(SimulatedGpu.Adapter, [_model], Options(), progress, Ct);

        // Assert
        Assert.Equal((true, true), (profile.TileSize < 512, profile.SecondsPerTile <= 1.0));
    }

    [Fact]
    public async Task CalibrateAsync_SmallestTileOverLimit_ThrowsInsteadOfSaving()
    {
        // Arrange: 100 µs per input pixel; even the 64 tile (input 112) takes 1.25 s.
        var gpu = new SimulatedGpu { Duration = (_, side) => TimeSpan.FromTicks(1000L * side * side) };
        var profiler = gpu.CreateProfiler();

        // Act
        var exception = await Record.ExceptionAsync(() => profiler.CalibrateAsync(SimulatedGpu.Adapter, [_model], Options(), null, Ct));

        // Assert
        Assert.IsType<TileTooSlowException>(exception);
    }

    [Fact]
    public async Task CalibrateAsync_FreshRunner_CompilesAtSmallestTileBeforeTimedSize()
    {
        // Arrange
        var gpu = new SimulatedGpu();
        var profiler = gpu.CreateProfiler();

        // Act
        await profiler.CalibrateAsync(SimulatedGpu.Adapter, [_model], Options(), null, Ct);

        // Assert: the first run of the reference runner is at the smallest tile (64 + 2 × 24), the second at the reference tile.
        Assert.Equal((112, 304), (gpu.Runs[0].Side, gpu.Runs[1].Side));
    }

    /// <summary>A synchronous progress sink that runs a callback.</summary>
    private sealed class CallbackProgress(Action<CalibrationProgress> callback) : IProgress<CalibrationProgress>
    {
        public void Report(CalibrationProgress value) => callback(value);
    }
}
