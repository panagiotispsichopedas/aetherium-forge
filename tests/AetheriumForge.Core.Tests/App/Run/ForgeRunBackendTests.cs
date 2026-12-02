using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Rules;

namespace AetheriumForge.Core.Tests.App.Run;

public sealed class ForgeRunBackendTests
{
    private static GpuProfile Profile(string family, int tile) =>
        new(1, "GPU", "1.0", 0, family, GpuProfiler.Fp32, tile, 40.0, GpuTier.Standard, GpuProfiler.StandardTierModelFamily, DateTimeOffset.UnixEpoch) { SecondsPerTile = 0.8 };

    private static ForgeRunPlan Plan(params ModelRunPlan[] models) =>
        new(
            new ProjectInfo("root", "game", "data", "out", "work", ForgeRules.Default),
            null!,
            new PipelineOptions { WorkRoot = "work", OutputRoot = "out" },
            "texconv.exe",
            null,
            [],
            models.ToDictionary(m => m.Model),
            0);

    [Fact]
    public void ReducedProfiles_HangOnPlannedVariant_HalvesTileAndMarksIt()
    {
        // Arrange
        var plan = Plan(
            new ModelRunPlan("texturedat2", "texturedat2", 0, 128, 40.0, Profile("texturedat2", 128)),
            new ModelRunPlan("realesr-general-x4v3", "realesr-general-x4v3", 0, 1024, 1.4, Profile("realesr-general-x4v3", 1024)));

        // Act
        var updated = ForgeRunBackend.ReducedProfiles(plan, new TileSizeReduction("texturedat2", 128, 64, new InvalidOperationException("887A0006")));

        // Assert
        var profile = Assert.Single(updated);
        Assert.Equal(("texturedat2", 64, true, 0.2), (profile.Model, profile.TileSize, profile.ReducedAfterHang, profile.SecondsPerTile));
    }

    [Fact]
    public void ReducedProfiles_ProfileAlreadySmaller_LeavesItAlone()
    {
        // Arrange
        var plan = Plan(new ModelRunPlan("texturedat2", "texturedat2", 0, 64, 40.0, Profile("texturedat2", 64)));

        // Act
        var updated = ForgeRunBackend.ReducedProfiles(plan, new TileSizeReduction("texturedat2", 128, 64, new InvalidOperationException()));

        // Assert
        Assert.Empty(updated);
    }

    [Fact]
    public async Task EnqueueSave_TwoSaves_RunInOrderAndLastWins()
    {
        // Arrange
        var folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", $"saver-{Guid.NewGuid():N}");
        using var store = new GpuProfileStore(Path.Combine(folder, "gpu-profiles.json"));
        var backend = new ForgeRunBackend(store, new ChildProcessTracker(), Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, modelsFolder: folder);
        try
        {
            // Act
            backend.EnqueueSave(Profile("texturedat2", 128));
            backend.EnqueueSave(Profile("texturedat2", 64));
            await backend.PendingSaves;

            // Assert
            var saved = Assert.Single(await store.ListAsync(TestContext.Current.CancellationToken));
            Assert.Equal(64, saved.TileSize);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
