using AetheriumForge.Core.Gpu;

namespace AetheriumForge.Core.Tests.Gpu;

public sealed class GpuProfileQualityTests
{
    private const ulong EightGiB = 8UL << 30;

    private static GpuProfile Profile(int tile, long? freeMiB = null, int? previousTile = null) =>
        new(1, "GPU", "1.0", 0, "realesrgan-x4plus", "fp32", tile, 7.1, GpuTier.Standard, "realesrgan-x4plus", DateTimeOffset.UnixEpoch)
        {
            FreeVideoMemoryMiB = freeMiB,
            PreviousTileSize = previousTile,
        };

    [Theory]
    [InlineData(451L, true)]
    [InlineData(7253L, false)]
    [InlineData(null, false)]
    public void IsLowFreeMemory_FreeMemory_LowBelowHalfOfDedicated(long? freeMiB, bool expected)
    {
        // Act
        var low = GpuProfileQuality.IsLowFreeMemory(freeMiB, EightGiB);

        // Assert
        Assert.Equal(expected, low);
    }

    [Fact]
    public void ShouldKeepExisting_LowMemoryAndMuchSmallerTile_KeepsTheStoredProfile()
    {
        // Arrange: the 2026-12-01 case: 451 MiB free picked tile 64 over a stored 448.
        var stored = Profile(448, freeMiB: 7253);
        var measured = Profile(64, freeMiB: 451);

        // Act
        var keep = GpuProfileQuality.ShouldKeepExisting(stored, measured, EightGiB);

        // Assert
        Assert.True(keep);
    }

    [Fact]
    public void ShouldKeepExisting_EnoughMemory_ReplacesTheStoredProfile()
    {
        // Act
        var keep = GpuProfileQuality.ShouldKeepExisting(Profile(448), Profile(64, freeMiB: 7000), EightGiB);

        // Assert
        Assert.False(keep);
    }

    [Fact]
    public void ShouldKeepExisting_NoStoredProfile_Saves()
    {
        // Act
        var keep = GpuProfileQuality.ShouldKeepExisting(null, Profile(64, freeMiB: 451), EightGiB);

        // Assert
        Assert.False(keep);
    }

    [Fact]
    public void Concern_CalibratedOnLowFreeMemory_NamesTheFreeMemory()
    {
        // Act
        var concern = GpuProfileQuality.Concern(Profile(64, freeMiB: 451), EightGiB);

        // Assert
        Assert.Contains("video memory free", concern, StringComparison.Ordinal);
    }

    [Fact]
    public void Concern_FarBelowPreviousTile_NamesThePreviousTile()
    {
        // Act
        var concern = GpuProfileQuality.Concern(Profile(192, freeMiB: 7000, previousTile: 448), EightGiB);

        // Assert
        Assert.Contains("448", concern, StringComparison.Ordinal);
    }

    [Fact]
    public void Concern_MinimumTileOnStandardGpuWithoutMemoryRecord_IsFlagged()
    {
        // Arrange: a profile saved before the free memory was recorded (the user's current file).
        var legacy = Profile(64);

        // Act
        var concern = GpuProfileQuality.Concern(legacy, EightGiB);

        // Assert
        Assert.NotNull(concern);
    }

    [Fact]
    public void Concern_HealthyProfile_IsNull()
    {
        // Act
        var concern = GpuProfileQuality.Concern(Profile(448, freeMiB: 7253, previousTile: 448), EightGiB);

        // Assert
        Assert.Null(concern);
    }

    [Fact]
    public async Task GpuProfileStore_ProfileWithFreeMemory_RoundTrips()
    {
        // Arrange
        var folder = Path.Combine(Path.GetTempPath(), $"af-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var store = new GpuProfileStore(Path.Combine(folder, "gpu-profiles.json"));
            var profile = Profile(448, freeMiB: 7253, previousTile: 64) with { VendorId = 0x10DE, DeviceId = 0x1B80 };
            await store.SaveAsync(profile, TestContext.Current.CancellationToken);

            // Act
            var read = Assert.Single(await store.ListAsync(TestContext.Current.CancellationToken));

            // Assert
            Assert.Equal((7253L, 64), (read.FreeVideoMemoryMiB!.Value, read.PreviousTileSize!.Value));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
