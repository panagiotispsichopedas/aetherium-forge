using AetheriumForge.App.Controls;
using AetheriumForge.App.Pages.Forge;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Tests.App.Run;

namespace AetheriumForge.Core.Tests.App.Forge;

public sealed class PreflightViewModelTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private readonly FakePreflightProbe _probe = new();
    private readonly FakeNavigation _navigation = new(AppPage.Forge);
    private readonly FakeProjectSession _session = new();
    private JobStore _store = null!;
    private string? _modelOverride;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _store = await JobStore.OpenAsync(Path.Combine(_folder, "forge.db"), Ct);
        await _store.UpsertJobsAsync([RunTestData.Job(@"textures\a.dds", "realesrgan-x4plus"), RunTestData.Job(@"textures\b.dds", "realesrgan-x4plus")], Ct);
        _session.Current = new ProjectInfo(_folder, @"C:\Game", @"C:\Game\Data", Path.Combine(_folder, "output"), Path.Combine(_folder, "work"), ForgeRules.Default);
        _session.Store = _store;
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task RecheckAsync_EverythingPresent_RequiredPassed()
    {
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.Equal((true, null), (preflight.RequiredPassed, preflight.BlockedReason));
    }

    [Fact]
    public async Task RecheckAsync_EverythingPresent_EveryCheckPassed()
    {
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.All(preflight.Checks, check => Assert.Equal(ChecklistState.Passed, check.State));
    }

    [Fact]
    public async Task RecheckAsync_NoProject_ProjectFailsWithGoToProjectFix()
    {
        _session.Current = null;
        _session.Store = null;
        var preflight = Create();

        await preflight.RecheckAsync();

        var project = preflight[PreflightCheckKind.Project];
        Assert.Equal((ChecklistState.Failed, PreflightFix.OpenProject, false), (project.State, project.Fix, preflight.RequiredPassed));
    }

    [Fact]
    public async Task RecheckAsync_NothingQueued_ProjectFails()
    {
        await _store.SetStateAsync([1, 2], JobState.Done, null, Ct);
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.Equal(ChecklistState.Failed, preflight[PreflightCheckKind.Project].State);
    }

    [Fact]
    public async Task RecheckAsync_ModelMissing_ModelsFailWithOpenModelsFix()
    {
        _probe.Models.Clear();
        var preflight = Create();

        await preflight.RecheckAsync();

        var models = preflight[PreflightCheckKind.Models];
        Assert.Equal((ChecklistState.Failed, PreflightFix.OpenModels, "Not installed: realesrgan-x4plus"), (models.State, models.Fix, models.Detail));
    }

    [Fact]
    public async Task RecheckAsync_ModelOverrideNotInstalled_ModelsFail()
    {
        _modelOverride = "realesr-general-x4v3";
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.Equal(ChecklistState.Failed, preflight[PreflightCheckKind.Models].State);
    }

    [Fact]
    public async Task RecheckAsync_NotCalibrated_WarningDoesNotBlockStart()
    {
        _probe.Calibrated.Clear();
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.Equal((ChecklistState.Warning, true), (preflight[PreflightCheckKind.Gpu].State, preflight.RequiredPassed));
    }

    [Fact]
    public async Task RecheckAsync_TexconvMissing_BlocksStartWithItsProblem()
    {
        _probe.TexconvProblem = "texconv.exe was not found.";
        var preflight = Create();

        await preflight.RecheckAsync();

        // The problem first, then where texconv must be; the fix opens Models & GPU → Settings (texconv path).
        Assert.Equal((false, true), (preflight.RequiredPassed, preflight.BlockedReason?.StartsWith("texconv found: texconv.exe was not found. It ships with the app in", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RecheckAsync_NotEnoughDisk_DiskFailsWithOpenStyleFix()
    {
        _probe.FreeBytes = 1024;
        var preflight = Create();

        await preflight.RecheckAsync();

        var disk = preflight[PreflightCheckKind.Disk];
        Assert.Equal((ChecklistState.Failed, PreflightFix.OpenStyle, false), (disk.State, disk.Fix, preflight.RequiredPassed));
    }

    [Fact]
    public async Task RecheckAsync_FreeSpaceUnknown_WarningDoesNotBlockStart()
    {
        _probe.FreeBytes = null;
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.Equal((ChecklistState.Warning, true), (preflight[PreflightCheckKind.Disk].State, preflight.RequiredPassed));
    }

    [Fact]
    public async Task RecheckAsync_ChecksTheOutputDrive()
    {
        var preflight = Create();

        await preflight.RecheckAsync();

        Assert.Equal(_session.Current!.OutputRoot, _probe.LastFreeSpaceFolder);
    }

    [Fact]
    public async Task RecheckAsync_ProbeThrows_FailsClosedAfterAnEarlierPass()
    {
        var preflight = Create();
        await preflight.RecheckAsync();
        _probe.Throw = new System.ComponentModel.Win32Exception(5, "DXGI gone");

        await preflight.RecheckAsync();

        Assert.Equal((false, ChecklistState.Failed), (preflight.RequiredPassed, preflight[PreflightCheckKind.Project].State));
    }

    [Fact]
    public void BlockedReason_BeforeFirstCheck_SaysChecking()
    {
        var preflight = Create();

        Assert.Equal("Checking…", preflight.BlockedReason);
    }

    [Theory]
    [InlineData(PreflightFix.OpenProject, AppPage.Scan)]
    [InlineData(PreflightFix.OpenModels, AppPage.Models)]
    [InlineData(PreflightFix.OpenStyle, AppPage.Style)]
    [InlineData(PreflightFix.OpenSettings, AppPage.Settings)]
    public void FixCommand_Fix_OpensItsPage(PreflightFix fix, AppPage expected)
    {
        var preflight = Create();

        preflight.FixCommand.Execute(fix);

        Assert.Equal(expected, _navigation.Current);
    }

    [Fact]
    public void EstimateOutputBytes_Job_IsBc7WithMipsAtTarget()
    {
        // 512×256 source with a 2048 target: 2048×1024 pixels, one byte each, plus a third for the mips.
        var job = RunTestData.Job("a.dds", "m") with { SourceWidth = 512, SourceHeight = 256, Target = 2048 };

        var bytes = PreflightViewModel.EstimateOutputBytes([job]);

        Assert.Equal(2048L * 1024 * 4 / 3, bytes);
    }

    [Fact]
    public void RequestRecheck_BeforeTheDelay_DoesNotCheck()
    {
        var time = new Pipeline.Progress.ManualTimeProvider();
        var preflight = new PreflightViewModel(_session, _probe, _navigation, timeProvider: time);

        preflight.RequestRecheck();
        time.Advance(PreflightViewModel.DefaultRecheckDelay / 2);

        Assert.Equal(0, _probe.TexconvLookups);
    }

    [Fact]
    public async Task RequestRecheck_Burst_ChecksOnce()
    {
        var time = new Pipeline.Progress.ManualTimeProvider();
        var preflight = new PreflightViewModel(_session, _probe, _navigation, timeProvider: time);

        preflight.RequestRecheck();
        preflight.RequestRecheck();
        preflight.RequestRecheck();
        time.Advance(PreflightViewModel.DefaultRecheckDelay);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while ((_probe.TexconvLookups == 0 || preflight.IsChecking) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, Ct);
        }

        Assert.Equal((1, true), (_probe.TexconvLookups, preflight.RequiredPassed));
    }

    [Fact]
    public async Task RecheckAsync_ProfileCalibratedOnLowFreeMemory_WarnsAndOffersRecalibrate()
    {
        // Arrange
        _probe.Concerns.Add(new GpuProfileConcern("realesrgan-x4plus", "was calibrated with only 451 MiB of 8,192 MiB video memory free (tile 64)"));
        var preflight = new PreflightViewModel(_session, _probe, _navigation, () => _modelOverride, calibrate: _ => Task.FromResult<string?>(null));

        // Act
        await preflight.RecheckAsync();

        // Assert
        var gpu = preflight[PreflightCheckKind.Gpu];
        Assert.Equal((ChecklistState.Warning, PreflightFix.Recalibrate), (gpu.State, gpu.Fix));
    }

    [Fact]
    public async Task RecalibrateAsync_FlaggedProfile_CalibratesItsFamilyInPlace()
    {
        // Arrange
        var calibrated = new List<string>();
        _probe.Concerns.Add(new GpuProfileConcern("realesrgan-x4plus", "uses tile 64"));
        var preflight = new PreflightViewModel(_session, _probe, _navigation, () => _modelOverride, calibrate: family =>
        {
            calibrated.Add(family);
            _probe.Concerns.Clear();
            return Task.FromResult<string?>(null);
        });
        await preflight.RecheckAsync();

        // Act
        await preflight.RecalibrateAsync();

        // Assert
        Assert.Equal(("realesrgan-x4plus", ChecklistState.Passed), (string.Join(',', calibrated), preflight[PreflightCheckKind.Gpu].State));
    }

    [Fact]
    public async Task RecheckAsync_FlaggedProfileWithoutCalibrator_OffersOpenSettings()
    {
        // Arrange
        _probe.Concerns.Add(new GpuProfileConcern("realesrgan-x4plus", "uses tile 64"));
        var preflight = Create();

        // Act
        await preflight.RecheckAsync();

        // Assert
        Assert.Equal(PreflightFix.OpenSettings, preflight[PreflightCheckKind.Gpu].Fix);
    }

    private PreflightViewModel Create() => new(_session, _probe, _navigation, () => _modelOverride);
}
