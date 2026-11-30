using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Models;
using AetheriumForge.Core.Pipeline;
using Microsoft.Data.Sqlite;
using Serilog.Core;
using Serilog.Events;

namespace AetheriumForge.Core.Tests.App.Settings;

/// <summary>An in-memory <see cref="IAppSettingsDatabase"/>.</summary>
internal sealed class MemoryAppSettingsDatabase : IAppSettingsDatabase
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public bool FailWrites { get; set; }

    public string DatabasePath => "memory";

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Values.TryGetValue(key, out var value) ? value : null);

    public Task SetAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
    {
        if (FailWrites)
        {
            throw new SqliteException("database is locked", 5);
        }

        foreach (var (key, value) in values)
        {
            if (value is null)
            {
                Values.Remove(key);
            }
            else
            {
                Values[key] = value;
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>Builds settings services and test data.</summary>
internal static class SettingsTestData
{
    public static GpuAdapterInfo Gtx1080 { get; } = new(42, 1, "NVIDIA GeForce GTX 1080", 0x10DE, 0x1B80, 8UL << 30, 16UL << 30, false, false, "32.0.15.6094");

    public static GpuAdapterInfo Rtx4070 { get; } = new(43, 0, "NVIDIA GeForce RTX 4070", 0x10DE, 0x2786, 12UL << 30, 16UL << 30, false, false, "32.0.15.6094");

    public static GpuProfile Profile(string precision, int tile) =>
        new(Gtx1080.Luid, Gtx1080.Name, Gtx1080.DriverVersion, Gtx1080.DirectMLDeviceId, "realesrgan-x4plus", precision, tile, 1.5, GpuTier.Standard, "realesrgan-x4plus", DateTimeOffset.UnixEpoch)
        {
            VendorId = Gtx1080.VendorId,
            DeviceId = Gtx1080.DeviceId,
        };

    public static ForgeSettingsService Service(IAppSettingsDatabase? database = null, Func<string, bool>? fileExists = null, string? baseDirectory = null) =>
        new(database ?? new MemoryAppSettingsDatabase(), adapters => adapters.FirstOrDefault(a => !a.IsSoftware), fileExists: fileExists ?? (_ => false), createDirectory: _ => { }, baseDirectory: baseDirectory ?? @"C:\App");
}

public sealed class ForgeSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LoadAsync_EmptyDatabase_EverythingIsDefault()
    {
        // Arrange
        var service = SettingsTestData.Service();

        // Act
        await service.LoadAsync(Ct);

        // Assert
        Assert.Equal(ForgeSettings.Default, service.Current);
    }

    [Fact]
    public async Task SaveAsync_ThenLoadInNewService_RoundTripsEveryValue()
    {
        // Arrange
        var database = new MemoryAppSettingsDatabase();
        var settings = new ForgeSettings
        {
            AdapterKey = ForgeSettingsResolver.AdapterKey(SettingsTestData.Gtx1080),
            PrecisionOverride = GpuProfiler.Fp16,
            TileSizeOverride = 512,
            TileOverlap = 32,
            DecodeWorkers = 3,
            PostProcessWorkers = 1,
            EncodeWorkers = 4,
            TexconvPath = @"D:\Tools\texconv.exe",
            ModelsFolder = @"D:\Models",
            LogLevel = LogEventLevel.Debug,
        };
        await SettingsTestData.Service(database).SaveAsync(settings, Ct);
        var reloaded = SettingsTestData.Service(database);

        // Act
        await reloaded.LoadAsync(Ct);

        // Assert
        Assert.Equal(settings, reloaded.Current);
    }

    [Fact]
    public async Task SaveAsync_DefaultsAfterValues_DeletesTheKeys()
    {
        // Arrange
        var database = new MemoryAppSettingsDatabase();
        var service = SettingsTestData.Service(database);
        await service.SaveAsync(new ForgeSettings { TileOverlap = 16, TexconvPath = @"D:\t\texconv.exe" }, Ct);

        // Act
        await service.SaveAsync(ForgeSettings.Default, Ct);

        // Assert
        Assert.Empty(database.Values);
    }

    [Fact]
    public void FromValues_OutOfRangeOrUnreadable_IsNotSet()
    {
        // Arrange
        var values = new Dictionary<string, string?>
        {
            [ForgeSettingKeys.TileSizeOverride] = "4",
            [ForgeSettingKeys.TileOverlap] = "abc",
            [ForgeSettingKeys.EncodeWorkers] = "99",
            [ForgeSettingKeys.PrecisionOverride] = "int8",
            [ForgeSettingKeys.LogLevel] = "Fatal",
        };

        // Act
        var settings = ForgeSettingsSerializer.FromValues(values);

        // Assert
        Assert.Equal(ForgeSettings.Default, settings);
    }

    [Fact]
    public void FromValues_CpuWorkersAboveThisMachine_AreClampedNotDropped()
    {
        var settings = ForgeSettingsSerializer.FromValues(new Dictionary<string, string?> { [ForgeSettingKeys.DecodeWorkers] = "100000" });

        Assert.Equal(ForgeSettingLimits.MaxCpuWorkers, settings.DecodeWorkers);
    }

    [Fact]
    public async Task LoadAsync_DatabaseFails_FallsBackToDefaults()
    {
        // Arrange
        var service = new ForgeSettingsService(new ThrowingDatabase(), adapters => null);

        // Act
        await service.LoadAsync(Ct);

        // Assert
        Assert.Equal(ForgeSettings.Default, service.Current);
    }

    [Fact]
    public async Task SaveAsync_LogLevel_AppliesToTheLevelSwitchAtOnce()
    {
        // Arrange
        var levelSwitch = new LoggingLevelSwitch(LogEventLevel.Information);
        var service = new ForgeSettingsService(new MemoryAppSettingsDatabase(), adapters => null, levelSwitch: levelSwitch);

        // Act
        await service.SaveAsync(new ForgeSettings { LogLevel = LogEventLevel.Debug }, Ct);

        // Assert
        Assert.Equal(LogEventLevel.Debug, levelSwitch.MinimumLevel);
    }

    [Fact]
    public async Task SaveAsync_ModelsFolder_PointsTheModelStoreAtIt()
    {
        // Arrange
        var options = new ModelSourceOptions();
        var service = new ForgeSettingsService(new MemoryAppSettingsDatabase(), adapters => null, options, createDirectory: _ => { });

        // Act
        await service.SaveAsync(new ForgeSettings { ModelsFolder = @"D:\Models" }, Ct);

        // Assert
        Assert.Equal(@"D:\Models", options.ModelsFolder);
    }

    [Fact]
    public void ResolveTileSize_OverrideAndProfile_OverrideWins()
    {
        var tile = ForgeSettingsResolver.ResolveTileSize(new ForgeSettings { TileSizeOverride = 256 }, SettingsTestData.Profile("fp32", 448));

        Assert.Equal(new ResolvedSetting<int>(256, SettingSource.Override), tile);
    }

    [Fact]
    public void ResolveTileSize_ProfileOnly_UsesTheAutoProfile()
    {
        var tile = ForgeSettingsResolver.ResolveTileSize(ForgeSettings.Default, SettingsTestData.Profile("fp32", 448), "fp32");

        Assert.Equal(new ResolvedSetting<int>(448, SettingSource.AutoProfile), tile);
    }

    [Fact]
    public void ResolveTileSize_ProfileOfOtherPrecision_UsesTheDefault()
    {
        var tile = ForgeSettingsResolver.ResolveTileSize(ForgeSettings.Default, SettingsTestData.Profile("fp32", 448), "fp16");

        Assert.Equal(new ResolvedSetting<int>(ForgeSettingLimits.DefaultTileSize, SettingSource.Default), tile);
    }

    [Theory]
    [InlineData("fp16", "fp32", "fp16", SettingSource.Override)]
    [InlineData(null, "fp16", "fp16", SettingSource.AutoProfile)]
    [InlineData(null, null, "fp32", SettingSource.Default)]
    public void ResolvePrecision_Precedence_OverrideThenProfileThenDefault(string? overridden, string? profilePrecision, string expected, SettingSource source)
    {
        var profile = profilePrecision is null ? null : SettingsTestData.Profile(profilePrecision, 384);

        var precision = ForgeSettingsResolver.ResolvePrecision(new ForgeSettings { PrecisionOverride = overridden }, profile);

        Assert.Equal(new ResolvedSetting<string>(expected, source), precision);
    }

    [Fact]
    public void SelectAdapter_PreferredPresent_PicksIt()
    {
        var settings = new ForgeSettings { AdapterKey = ForgeSettingsResolver.AdapterKey(SettingsTestData.Gtx1080) };

        var adapter = ForgeSettingsResolver.SelectAdapter(settings, [SettingsTestData.Rtx4070, SettingsTestData.Gtx1080], adapters => adapters[0]);

        Assert.Equal(SettingsTestData.Gtx1080, adapter);
    }

    [Fact]
    public void SelectAdapter_PreferredMissing_FallsBackToAutomatic()
    {
        var settings = new ForgeSettings { AdapterKey = "1002:73BF:AMD Radeon RX 6800" };

        var adapter = ForgeSettingsResolver.SelectAdapter(settings, [SettingsTestData.Rtx4070, SettingsTestData.Gtx1080], adapters => adapters[0]);

        Assert.Equal(SettingsTestData.Rtx4070, adapter);
    }

    [Fact]
    public void ApplyWorkers_SetAndUnset_KeepsDefaultsForUnset()
    {
        var options = new PipelineOptions { WorkRoot = "w", OutputRoot = "o" };

        var applied = ForgeSettingsResolver.ApplyWorkers(new ForgeSettings { EncodeWorkers = 5 }, options);

        Assert.Equal((options.DecodeWorkers, options.PostProcessWorkers, 5), (applied.DecodeWorkers, applied.PostProcessWorkers, applied.EncodeWorkers));
    }

    [Theory]
    [InlineData(null, "Enter the path")]
    [InlineData(@"tools\texconv.exe", "full path")]
    [InlineData(@"C:\Tools\notepad.exe", "must be texconv.exe")]
    [InlineData(@"C:\Missing\texconv.exe", "does not exist")]
    public void ValidateTexconvPath_Invalid_ExplainsWhy(string? path, string expected)
    {
        var problem = ForgeSettingsValidation.ValidateTexconvPath(path, _ => false);

        Assert.Contains(expected, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateTexconvPath_ExistingTexconv_IsValid()
    {
        Assert.Null(ForgeSettingsValidation.ValidateTexconvPath(@"C:\Tools\TEXCONV.EXE", _ => true));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("63", false)]
    [InlineData("64.5", false)]
    [InlineData("64", true)]
    [InlineData("2048", true)]
    [InlineData("2049", false)]
    public void ValidateRange_TileSize_AcceptsOnlyWholeNumbersInRange(string? value, bool valid)
    {
        var problem = ForgeSettingsValidation.ValidateRange(value is null ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), ForgeSettingLimits.MinTileSize, ForgeSettingLimits.MaxTileSize, "Tile size");

        Assert.Equal(valid, problem is null);
    }

    [Fact]
    public async Task FindTexconv_ConfiguredButMissing_ReportsItInsteadOfUsingTheBundledOne()
    {
        // Arrange
        var service = SettingsTestData.Service(fileExists: path => path.StartsWith(@"C:\App", StringComparison.Ordinal));
        await service.SaveAsync(new ForgeSettings { TexconvPath = @"D:\Gone\texconv.exe" }, Ct);

        // Act
        var found = service.FindTexconv(out var problem);

        // Assert
        Assert.Equal((null, true), (found, problem!.Contains(@"D:\Gone\texconv.exe", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task FindTexconv_NothingConfigured_UsesTheBundledOne()
    {
        // Arrange
        var service = SettingsTestData.Service(fileExists: path => path == @"C:\App\tools\texconv.exe");
        await service.LoadAsync(Ct);

        // Act
        var found = service.FindTexconv(out _);

        // Assert
        Assert.Equal(@"C:\App\tools\texconv.exe", found);
    }

    private sealed class ThrowingDatabase : IAppSettingsDatabase
    {
        public string DatabasePath => "broken";

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => throw new SqliteException("disk I/O error", 10);

        public Task SetAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default) => throw new SqliteException("disk I/O error", 10);
    }
}
