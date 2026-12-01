using System.Numerics;
using AetheriumForge.App.Services;
using AetheriumForge.Rendering.Lighting;

namespace AetheriumForge.Core.Tests.Rendering;

public sealed class LightPresetTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("af-lightrig-").FullName;
    private readonly List<AppSettingsDatabase> _databases = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LightRig Custom => LightRig.Default with
    {
        Key = new KeyLight(-33.5f, 12.25f, 1.75f, 3200f),
        Ambient = new HemisphereAmbient(new Vector3(0.1f, 0.2f, 0.3f), new Vector3(0.4f, 0.5f, 0.6f), 0.7f),
        Torch = new PointLight(true, 77f, 0.3f, 1.6f, new Vector3(0.9f, 0.4f, 0.1f), 2100f, false, 4.5f, 3.5f),
        ExposureStops = -0.5f,
        LightFollowsCamera = true,
        AutoOrbit = AutoOrbitTarget.Torch,
        AutoOrbitDegreesPerSecond = 45f,
        SpecularEnabled = false,
        NormalStrength = 1.8f,
        Background = PreviewBackground.SkyGradient,
    };

    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Serialize_ThenDeserialize_RoundTripsEveryField()
    {
        var json = LightRigJson.Serialize(Custom);

        Assert.True(LightRigJson.TryDeserialize(json, out var rig) && rig == Custom);
    }

    [Fact]
    public void SerializePresets_ThenDeserialize_RoundTripsNamesAndRigs()
    {
        LightRigPreset[] presets = [new("Mine", Custom), new("Other", LightRig.Default)];

        var loaded = LightRigJson.DeserializePresets(LightRigJson.SerializePresets(presets));

        Assert.Equal(presets, loaded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void TryDeserialize_Garbage_ReturnsFalse(string? json)
    {
        Assert.False(LightRigJson.TryDeserialize(json, out _));
    }

    [Fact]
    public void TryDeserialize_PartialDocument_FillsMissingFieldsFromDefault()
    {
        LightRigJson.TryDeserialize("""{"keyIntensity":5}""", out var rig);

        Assert.Equal(LightRig.Default with { Key = LightRig.Default.Key with { Intensity = 5f } }, rig);
    }

    [Fact]
    public void TryDeserialize_OutOfRangeValues_AreClamped()
    {
        LightRigJson.TryDeserialize("""{"keyElevation":500,"keyKelvin":5,"normalStrength":99,"background":"Bogus"}""", out var rig);

        Assert.Equal((90f, ColorTemperature.MinKelvin, 4f, PreviewBackground.NeutralGrey), (rig!.Key.ElevationDegrees, rig.Key.TemperatureKelvin, rig.NormalStrength, rig.Background));
    }

    [Fact]
    public void DeserializePresets_DuplicateAndEmptyNames_AreSkipped()
    {
        var json = """[{"name":"A","rig":{}},{"name":"a","rig":{}},{"name":" ","rig":{}},{"name":"B"}]""";

        Assert.Equal(["A"], LightRigJson.DeserializePresets(json).Select(p => p.Name));
    }

    [Fact]
    public async Task Store_SaveUserPresets_LoadsFromAnotherInstance()
    {
        LightRigPreset[] presets = [new("Grazing torch", Custom)];
        await new AppSettingsLightRigStore(Open()).SaveUserPresetsAsync(presets, Ct);

        var loaded = await new AppSettingsLightRigStore(Open()).LoadUserPresetsAsync(Ct);

        Assert.Equal(presets, loaded);
    }

    [Fact]
    public async Task Store_SaveLastUsed_LoadsFromAnotherInstance()
    {
        await new AppSettingsLightRigStore(Open()).SaveLastUsedAsync(Custom, Ct);

        Assert.Equal(Custom, await new AppSettingsLightRigStore(Open()).LoadLastUsedAsync(Ct));
    }

    [Fact]
    public async Task Store_NothingStored_LoadsEmptyAndNull()
    {
        var store = new AppSettingsLightRigStore(Open());

        Assert.Equal((0, (LightRig?)null), ((await store.LoadUserPresetsAsync(Ct)).Count, await store.LoadLastUsedAsync(Ct)));
    }

    [Fact]
    public async Task Store_CorruptLastUsed_LoadsNull()
    {
        var database = Open();
        await database.SetAsync(new Dictionary<string, string?> { [AppSettingsLightRigStore.LastUsedKey] = "{broken" }, Ct);

        Assert.Null(await new AppSettingsLightRigStore(database).LoadLastUsedAsync(Ct));
    }

    [Fact]
    public void Library_All_ListsBuiltInFirst()
    {
        var library = new LightPresetLibrary([new LightRigPreset("Mine", Custom)]);

        Assert.Equal([.. LightRigPresets.BuiltIn.Select(p => p.Name), "Mine"], library.All.Select(p => p.Name));
    }

    [Fact]
    public void Library_Save_BuiltInName_Throws()
    {
        var library = new LightPresetLibrary();

        Assert.Throws<ArgumentException>(() => library.Save("dusk", Custom));
    }

    [Fact]
    public void Library_Save_ExistingUserName_Overwrites()
    {
        var library = new LightPresetLibrary([new LightRigPreset("Mine", LightRig.Default)]);

        library.Save(" mine ", Custom);

        Assert.Equal([new LightRigPreset("mine", Custom)], library.UserPresets);
    }

    [Fact]
    public void Library_Rename_ToFreeName_Renames()
    {
        var library = new LightPresetLibrary([new LightRigPreset("Mine", Custom)]);

        library.Rename("Mine", "Torch study");

        Assert.Equal(["Torch study"], library.UserPresets.Select(p => p.Name));
    }

    [Fact]
    public void Library_Rename_ToTakenName_Throws()
    {
        var library = new LightPresetLibrary([new LightRigPreset("A", Custom), new LightRigPreset("B", Custom)]);

        Assert.Throws<ArgumentException>(() => library.Rename("A", "b"));
    }

    [Fact]
    public void Library_Delete_BuiltIn_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new LightPresetLibrary().Delete("Overcast"));
    }

    [Fact]
    public void Library_Delete_UserPreset_Removes()
    {
        var library = new LightPresetLibrary([new LightRigPreset("Mine", Custom)]);

        library.Delete("MINE");

        Assert.Empty(library.UserPresets);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Library_ValidateName_Blank_ReturnsError(string name)
    {
        Assert.NotNull(new LightPresetLibrary().ValidateName(name, null));
    }

    private AppSettingsDatabase Open()
    {
        var database = new AppSettingsDatabase(Path.Combine(_folder, AppSettingsDatabase.FileName));
        _databases.Add(database);
        return database;
    }
}
