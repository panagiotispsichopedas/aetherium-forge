using AetheriumForge.App.Dev;
using AetheriumForge.App.Services;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class DevLastProjectTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("af-devlast-").FullName;
    private readonly List<AppSettingsDatabase> _databases = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ResolveAsync_ShellLastProject_IsUsed()
    {
        var database = Open();
        var project = Project("main");
        await new DatabaseAppSettingsStore(database).SaveAsync(new AppSettings { RecentProjects = [Project("other"), project], LastProject = project }, Ct);

        Assert.Equal(project, await DevLastProject.ResolveAsync(new DatabaseAppSettingsStore(database), database, cancellationToken: Ct));
    }

    [Fact]
    public async Task ResolveAsync_SameStoreAsProjectSession_SeesWhatTheShellSaved()
    {
        // ProjectSession persists through IAppSettingsStore (DatabaseAppSettingsStore over app.db); a second instance must read it back.
        var project = Project("main");
        await new DatabaseAppSettingsStore(Open()).SaveAsync(new AppSettings { RecentProjects = [project], LastProject = project }, Ct);

        var fresh = Open();

        Assert.Equal(project, await DevLastProject.ResolveAsync(new DatabaseAppSettingsStore(fresh), fresh, cancellationToken: Ct));
    }

    [Fact]
    public async Task ResolveAsync_LastProjectGone_FallsBackToMostRecentProject()
    {
        var database = Open();
        var gone = Path.Combine(_folder, "deleted");
        var recent = Project("recent");
        var store = new FakeStore(new AppSettings { LastProject = gone, RecentProjects = [gone, recent, Project("older")] });

        Assert.Equal(recent, await DevLastProject.ResolveAsync(store, database, cancellationToken: Ct));
    }

    [Fact]
    public async Task ResolveAsync_NoShellSettings_FallsBackToDevWindowProject()
    {
        var database = Open();
        var dev = Project("dev");
        await DevLastProject.RememberAsync(database, dev, Ct);

        Assert.Equal(dev, await DevLastProject.ResolveAsync(new DatabaseAppSettingsStore(database), database, cancellationToken: Ct));
    }

    [Fact]
    public async Task ResolveAsync_FolderWithoutForgeDb_IsSkipped()
    {
        var notProject = Directory.CreateDirectory(Path.Combine(_folder, "empty")).FullName;
        var store = new FakeStore(new AppSettings { LastProject = notProject, RecentProjects = [notProject] });

        Assert.Null(await DevLastProject.ResolveAsync(store, Open(), cancellationToken: Ct));
    }

    [Fact]
    public async Task ResolveAsync_NothingStored_ReturnsNull()
    {
        var database = Open();

        Assert.Null(await DevLastProject.ResolveAsync(new DatabaseAppSettingsStore(database), database, cancellationToken: Ct));
    }

    [Fact]
    public async Task ResolveAsync_ShellProjectBeatsDevWindowProject()
    {
        var database = Open();
        var shell = Project("shell");
        await DevLastProject.RememberAsync(database, Project("dev"), Ct);
        await new DatabaseAppSettingsStore(database).SaveAsync(new AppSettings { RecentProjects = [shell], LastProject = shell }, Ct);

        Assert.Equal(shell, await DevLastProject.ResolveAsync(new DatabaseAppSettingsStore(database), database, cancellationToken: Ct));
    }

    private string Project(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;
        File.WriteAllBytes(Path.Combine(folder, "forge.db"), []);
        return folder;
    }

    private AppSettingsDatabase Open()
    {
        var database = new AppSettingsDatabase(Path.Combine(_folder, AppSettingsDatabase.FileName));
        _databases.Add(database);
        return database;
    }

    private sealed class FakeStore(AppSettings settings) : IAppSettingsStore
    {
        public string FilePath => "fake";

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
