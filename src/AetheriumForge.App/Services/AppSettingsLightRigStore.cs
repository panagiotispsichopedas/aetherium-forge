using AetheriumForge.Rendering.Lighting;

namespace AetheriumForge.App.Services;

/// <summary>
/// Keeps the 3D preview's light presets and last-used rig in the app settings table (<c>%LOCALAPPDATA%\AetheriumForge\app.db</c>), as JSON
/// (<see cref="LightRigJson"/>). Unreadable values load as "nothing stored" rather than failing the preview.
/// </summary>
public sealed class AppSettingsLightRigStore : ILightRigStore
{
    /// <summary>The settings key of the user's presets (a JSON array).</summary>
    public const string UserPresetsKey = "preview.lightPresets";

    /// <summary>The settings key of the last-used rig (a JSON object).</summary>
    public const string LastUsedKey = "preview.lastLightRig";

    private readonly IAppSettingsDatabase _database;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppSettingsLightRigStore"/> class.
    /// </summary>
    /// <param name="database">The app settings table.</param>
    public AppSettingsLightRigStore(IAppSettingsDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);

        _database = database;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LightRigPreset>> LoadUserPresetsAsync(CancellationToken cancellationToken = default) =>
        LightRigJson.DeserializePresets(await _database.GetAsync(UserPresetsKey, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public Task SaveUserPresetsAsync(IReadOnlyList<LightRigPreset> presets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(presets);

        return _database.SetAsync(new Dictionary<string, string?> { [UserPresetsKey] = LightRigJson.SerializePresets(presets) }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<LightRig?> LoadLastUsedAsync(CancellationToken cancellationToken = default) =>
        LightRigJson.TryDeserialize(await _database.GetAsync(LastUsedKey, cancellationToken).ConfigureAwait(false), out var rig) ? rig : null;

    /// <inheritdoc />
    public Task SaveLastUsedAsync(LightRig rig, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rig);

        return _database.SetAsync(new Dictionary<string, string?> { [LastUsedKey] = LightRigJson.Serialize(rig) }, cancellationToken);
    }
}
