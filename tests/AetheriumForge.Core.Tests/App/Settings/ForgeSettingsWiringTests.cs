using AetheriumForge.Core.Concurrency;
using AetheriumForge.App.Pages.Forge;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Run;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Tests.App.Settings;

/// <summary>The runner and the pre-flight checks read the settings service (override, then auto profile, then default).</summary>
public sealed class ForgeSettingsWiringTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "af-settings-" + Guid.NewGuid().ToString("N"));
    private readonly FakeProjectSession _session = new();
    private readonly FakeBackend _backend = new();
    private readonly FakeAdapterProvider _adapters = new(RunTestData.Basic, RunTestData.Gtx1080);
    private JobStore _store = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = await JobStore.OpenAsync(Path.Combine(_root, "forge.db"), Ct);
        _session.Store = _store;
        _session.Current = new ProjectInfo(_root, @"C:\Game", @"C:\Game\Data", Path.Combine(_root, "output"), Path.Combine(_root, "work"), ForgeRules.Default);
        _backend.Installed.Add(RunTestData.Model("realesrgan-x4plus", "fp32"));
        _backend.Installed.Add(RunTestData.Model("realesrgan-x4plus-fp16", "fp16"));
        await _store.UpsertJobsAsync([RunTestData.Job(@"textures\a.dds", "realesrgan-x4plus")], Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A locked temp file is left for the OS to clean up.
        }
    }

    [Fact]
    public async Task BuildPlanAsync_TileOverrideAndProfile_UsesTheOverride()
    {
        // Arrange
        _backend.Profiles["realesrgan-x4plus"] = RunTestData.Profile("realesrgan-x4plus", "fp32", 448, 1.0);
        using var runner = await CreateRunnerAsync(new ForgeSettings { TileSizeOverride = 256 });

        // Act
        var plan = await runner.BuildPlanAsync(new ForgeRunRequest(), Ct);

        // Assert
        Assert.Equal(256, plan.Models["realesrgan-x4plus"].TileSize);
    }

    [Fact]
    public async Task BuildPlanAsync_PrecisionOverride_RunsThatVariantWithoutTheOtherPrecisionsProfile()
    {
        // Arrange
        _backend.Profiles["realesrgan-x4plus"] = RunTestData.Profile("realesrgan-x4plus", "fp32", 448, 1.0);
        using var runner = await CreateRunnerAsync(new ForgeSettings { PrecisionOverride = GpuProfiler.Fp16 });

        // Act
        var plan = await runner.BuildPlanAsync(new ForgeRunRequest(), Ct);

        // Assert
        var model = plan.Models["realesrgan-x4plus"];
        Assert.Equal(("realesrgan-x4plus-fp16", ForgeSettingLimits.DefaultTileSize, (double?)null), (model.Variant, model.TileSize, model.SecondsPerMegapixel));
    }

    [Fact]
    public async Task BuildPlanAsync_ProcessingSettings_ReachTheOptionsAndThePlan()
    {
        // Arrange
        using var runner = await CreateRunnerAsync(new ForgeSettings { TileOverlap = 40, DecodeWorkers = 3, PostProcessWorkers = 2, EncodeWorkers = 5 });

        // Act
        var plan = await runner.BuildPlanAsync(new ForgeRunRequest(), Ct);

        // Assert
        Assert.Equal((40, 3, 2, 5), (plan.TileOverlap, plan.Options.DecodeWorkers, plan.Options.PostProcessWorkers, plan.Options.EncodeWorkers));
    }

    [Fact]
    public async Task BuildPlanAsync_SettingsChangedAfterPlanning_PlanKeepsItsSnapshot()
    {
        // Arrange
        var settings = SettingsTestData.Service();
        await settings.SaveAsync(new ForgeSettings { TileOverlap = 16 }, Ct);
        using var runner = new ForgeRunner(_session, _adapters, _backend, new ChildProcessTracker(), NullLogger.Instance, settings, PrivateGpuLock());
        var plan = await runner.BuildPlanAsync(new ForgeRunRequest(), Ct);

        // Act
        await settings.SaveAsync(new ForgeSettings { TileOverlap = 64 }, Ct);

        // Assert
        Assert.Equal(16, plan.TileOverlap);
    }

    [Fact]
    public async Task PreflightProbe_ConfiguredModelsFolder_ListsTheModelsThere()
    {
        // Arrange
        var folder = Path.Combine(_root, "my-models");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "custom-x4.onnx"), [1, 2, 3], Ct);
        var settings = SettingsTestData.Service();
        await settings.SaveAsync(new ForgeSettings { ModelsFolder = folder }, Ct);
        using var store = new GpuProfileStore(Path.Combine(_root, "profiles.json"));
        var probe = new PreflightProbe(_adapters, store, settings);

        // Act
        var models = probe.DiscoverModels();

        // Assert
        Assert.Equal(["custom-x4"], models.Select(m => m.Name));
    }

    [Fact]
    public async Task PreflightProbe_ConfiguredTexconv_IsTheOneChecked()
    {
        // Arrange
        var texconv = Path.Combine(_root, "tools", "texconv.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(texconv)!);
        await File.WriteAllBytesAsync(texconv, [0], Ct);
        var settings = new ForgeSettingsService(new MemoryAppSettingsDatabase(), adapters => null, baseDirectory: Path.Combine(_root, "empty-app"));
        await settings.SaveAsync(new ForgeSettings { TexconvPath = texconv }, Ct);
        using var store = new GpuProfileStore(Path.Combine(_root, "profiles.json"));
        var probe = new PreflightProbe(_adapters, store, settings);

        // Act
        var found = probe.FindTexconv(out _);

        // Assert
        Assert.Equal(texconv, found);
    }

    [Fact]
    public async Task PreflightProbe_PreferredAdapter_ChecksCalibrationOnIt()
    {
        // Arrange
        var other = RunTestData.Gtx1080 with { Luid = 99, DirectMLDeviceId = 0, Name = "NVIDIA GeForce RTX 4090", DeviceId = 0x2684, DedicatedVideoMemory = 24UL << 30 };
        var adapters = new FakeAdapterProvider(RunTestData.Gtx1080, other);
        var settings = SettingsTestData.Service();
        await settings.SaveAsync(new ForgeSettings { AdapterKey = ForgeSettingsResolver.AdapterKey(RunTestData.Gtx1080) }, Ct);
        using var store = new GpuProfileStore(Path.Combine(_root, "profiles.json"));
        var probe = new PreflightProbe(adapters, store, settings);

        // Act
        var status = await probe.GetCalibrationAsync(["realesrgan-x4plus"], Ct);

        // Assert
        Assert.Equal(RunTestData.Gtx1080.Name, status.AdapterName);
    }

    [Fact]
    public async Task BuildPlanAsync_PreferredAdapterIsNotTheAutomaticOne_RunsOnThePreferredAdapter()
    {
        // Arrange
        var big = RunTestData.Gtx1080 with { Luid = 99, DirectMLDeviceId = 3, Name = "NVIDIA GeForce RTX 4090", DeviceId = 0x2684, DedicatedVideoMemory = 24UL << 30 };
        var settings = new ForgeSettingsService(new MemoryAppSettingsDatabase(), new GpuProfiler(new FakeAdapterProvider()).SelectAdapter);
        await settings.SaveAsync(new ForgeSettings { AdapterKey = ForgeSettingsResolver.AdapterKey(RunTestData.Gtx1080) }, Ct);
        using var runner = new ForgeRunner(_session, new FakeAdapterProvider(RunTestData.Gtx1080, big), _backend, new ChildProcessTracker(), NullLogger.Instance, settings, PrivateGpuLock());

        // Act
        var plan = await runner.BuildPlanAsync(new ForgeRunRequest(), Ct);

        // Assert
        Assert.Equal((RunTestData.Gtx1080.DirectMLDeviceId, (int?)RunTestData.Gtx1080.DirectMLDeviceId), (plan.Models["realesrgan-x4plus"].DeviceId, plan.TexconvDevice));
    }

    private async Task<ForgeRunner> CreateRunnerAsync(ForgeSettings values)
    {
        var settings = SettingsTestData.Service();
        await settings.SaveAsync(values, Ct);
        return new ForgeRunner(_session, _adapters, _backend, new ChildProcessTracker(), NullLogger.Instance, settings, PrivateGpuLock());
    }

    private GpuWorkLock PrivateGpuLock() => new("Aetherium Forge tests", $@"Local\AetheriumForge.Tests.Gpu.{Guid.NewGuid():N}", Path.Combine(_root, "gpu-work.owner"), null);
}
