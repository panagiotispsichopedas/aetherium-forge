using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Pipeline;

/// <summary>Device-hang recovery end to end (IMPLEMENTATION_GUIDE §9a) with a fake upscaler that throws DXGI_ERROR_DEVICE_HUNG.</summary>
public sealed class DeviceHangPipelineTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", $"hang-{Guid.NewGuid():N}");
    private JobStore _store = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = await JobStore.OpenAsync(Path.Combine(_root, "project.db"), Ct);
        await _store.UpsertJobsAsync(
            Enumerable.Range(0, 3).Select(i => new JobRecord(
                0, $@"textures\t\tex_{i}.dds", "a.bsa", 8, 8, "BC1_UNORM", nameof(TextureKind.Diffuse), null, 32, "fake", JobState.Queued, 0, null, null, null)),
            Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task RunAsync_OneHang_RetriesAtSmallerTileAndFinishesEverything()
    {
        // Arrange
        var (pipeline, upscaler) = Create(hangs: 1);

        // Act
        var summary = await pipeline.RunAsync(null, Ct);

        // Assert
        Assert.Equal((3, 0, 192), (summary.Done, summary.Failed, upscaler.TileSize));
    }

    [Fact]
    public async Task RunAsync_ThreeHangsOnOneTexture_FailsItAsGpuHangAndContinues()
    {
        // Arrange
        var (pipeline, _) = Create(hangs: 3);

        // Act
        var summary = await pipeline.RunAsync(null, Ct);

        // Assert: no further attempts after a GPU hang; the other textures finish.
        var failed = await FailedJobsAsync();
        var job = Assert.Single(failed);
        Assert.Equal(
            (2, 1, 1, true),
            (summary.Done, summary.Failed, job.Attempts, job.Error!.StartsWith(GpuHangException.Reason, StringComparison.Ordinal)));
    }

    private (ForgePipeline Pipeline, HangRecoveringUpscaler Upscaler) Create(int hangs)
    {
        var budget = hangs;
        var upscaler = new HangRecoveringUpscaler(
            384,
            _ => new FakeSession(() => Interlocked.Decrement(ref budget) >= 0),
            new HangRecoveryOptions { RecreateDelay = TimeSpan.Zero });
        var processor = new TextureProcessor(new PipelineFakeSource(), new PipelineFakeCodec(), _ => upscaler, Path.Combine(_root, "out"), Path.Combine(_root, "work"));
        var options = new PipelineOptions
        {
            WorkRoot = Path.Combine(_root, "work"),
            OutputRoot = Path.Combine(_root, "out"),
            MaxAttempts = 2,
            ProgressInterval = TimeSpan.FromMilliseconds(20),
        };
        return (new ForgePipeline(_store, processor, new FakeEtaEstimator(), options), upscaler);
    }

    private async Task<List<JobRecord>> FailedJobsAsync()
    {
        var jobs = new List<JobRecord>();
        await foreach (var job in _store.GetJobsAsync(null, Ct))
        {
            if (job.State == JobState.Failed)
            {
                jobs.Add(job);
            }
        }

        return jobs;
    }

    /// <summary>A ×4 session that throws DXGI_ERROR_DEVICE_HUNG while the shared hang budget lasts.</summary>
    private sealed class FakeSession(Func<bool> hang) : IUpscaler
    {
        public string ModelName => "fake";

        public int Scale => 4;

        public Task<PlanarImage> UpscaleAsync(PlanarImage rgb, IProgress<TileProgress>? progress, PauseToken pause, CancellationToken cancellationToken) =>
            hang()
                ? Task.FromException<PlanarImage>(new AetheriumForge.Core.Tests.Imaging.Upscaling.HangRecoveringUpscalerTests.HResultException("hung", DeviceLostErrors.DeviceHung))
                : Task.FromResult(new PlanarImage(rgb.Channels, rgb.Width * 4, rgb.Height * 4));

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task RunAsync_DeviceStaysLost_StopsTheRunWithGpuLost()
    {
        // Arrange: every session hangs; two textures fail as "GPU hang", the third stops the run and returns to Queued.
        var (pipeline, _) = Create(hangs: int.MaxValue);

        // Act
        var exception = await Record.ExceptionAsync(() => pipeline.RunAsync(null, Ct));

        // Assert
        var failed = await FailedJobsAsync();
        Assert.Equal((true, 2), (exception is GpuHangException { DeviceLost: true }, failed.Count));
    }
}
