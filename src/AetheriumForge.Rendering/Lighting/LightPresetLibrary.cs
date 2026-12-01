namespace AetheriumForge.Rendering.Lighting;

/// <summary>
/// Persists the user's light presets and the last-used rig. The app implements it on its settings table (<c>app.db</c>); the
/// <see cref="Controls.LightingPanel"/> works without one (nothing is remembered).
/// </summary>
public interface ILightRigStore
{
    /// <summary>Loads the user's presets.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The presets in display order; empty when none are stored.</returns>
    Task<IReadOnlyList<LightRigPreset>> LoadUserPresetsAsync(CancellationToken cancellationToken = default);

    /// <summary>Replaces the user's presets.</summary>
    /// <param name="presets">The presets in display order.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when they are stored.</returns>
    Task SaveUserPresetsAsync(IReadOnlyList<LightRigPreset> presets, CancellationToken cancellationToken = default);

    /// <summary>Loads the rig that was in use when the preview was last closed.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The rig, or <see langword="null"/> when none is stored or the stored value is unreadable.</returns>
    Task<LightRig?> LoadLastUsedAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores the rig in use.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when it is stored.</returns>
    Task SaveLastUsedAsync(LightRig rig, CancellationToken cancellationToken = default);
}

/// <summary>
/// The preset list of the lighting panel: the built-in presets followed by the user's. Enforces the naming rules (names are trimmed,
/// non-empty, at most <see cref="MaxNameLength"/> characters and unique without regard to case, built-in names included) and keeps
/// built-in presets read-only. Not thread-safe; used from the UI thread.
/// </summary>
public sealed class LightPresetLibrary
{
    /// <summary>The longest preset name.</summary>
    public const int MaxNameLength = 60;

    private readonly List<LightRigPreset> _user = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="LightPresetLibrary"/> class.
    /// </summary>
    /// <param name="userPresets">The stored user presets; invalid or clashing names are dropped.</param>
    public LightPresetLibrary(IEnumerable<LightRigPreset>? userPresets = null)
    {
        foreach (var preset in userPresets ?? [])
        {
            if (ValidateName(preset.Name, null) is null)
            {
                _user.Add(preset with { Name = preset.Name.Trim(), IsBuiltIn = false });
            }
        }
    }

    /// <summary>Gets the built-in presets followed by the user's.</summary>
    public IReadOnlyList<LightRigPreset> All => [.. LightRigPresets.BuiltIn, .. _user];

    /// <summary>Gets the user's presets.</summary>
    public IReadOnlyList<LightRigPreset> UserPresets => _user;

    /// <summary>Finds a preset by name (case-insensitive).</summary>
    /// <param name="name">The name.</param>
    /// <returns>The preset, or <see langword="null"/>.</returns>
    public LightRigPreset? Find(string name) => All.FirstOrDefault(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Checks a name for a new or renamed preset.</summary>
    /// <param name="name">The proposed name.</param>
    /// <param name="renaming">The name of the preset being renamed (it may keep its own name), or <see langword="null"/>.</param>
    /// <returns>An error message, or <see langword="null"/> when the name is acceptable.</returns>
    public string? ValidateName(string? name, string? renaming)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Enter a name.";
        }

        if (trimmed.Length > MaxNameLength)
        {
            return $"Use at most {MaxNameLength} characters.";
        }

        var clash = Find(trimmed);
        if (clash is not null && !string.Equals(clash.Name, renaming?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return clash.IsBuiltIn ? $"\"{clash.Name}\" is a built-in preset." : $"A preset named \"{clash.Name}\" already exists.";
        }

        return null;
    }

    /// <summary>Saves a rig as a new user preset, or overwrites the user preset of the same name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="rig">The rig.</param>
    /// <returns>The stored preset.</returns>
    /// <exception cref="ArgumentException">The name is invalid or belongs to a built-in preset.</exception>
    public LightRigPreset Save(string name, LightRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);

        var existing = _user.FindIndex(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
        var error = ValidateName(name, existing >= 0 ? _user[existing].Name : null);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(name));
        }

        var preset = new LightRigPreset(name!.Trim(), rig);
        if (existing >= 0)
        {
            _user[existing] = preset;
        }
        else
        {
            _user.Add(preset);
        }

        return preset;
    }

    /// <summary>Renames a user preset.</summary>
    /// <param name="oldName">The current name.</param>
    /// <param name="newName">The new name.</param>
    /// <returns>The renamed preset.</returns>
    /// <exception cref="InvalidOperationException">The preset is built in or does not exist.</exception>
    /// <exception cref="ArgumentException">The new name is invalid.</exception>
    public LightRigPreset Rename(string oldName, string newName)
    {
        var index = IndexOfUser(oldName);
        var error = ValidateName(newName, _user[index].Name);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(newName));
        }

        var renamed = _user[index] with { Name = newName.Trim() };
        _user[index] = renamed;
        return renamed;
    }

    /// <summary>Deletes a user preset.</summary>
    /// <param name="name">The name.</param>
    /// <exception cref="InvalidOperationException">The preset is built in or does not exist.</exception>
    public void Delete(string name) => _user.RemoveAt(IndexOfUser(name));

    private int IndexOfUser(string name)
    {
        var index = _user.FindIndex(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new InvalidOperationException(LightRigPresets.BuiltIn.Any(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase))
                ? $"\"{name}\" is a built-in preset; built-in presets cannot be changed."
                : $"There is no user preset named \"{name}\".");
        }

        return index;
    }
}
