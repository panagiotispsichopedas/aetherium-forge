using AetheriumForge.App.Services;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class AppSettingsDatabaseTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("af-appdb-").FullName;
    private readonly List<AppSettingsDatabase> _databases = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DatabasePath => Path.Combine(_folder, AppSettingsDatabase.FileName);

    private LegacySettingsFiles Legacy => LegacySettingsFiles.In(_folder);

    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task GetAsync_MissingKey_ReturnsNull()
    {
        var database = Open();

        Assert.Null(await database.GetAsync("nothing", Ct));
    }

    [Fact]
    public async Task SetAsync_ThenGet_ReturnsValueFromAnotherInstance()
    {
        await Open().SetAsync(new Dictionary<string, string?> { ["theme"] = "Dark" }, Ct);

        Assert.Equal("Dark", await Open().GetAsync("theme", Ct));
    }

    [Fact]
    public async Task SetAsync_NullValue_DeletesKey()
    {
        var database = Open();
        await database.SetAsync(new Dictionary<string, string?> { ["k"] = "v" }, Ct);

        await database.SetAsync(new Dictionary<string, string?> { ["k"] = null }, Ct);

        Assert.Null(await database.GetAsync("k", Ct));
    }

    [Fact]
    public async Task InitializeAsync_UsesWal()
    {
        Assert.Equal("wal", await Open().GetJournalModeAsync(Ct), ignoreCase: true);
    }

    [Fact]
    public async Task Connections_UseBusyTimeout()
    {
        Assert.Equal(AppSettingsDatabase.BusyTimeoutMilliseconds, await Open().GetBusyTimeoutAsync(Ct));
    }

    [Fact]
    public async Task Import_LegacyRecentProjects_StoredAsRecentAndLast()
    {
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, """{ "recentProjects": [ "D:\\A", "D:\\B" ] }""", Ct);

        var store = new DatabaseAppSettingsStore(Open(Legacy));
        var settings = await store.LoadAsync(Ct);

        Assert.Equal(["D:\\A", "D:\\B"], settings.RecentProjects);
    }

    [Fact]
    public async Task Import_LegacyRecentProjects_SetsLastProject()
    {
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, """{ "recentProjects": [ "D:\\A", "D:\\B" ] }""", Ct);

        Assert.Equal("D:\\A", await Open(Legacy).GetAsync(AppSettingKeys.LastProject, Ct));
    }

    [Fact]
    public async Task Import_LegacyFirstRunDismissed_Stored()
    {
        await File.WriteAllTextAsync(Legacy.ModelsPageJson!, """{ "firstRunPromptDismissed": true }""", Ct);

        var settings = new DatabaseModelsPageSettings(Open(Legacy));

        Assert.True(await settings.IsFirstRunPromptDismissedAsync(Ct));
    }

    [Fact]
    public async Task Import_RenamesImportedFiles()
    {
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, """{ "recentProjects": [] }""", Ct);
        await File.WriteAllTextAsync(Legacy.ModelsPageJson!, """{ "firstRunPromptDismissed": false }""", Ct);

        await Open(Legacy).InitializeAsync(Ct);

        Assert.Equal(
            [false, false, true, true],
            [File.Exists(Legacy.AppSettingsJson!), File.Exists(Legacy.ModelsPageJson!), File.Exists(Legacy.AppSettingsJson + LegacySettingsFiles.ImportedSuffix), File.Exists(Legacy.ModelsPageJson + LegacySettingsFiles.ImportedSuffix)]);
    }

    [Fact]
    public async Task Import_RunsOnlyOnce()
    {
        await Open(Legacy).InitializeAsync(Ct);
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, """{ "recentProjects": [ "D:\\Late" ] }""", Ct);

        var recent = AppSettingsDatabase.DeserializeList(await Open(Legacy).GetAsync(AppSettingKeys.RecentProjects, Ct));

        Assert.Empty(recent);
    }

    [Fact]
    public async Task Import_DoesNotOverwriteExistingValues()
    {
        await Open().SetAsync(new Dictionary<string, string?> { [AppSettingKeys.FirstRunPromptDismissed] = "false" }, Ct);
        await File.WriteAllTextAsync(Legacy.ModelsPageJson!, """{ "firstRunPromptDismissed": true }""", Ct);

        Assert.Equal("false", await Open(Legacy).GetAsync(AppSettingKeys.FirstRunPromptDismissed, Ct));
    }

    [Fact]
    public async Task Import_CorruptFile_SkippedAndKept()
    {
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, "{ not json", Ct);

        var recent = AppSettingsDatabase.DeserializeList(await Open(Legacy).GetAsync(AppSettingKeys.RecentProjects, Ct));

        Assert.True(recent.Count == 0 && File.Exists(Legacy.AppSettingsJson!));
    }

    [Fact]
    public async Task Import_LockedFile_RetriedAtNextStart()
    {
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, """{ "recentProjects": [ "D:\\A" ] }""", Ct);
        using (new FileStream(Legacy.AppSettingsJson!, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Open(Legacy).InitializeAsync(Ct);
        }

        var recent = AppSettingsDatabase.DeserializeList(await Open(Legacy).GetAsync(AppSettingKeys.RecentProjects, Ct));

        Assert.Equal(["D:\\A"], recent);
    }

    [Fact]
    public async Task Import_ConcurrentInstances_ImportOnce()
    {
        await File.WriteAllTextAsync(Legacy.AppSettingsJson!, """{ "recentProjects": [ "D:\\A" ] }""", Ct);
        var first = Open(Legacy);
        var second = Open(Legacy);

        await Task.WhenAll(first.InitializeAsync(Ct), second.InitializeAsync(Ct));

        Assert.Equal(["D:\\A"], AppSettingsDatabase.DeserializeList(await first.GetAsync(AppSettingKeys.RecentProjects, Ct)));
    }

    [Fact]
    public async Task DatabaseAppSettingsStore_SaveThenLoad_RoundTripsRecent()
    {
        var store = new DatabaseAppSettingsStore(Open());

        await store.SaveAsync(new AppSettings { RecentProjects = ["D:\\X", "D:\\Y"] }, Ct);

        Assert.Equal(["D:\\X", "D:\\Y"], (await new DatabaseAppSettingsStore(Open()).LoadAsync(Ct)).RecentProjects);
    }

    [Fact]
    public async Task DatabaseAppSettingsStore_Save_WritesLastProject()
    {
        var database = Open();

        await new DatabaseAppSettingsStore(database).SaveAsync(new AppSettings { RecentProjects = ["D:\\X", "D:\\Y"] }, Ct);

        Assert.Equal("D:\\X", await database.GetAsync(AppSettingKeys.LastProject, Ct));
    }

    [Fact]
    public async Task DatabaseAppSettingsStore_Load_DropsInvalidEntries()
    {
        var database = Open();
        await database.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.RecentProjects] = """["relative","D:\\Ok"]""" }, Ct);

        Assert.Equal(["D:\\Ok"], (await new DatabaseAppSettingsStore(database).LoadAsync(Ct)).RecentProjects);
    }

    [Fact]
    public async Task DatabaseAppSettingsStore_Load_DamagedRecentList_LogsWarning()
    {
        var database = Open();
        await database.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.RecentProjects] = "{oops" }, Ct);
        var logger = new AetheriumForge.Core.Tests.Imaging.ListLogger<DatabaseAppSettingsStore>();

        await new DatabaseAppSettingsStore(database, logger).LoadAsync(Ct);

        Assert.Contains(logger.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Message.Contains("damaged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DatabaseAppSettingsStore_Load_DamagedRecentList_KeepsLastProject()
    {
        var database = Open();
        await database.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.RecentProjects] = "{oops", [AppSettingKeys.LastProject] = "D:\\Last" }, Ct);

        var settings = await new DatabaseAppSettingsStore(database).LoadAsync(Ct);

        Assert.Equal((0, "D:\\Last"), (settings.RecentProjects.Count, settings.LastProject));
    }

    [Fact]
    public async Task DatabaseAppSettingsStore_Save_ExplicitLastProject_WinsOverRecentHead()
    {
        var database = Open();

        await new DatabaseAppSettingsStore(database).SaveAsync(new AppSettings { RecentProjects = ["D:\\X"], LastProject = "D:\\Y" }, Ct);

        Assert.Equal("D:\\Y", await database.GetAsync(AppSettingKeys.LastProject, Ct));
    }

    [Fact]
    public async Task DatabaseModelsPageSettings_SetThenRead_RoundTrips()
    {
        var settings = new DatabaseModelsPageSettings(Open());

        await settings.SetFirstRunPromptDismissedAsync(true, Ct);

        Assert.True(await new DatabaseModelsPageSettings(Open()).IsFirstRunPromptDismissedAsync(Ct));
    }

    [Fact]
    public void DeserializeList_Garbage_ReturnsEmpty()
    {
        Assert.Empty(AppSettingsDatabase.DeserializeList("{oops"));
    }

    private AppSettingsDatabase Open(LegacySettingsFiles? legacy = null)
    {
        var database = new AppSettingsDatabase(DatabasePath, legacy);
        _databases.Add(database);
        return database;
    }
}
