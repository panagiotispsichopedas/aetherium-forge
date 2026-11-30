using AetheriumForge.App.Pages.Settings;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Tests.App.Models;

namespace AetheriumForge.Core.Tests.App.Settings;

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly ModelsPageFixture _fixture = new();
    private readonly MemoryAppSettingsDatabase _database = new();
    private readonly FakeSettingsPageServices _services = new();
    private readonly ForgeSettingsService _settings;
    private readonly ThemeService _theme;
    private bool _downloading;

    public SettingsViewModelTests()
    {
        _settings = SettingsTestData.Service(_database, fileExists: FileExists);
        _theme = new ThemeService(_database, apply: _ => { });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Edit_TileOverride_MarksUnsavedChanges()
    {
        // Arrange
        var page = CreatePage();

        // Act
        page.IsTileOverrideEnabled = true;

        // Assert
        Assert.True(page.HasUnsavedChanges);
    }

    [Fact]
    public void Revert_AfterEdits_RestoresTheAppliedSettings()
    {
        // Arrange
        var page = CreatePage();
        page.TileOverlap = 40;
        page.TexconvPath = @"C:\Tools\texconv.exe";

        // Act
        page.RevertCommand.Execute(null);

        // Assert
        Assert.Equal((false, (decimal?)null, string.Empty), (page.HasUnsavedChanges, page.TileOverlap, page.TexconvPath));
    }

    [Fact]
    public async Task Apply_ValidDraft_StoresItForTheNextRun()
    {
        // Arrange
        var page = CreatePage();
        page.SelectedPrecision = page.PrecisionOptions.Single(option => option.Value == "fp16");
        page.IsTileOverrideEnabled = true;
        page.TileSizeOverride = 512;
        page.EncodeWorkers = 3;
        page.TexconvPath = @"C:\Tools\texconv.exe";

        // Act
        await page.ApplyCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(
            (false, new ForgeSettings { PrecisionOverride = "fp16", TileSizeOverride = 512, EncodeWorkers = 3, TexconvPath = @"C:\Tools\texconv.exe" }),
            (page.HasUnsavedChanges, _settings.Current));
    }

    [Fact]
    public async Task Apply_MissingTexconv_ShowsTheErrorAndSavesNothing()
    {
        // Arrange
        var page = CreatePage();
        page.TexconvPath = @"D:\Nowhere\texconv.exe";

        // Act
        await page.ApplyCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal((true, ForgeSettings.Default), (page.TexconvError is not null, _settings.Current));
    }

    [Fact]
    public async Task Apply_DatabaseFails_ShowsAnErrorAndKeepsTheDraft()
    {
        // Arrange
        var page = CreatePage();
        page.TileOverlap = 32;
        _database.FailWrites = true;

        // Act
        await page.ApplyCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal((true, true), (page.HasErrorStatus, page.HasUnsavedChanges));
    }

    [Fact]
    public void ModelsFolder_ChangedWhileForging_IsRejected()
    {
        // Arrange
        _fixture.Runner.SetState(PipelineState.Running);
        var page = CreatePage();

        // Act
        page.ModelsFolder = @"D:\Models";

        // Assert
        Assert.Contains("run is using the models folder", page.ModelsFolderError, StringComparison.Ordinal);
    }

    [Fact]
    public void ModelsFolder_ChangedWhileDownloading_IsRejected()
    {
        // Arrange
        _downloading = true;
        var page = CreatePage();

        // Act
        page.ModelsFolder = @"D:\Models";

        // Assert
        Assert.Contains("downloading", page.ModelsFolderError, StringComparison.Ordinal);
    }

    [Fact]
    public void ModelsFolder_Changed_WarnsThatModelsAreNotMoved()
    {
        // Arrange
        var page = CreatePage();

        // Act
        page.ModelsFolder = @"D:\Models";

        // Assert
        Assert.Contains("not moved", page.ModelsFolderWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void DiscardUnsavedChanges_Tracker_DropsTheDraft()
    {
        // Arrange
        var page = CreatePage();
        page.DecodeWorkers = 2;

        // Act
        ((IUnsavedChangesTracker)page).DiscardUnsavedChanges();

        // Assert
        Assert.False(page.HasUnsavedChanges);
    }

    [Fact]
    public void ResetGpuToAuto_WithOverrides_ClearsBoth()
    {
        // Arrange
        var page = CreatePage();
        page.SelectedPrecision = page.PrecisionOptions[2];
        page.IsTileOverrideEnabled = true;

        // Act
        page.ResetGpuToAutoCommand.Execute(null);

        // Assert
        Assert.Equal((null, (int?)null), (page.BuildDraft().PrecisionOverride, page.BuildDraft().TileSizeOverride));
    }

    [Fact]
    public async Task RunActive_RecalibrateIsLockedWithTheReason()
    {
        // Arrange
        var page = CreatePage();

        // Act
        _fixture.Runner.SetState(PipelineState.Running);

        // Assert
        var canCalibrate = await _fixture.Ui.ReadAsync(() => _fixture.ViewModel.CanCalibrate);
        Assert.Equal((true, false), (page.IsRecalibrateLocked, canCalibrate));
    }

    [Fact]
    public async Task EffectiveRows_TileOverride_ShowsTheOverrideAsTheSource()
    {
        // Arrange
        _fixture.Install(ModelsPageFixture.X4Plus);
        await _fixture.Ui.RunAsync(() => _fixture.ViewModel.RefreshAsync());
        var page = await _fixture.Ui.ReadAsync(CreatePage);

        // Act
        var row = await _fixture.Ui.ReadAsync(() =>
        {
            page.IsTileOverrideEnabled = true;
            page.TileSizeOverride = 256;
            return page.EffectiveRows.Single();
        });

        // Assert
        Assert.Equal("256 px (override)", row.TileText);
    }

    [Fact]
    public async Task Theme_PickDark_AppliesAndStoresItAtOnce()
    {
        // Arrange
        var page = CreatePage();

        // Act
        page.IsThemeDark = true;
        await page.BackgroundWork;

        // Assert
        Assert.Equal((ThemePreference.Dark, "Dark", false), (_theme.Current, await _database.GetAsync(AppSettingKeys.Theme, Ct), page.HasUnsavedChanges));
    }

    [Fact]
    public async Task SettingsChangedElsewhere_WhileDraftIsDirty_KeepsTheDraft()
    {
        // Arrange
        var page = CreatePage();
        page.TileOverlap = 40;

        // Act
        await _settings.SaveAsync(new ForgeSettings { EncodeWorkers = 4 }, Ct);

        // Assert
        Assert.Equal(((decimal?)40, (decimal?)null), (page.TileOverlap, page.EncodeWorkers));
    }

    [Fact]
    public void OpenLogFolder_Always_OpensTheLogFolder()
    {
        // Arrange
        var page = CreatePage();

        // Act
        page.OpenLogFolderCommand.Execute(null);

        // Assert
        Assert.Equal([@"C:\Logs"], _services.Opened);
    }

    private SettingsViewModel CreatePage() => new(
        _settings,
        _fixture.Adapters,
        _fixture.ViewModel,
        _services,
        @"C:\Logs",
        _theme,
        _fixture.Runner,
        hasActiveDownloads: () => _downloading,
        fileExists: FileExists);

    private static bool FileExists(string path) => path.StartsWith(@"C:\Tools\", StringComparison.Ordinal);

    private sealed class FakeSettingsPageServices : ISettingsPageServices
    {
        public List<string> Opened { get; } = [];

        public Task<string?> PickTexconvAsync(string? startFolder) => Task.FromResult<string?>(null);

        public Task<string?> PickModelsFolderAsync(string? startFolder) => Task.FromResult<string?>(null);

        public string? OpenFolder(string folder)
        {
            Opened.Add(folder);
            return null;
        }
    }
}
