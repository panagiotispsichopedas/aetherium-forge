using AetheriumForge.App.Services;
using Avalonia.Styling;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class ThemeServiceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("af-theme-").FullName;
    private readonly AppSettingsDatabase _database;
    private readonly List<ThemeVariant> _applied = [];

    public ThemeServiceTests() => _database = new AppSettingsDatabase(Path.Combine(_folder, AppSettingsDatabase.FileName));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _database.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(null, ThemePreference.System)]
    [InlineData("", ThemePreference.System)]
    [InlineData("Light", ThemePreference.Light)]
    [InlineData("dark", ThemePreference.Dark)]
    [InlineData("Neon", ThemePreference.System)]
    [InlineData("7", ThemePreference.System)]
    public void Parse_StoredValue_MapsToPreference(string? stored, ThemePreference expected)
    {
        Assert.Equal(expected, ThemePreferences.Parse(stored));
    }

    [Theory]
    [InlineData(ThemePreference.System, "Default")]
    [InlineData(ThemePreference.Light, "Light")]
    [InlineData(ThemePreference.Dark, "Dark")]
    public void ToVariant_Preference_MapsToVariant(ThemePreference preference, string expectedKey)
    {
        Assert.Equal(expectedKey, ThemePreferences.ToVariant(preference).Key.ToString());
    }

    [Fact]
    public async Task LoadAsync_NothingStored_FollowsSystem()
    {
        var service = Create();

        await service.LoadAsync(Ct);

        Assert.Equal(ThemePreference.System, service.Current);
    }

    [Fact]
    public async Task SetAsync_AppliesImmediately()
    {
        var service = Create();

        await service.SetAsync(ThemePreference.Dark, Ct);

        Assert.Equal([ThemeVariant.Dark], _applied);
    }

    [Fact]
    public async Task SetAsync_PersistsForNextStart()
    {
        await Create().SetAsync(ThemePreference.Light, Ct);
        var next = Create();

        await next.LoadAsync(Ct);

        Assert.Equal(ThemePreference.Light, next.Current);
    }

    [Fact]
    public async Task SetAsync_RaisesChanged()
    {
        var service = Create();
        var raised = 0;
        service.Changed += (_, _) => raised++;

        await service.SetAsync(ThemePreference.Dark, Ct);

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task SetAsync_SameValue_DoesNotReapply()
    {
        var service = Create();

        await service.SetAsync(ThemePreference.System, Ct);

        Assert.Empty(_applied);
    }

    [Fact]
    public async Task ApplyCurrent_AfterLoad_AppliesStoredVariant()
    {
        await _database.SetAsync(new Dictionary<string, string?> { [AppSettingKeys.Theme] = "Dark" }, Ct);
        var service = Create();
        await service.LoadAsync(Ct);

        service.ApplyCurrent();

        Assert.Equal([ThemeVariant.Dark], _applied);
    }

    [Fact]
    public async Task SetAsync_UnknownValue_Throws()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Create().SetAsync((ThemePreference)42, Ct));
    }

    private ThemeService Create() => new(_database, _applied.Add);
}
