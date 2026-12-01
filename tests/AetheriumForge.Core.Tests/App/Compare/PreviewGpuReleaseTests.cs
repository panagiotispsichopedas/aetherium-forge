using AetheriumForge.App.Pages.Compare;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.Pipeline.Progress;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.App.Compare;

public sealed class PreviewGpuReleaseTests
{
    private static PreviewRequest Request(string name) => new($@"textures\{name}.dds", "Skyrim - Textures0.bsa", TextureKind.Diffuse, 16, 16, "fake");

    private static PreviewEngine Engine(CompareFakeBackend backend, ManualTimeProvider? clock = null)
    {
        var engine = new PreviewEngine(backend, () => PipelineState.Idle, PreviewMemoryCache.DefaultCapacityBytes, (input, look) => LookRenderer.Render(input, look), null);
        if (clock is not null)
        {
            engine.Clock = clock;
        }

        return engine;
    }

    [Fact]
    public async Task ReleaseGpuSessionsAsync_AfterAnUpscale_ReleasesTheBackendSessions()
    {
        // Arrange
        var backend = new CompareFakeBackend();
        using var engine = Engine(backend);
        await engine.GetSampleAsync(Request("a"), null, CancellationToken.None);

        // Act
        await engine.ReleaseGpuSessionsAsync(CancellationToken.None);

        // Assert
        Assert.Equal((1, false), (backend.Releases, engine.HoldsGpuSessions));
    }

    [Fact]
    public async Task GetSampleAsync_IdleTimeoutPasses_ReleasesTheSessions()
    {
        // Arrange
        var backend = new CompareFakeBackend();
        var clock = new ManualTimeProvider();
        using var engine = Engine(backend, clock);
        await engine.GetSampleAsync(Request("a"), null, CancellationToken.None);

        // Act
        clock.Advance(PreviewEngine.DefaultIdleGpuRelease);

        // Assert
        Assert.False(backend.HoldsGpuSessions);
    }

    [Fact]
    public async Task GetSampleAsync_BeforeTheIdleTimeout_KeepsTheSessions()
    {
        // Arrange
        var backend = new CompareFakeBackend();
        var clock = new ManualTimeProvider();
        using var engine = Engine(backend, clock);
        await engine.GetSampleAsync(Request("a"), null, CancellationToken.None);

        // Act
        clock.Advance(PreviewEngine.DefaultIdleGpuRelease / 2);

        // Assert
        Assert.True(backend.HoldsGpuSessions);
    }

    [Fact]
    public async Task AppGpuReleaser_OwnerHoldsSessions_ReleasesOnlyThatOwner()
    {
        // Arrange
        var holding = new FakeOwner("Style preview", holds: true);
        var idle = new FakeOwner("Other", holds: false);
        var releaser = new AppGpuReleaser(() => [holding, idle]);

        // Act
        await releaser.ReleaseAsync(CancellationToken.None);

        // Assert
        Assert.Equal((1, 0), (holding.Releases, idle.Releases));
    }

    [Fact]
    public void AppGpuReleaser_ActiveOwners_NamesTheHolders()
    {
        // Arrange
        var releaser = new AppGpuReleaser(() => [new FakeOwner("Style preview", holds: true), new FakeOwner("Other", holds: false)]);

        // Act
        var owners = releaser.ActiveOwners;

        // Assert
        Assert.Equal(["Style preview"], owners);
    }

    private sealed class FakeOwner(string name, bool holds) : IGpuSessionOwner
    {
        public int Releases { get; private set; }

        public string GpuOwnerName => name;

        public bool HoldsGpuSessions { get; private set; } = holds;

        public Task ReleaseGpuSessionsAsync(CancellationToken cancellationToken)
        {
            Releases++;
            HoldsGpuSessions = false;
            return Task.CompletedTask;
        }
    }
}
