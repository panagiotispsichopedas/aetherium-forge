using System.Globalization;
using System.Numerics;
using AetheriumForge.Rendering.Lighting;
using AetheriumForge.Rendering.Viewport;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AetheriumForge.Rendering.Controls;

/// <summary>
/// The lighting controls of the 3D preview, bound to a <see cref="Lighting.LightRig"/>: presets (built-in and the user's own), the key
/// light (gizmo, azimuth, elevation, intensity, Kelvin with a swatch), the hemisphere ambient, the torch (orbit angle, height and
/// distance relative to the mesh, colour or Kelvin, intensity, radius) and the extras (auto-orbit, light follows camera, exposure,
/// specular, normal strength, background). Self-contained: dock it beside any <see cref="MeshViewport"/> with <see cref="AttachTo"/>,
/// and give it an <see cref="ILightRigStore"/> to remember presets and the last-used rig.
/// </summary>
public sealed class LightingPanel : UserControl
{
    /// <summary>Defines the <see cref="LightRig"/> property.</summary>
    public static readonly StyledProperty<LightRig> LightRigProperty =
        AvaloniaProperty.Register<LightingPanel, LightRig>(nameof(LightRig), Lighting.LightRig.Default, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Defines the <see cref="ViewState"/> property.</summary>
    public static readonly StyledProperty<MeshViewState?> ViewStateProperty = AvaloniaProperty.Register<LightingPanel, MeshViewState?>(nameof(ViewState));

    /// <summary>How long the rig must stay unchanged before it is saved as the last-used rig.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(750);

    private const string CustomPresetName = "(custom)";

    private static readonly string[] OrbitChoices = ["Off", "Camera (turntable)", "Key light", "Torch"];
    private static readonly string[] BackgroundChoices = ["Neutral grey", "Dark", "Sky gradient"];

    private readonly List<Action> _refreshers = [];
    private readonly LightGizmo _gizmo = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ComboBox _presets = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _rename;
    private readonly Button _delete;
    private readonly StackPanel _nameRow = new() { Spacing = 4, IsVisible = false };
    private readonly TextBox _nameBox = new() { MaxLength = LightPresetLibrary.MaxNameLength };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange, IsVisible = false };
    private readonly DispatcherTimer _saveTimer;
    private LightPresetLibrary _library = new();
    private ILightRigStore? _store;
    private Func<string, Task>? _nameAction;
    private bool _refreshing;
    private bool _restored;
    private float _orbitSpeed = 30f;

    /// <summary>
    /// Initializes a new instance of the <see cref="LightingPanel"/> class.
    /// </summary>
    public LightingPanel()
    {
        _saveTimer = new DispatcherTimer { Interval = SaveDelay };
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer.Stop();
            await SaveLastUsedAsync().ConfigureAwait(true);
        };

        _rename = SmallButton("Rename…", () => BeginName("Rename preset", SelectedPresetName ?? string.Empty, RenamePresetAsync));
        _delete = SmallButton("Delete", DeletePresetAsync);
        Content = new ScrollViewer { Content = Build() };
        RefreshAll();
    }

    /// <summary>Raised when the store fails; the message is also shown in the panel.</summary>
    public event EventHandler<string>? StoreError;

    /// <summary>Gets or sets the rig being edited.</summary>
    public LightRig LightRig
    {
        get => GetValue(LightRigProperty);
        set => SetValue(LightRigProperty, value);
    }

    /// <summary>Gets or sets the viewport's view state (camera yaw and follow offset for the gizmo); set by <see cref="AttachTo"/>.</summary>
    public MeshViewState? ViewState
    {
        get => GetValue(ViewStateProperty);
        set => SetValue(ViewStateProperty, value);
    }

    /// <summary>Gets the preset list (built-in first, then the user's).</summary>
    public IReadOnlyList<LightRigPreset> Presets => _library.All;

    /// <summary>Gets the name of the preset whose lighting matches the rig, or <see langword="null"/> for a custom rig.</summary>
    public string? SelectedPresetName => _library.All.FirstOrDefault(p => p.Rig.HasSameLighting(LightRig))?.Name;

    /// <summary>
    /// Connects the panel to a viewport: the two share one rig (edits in either show in both) and the panel's gizmo follows the camera.
    /// </summary>
    /// <param name="viewport">The viewport.</param>
    public void AttachTo(MeshViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);

        LightRig = viewport.LightRig;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == LightRigProperty && !ReferenceEquals(viewport.LightRig, LightRig))
            {
                viewport.LightRig = LightRig;
            }
        };
        viewport.PropertyChanged += (_, e) =>
        {
            if (e.Property == MeshViewport.LightRigProperty && !ReferenceEquals(viewport.LightRig, LightRig))
            {
                LightRig = viewport.LightRig;
            }
        };
        viewport.ViewStateChanged += (_, state) => ViewState = state;
    }

    /// <summary>
    /// Loads the user's presets and restores the last-used rig from a store. Later edits are saved to it after
    /// <see cref="SaveDelay"/>.
    /// </summary>
    /// <param name="store">The store.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>A task that completes when the presets are loaded and the rig is restored.</returns>
    public async Task InitializeAsync(ILightRigStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        try
        {
            _library = new LightPresetLibrary(await store.LoadUserPresetsAsync(cancellationToken).ConfigureAwait(true));
            if (await store.LoadLastUsedAsync(cancellationToken).ConfigureAwait(true) is { } last)
            {
                LightRig = last;
            }
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            ReportStoreError($"Could not load the light presets: {ex.Message}");
        }

        _restored = true;
        RefreshAll();
    }

    /// <summary>Applies a preset's lighting, keeping the view settings (see <see cref="LightRig.WithLightingFrom"/>).</summary>
    /// <param name="name">The preset name.</param>
    /// <returns><see langword="true"/> when the preset exists.</returns>
    public bool ApplyPreset(string name)
    {
        if (_library.Find(name) is not { } preset)
        {
            return false;
        }

        LightRig = LightRig.WithLightingFrom(preset.Rig);
        return true;
    }

    /// <summary>Flushes a pending last-used save immediately (call when the preview closes).</summary>
    /// <returns>A task that completes when the rig is stored.</returns>
    public async Task FlushAsync()
    {
        if (_saveTimer.IsEnabled)
        {
            _saveTimer.Stop();
            await SaveLastUsedAsync().ConfigureAwait(true);
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == LightRigProperty)
        {
            RefreshAll();
            if (_restored && _store is not null)
            {
                _saveTimer.Stop();
                _saveTimer.Start();
            }
        }
        else if (change.Property == ViewStateProperty)
        {
            RefreshGizmo();
        }
    }

    private static bool IsStoreFailure(Exception ex) => ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Data.Common.DbException;

    private static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 10, 0, 2) };

    private static Button SmallButton(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Padding = new Thickness(8, 2) };
        button.Click += async (_, _) => await action().ConfigureAwait(true);
        return button;
    }

    private static Border Swatch(Func<Color> color, List<Action> refreshers)
    {
        var swatch = new Border { Width = 22, Height = 16, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        refreshers.Add(() => swatch.Background = new SolidColorBrush(color()));
        return swatch;
    }

    private static Color KelvinColor(float kelvin)
    {
        var (r, g, b) = ColorTemperature.ToSwatch(kelvin);
        return Color.FromRgb(r, g, b);
    }

    private static Color LinearColor(Vector3 linear)
    {
        static byte Encode(float v) => (byte)Math.Clamp(MathF.Round(MathF.Pow(Math.Clamp(v, 0f, 1f), 1f / 2.2f) * 255f), 0f, 255f);
        return Color.FromRgb(Encode(linear.X), Encode(linear.Y), Encode(linear.Z));
    }

    private StackPanel Build()
    {
        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 4 };

        // ── Presets ──
        panel.Children.Add(Header("Presets"));
        _presets.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _presets.SelectedItem is string name && name != CustomPresetName)
            {
                ApplyPreset(name);
            }
        };
        panel.Children.Add(_presets);
        var presetButtons = new WrapPanel { Orientation = Orientation.Horizontal };
        presetButtons.Children.Add(SmallButton("Save as…", () => BeginName("Save the current lighting as", string.Empty, SavePresetAsync)));
        presetButtons.Children.Add(_rename);
        presetButtons.Children.Add(_delete);
        foreach (var child in presetButtons.Children.OfType<Button>())
        {
            child.Margin = new Thickness(0, 0, 4, 4);
        }

        panel.Children.Add(presetButtons);
        _nameRow.Children.Add(_nameBox);
        var nameButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        nameButtons.Children.Add(SmallButton("OK", CommitNameAsync));
        nameButtons.Children.Add(SmallButton("Cancel", () =>
        {
            _nameRow.IsVisible = false;
            _status.IsVisible = false;
            return Task.CompletedTask;
        }));
        _nameRow.Children.Add(nameButtons);
        _nameBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                await CommitNameAsync().ConfigureAwait(true);
            }
        };
        panel.Children.Add(_nameRow);
        panel.Children.Add(_status);

        // ── Key light ──
        panel.Children.Add(Header("Key light"));
        panel.Children.Add(_gizmo);
        panel.Children.Add(new TextBlock { Text = "Drag the sun, or Alt+drag in the viewport.", Opacity = 0.65, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
        _gizmo.PropertyChanged += (_, e) =>
        {
            if (!_refreshing && (e.Property == LightGizmo.AzimuthDegreesProperty || e.Property == LightGizmo.ElevationDegreesProperty))
            {
                var follow = ViewState?.KeyAzimuthOffsetDegrees ?? 0f;
                LightRig = LightRig with
                {
                    Key = LightRig.Key with { AzimuthDegrees = LightMath.WrapDegrees(_gizmo.AzimuthDegrees - follow), ElevationDegrees = _gizmo.ElevationDegrees },
                };
            }
        };
        AddSlider(panel, "Azimuth °", -180, 180, r => r.Key.AzimuthDegrees, (r, v) => r with { Key = r.Key with { AzimuthDegrees = v } });
        AddSlider(panel, "Elevation °", -89, 89, r => r.Key.ElevationDegrees, (r, v) => r with { Key = r.Key with { ElevationDegrees = v } });
        AddSlider(panel, "Intensity", 0, 8, r => r.Key.Intensity, (r, v) => r with { Key = r.Key with { Intensity = v } });
        AddSlider(panel, "Kelvin", LightRig.MinKelvin, LightRig.MaxKelvin, r => r.Key.TemperatureKelvin, (r, v) => r with { Key = r.Key with { TemperatureKelvin = v } }, () => KelvinColor(LightRig.Key.TemperatureKelvin), "0");

        // ── Ambient ──
        panel.Children.Add(Header("Ambient"));
        AddSlider(panel, "Intensity", 0, 2, r => r.Ambient.Intensity, (r, v) => r with { Ambient = r.Ambient with { Intensity = v } });
        AddColor(panel, "Sky colour", r => r.Ambient.SkyColor, (r, c) => r with { Ambient = r.Ambient with { SkyColor = c } });
        AddColor(panel, "Ground colour", r => r.Ambient.GroundColor, (r, c) => r with { Ambient = r.Ambient with { GroundColor = c } });

        // ── Torch ──
        panel.Children.Add(Header("Torch (point light)"));
        panel.Children.Add(new TextBlock { Text = "Low, grazing light shows the relief of normal maps best.", Opacity = 0.65, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        AddToggle(panel, "On", r => r.Torch.Enabled, (r, v) => r with { Torch = r.Torch with { Enabled = v } });
        AddSlider(panel, "Angle °", -180, 180, r => r.Torch.OrbitAngleDegrees, (r, v) => r with { Torch = r.Torch with { OrbitAngleDegrees = v } });
        AddSlider(panel, "Height (×size)", -2, 3, r => r.Torch.Height, (r, v) => r with { Torch = r.Torch with { Height = v } });
        AddSlider(panel, "Distance (×size)", 0.2, 4, r => r.Torch.Distance, (r, v) => r with { Torch = r.Torch with { Distance = v } });
        AddSlider(panel, "Intensity", 0, 12, r => r.Torch.Intensity, (r, v) => r with { Torch = r.Torch with { Intensity = v } });
        AddSlider(panel, "Radius (×size)", 0.25, 10, r => r.Torch.Radius, (r, v) => r with { Torch = r.Torch with { Radius = v } });
        AddToggle(panel, "Colour from Kelvin", r => r.Torch.UseTemperature, (r, v) => r with { Torch = r.Torch with { UseTemperature = v } });
        AddSlider(panel, "Kelvin", LightRig.MinKelvin, LightRig.MaxKelvin, r => r.Torch.TemperatureKelvin, (r, v) => r with { Torch = r.Torch with { TemperatureKelvin = v, UseTemperature = true } }, () => KelvinColor(LightRig.Torch.TemperatureKelvin), "0");
        AddColor(panel, "Colour (RGB)", r => r.Torch.Color, (r, c) => r with { Torch = r.Torch with { Color = c, UseTemperature = false } });

        // ── Extras ──
        panel.Children.Add(Header("View"));
        var orbit = new ComboBox { ItemsSource = OrbitChoices, HorizontalAlignment = HorizontalAlignment.Stretch };
        orbit.SelectionChanged += (_, _) =>
        {
            if (_refreshing)
            {
                return;
            }

            LightRig = orbit.SelectedIndex switch
            {
                1 => LightRig with { AutoOrbit = AutoOrbitTarget.Camera, AutoOrbitDegreesPerSecond = _orbitSpeed },
                2 => LightRig with { AutoOrbit = AutoOrbitTarget.KeyLight, AutoOrbitDegreesPerSecond = _orbitSpeed },
                3 => LightRig with { AutoOrbit = AutoOrbitTarget.Torch, AutoOrbitDegreesPerSecond = _orbitSpeed },
                _ => LightRig with { AutoOrbitDegreesPerSecond = 0f },
            };
        };
        _refreshers.Add(() => orbit.SelectedIndex = LightRig.AutoOrbitDegreesPerSecond == 0f ? 0 : 1 + (int)LightRig.AutoOrbit);
        panel.Children.Add(Labeled("Auto-orbit", orbit));
        AddSlider(panel, "Orbit speed °/s", -120, 120, _ => _orbitSpeed, (r, v) =>
        {
            _orbitSpeed = v;
            return r.AutoOrbitDegreesPerSecond == 0f ? r : r with { AutoOrbitDegreesPerSecond = v };
        });
        AddToggle(panel, "Light follows camera", r => r.LightFollowsCamera, (r, v) => r with { LightFollowsCamera = v });
        AddSlider(panel, "Exposure (stops)", -4, 4, r => r.ExposureStops, (r, v) => r with { ExposureStops = v });
        AddToggle(panel, "Specular highlights", r => r.SpecularEnabled, (r, v) => r with { SpecularEnabled = v });
        AddSlider(panel, "Normal strength", 0, 3, r => r.NormalStrength, (r, v) => r with { NormalStrength = v });
        panel.Children.Add(new TextBlock { Text = "Specular and normal strength change the preview only, never the textures.", Opacity = 0.65, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        var background = new ComboBox { ItemsSource = BackgroundChoices, HorizontalAlignment = HorizontalAlignment.Stretch };
        background.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && background.SelectedIndex >= 0)
            {
                LightRig = LightRig with { Background = (PreviewBackground)background.SelectedIndex };
            }
        };
        _refreshers.Add(() => background.SelectedIndex = (int)LightRig.Background);
        panel.Children.Add(Labeled("Background", background));

        return panel;
    }

    private static StackPanel Labeled(string label, Control control) => new() { Spacing = 2, Children = { new TextBlock { Text = label, Opacity = 0.8 }, control } };

    private void AddSlider(StackPanel panel, string label, double min, double max, Func<LightRig, float> get, Func<LightRig, float, LightRig> set, Func<Color>? swatch = null, string format = "0.##")
    {
        var value = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(get(LightRig), min, max), VerticalAlignment = VerticalAlignment.Center };
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                value.Text = slider.Value.ToString(format, CultureInfo.CurrentCulture);
                if (!_refreshing)
                {
                    LightRig = set(LightRig, (float)slider.Value);
                }
            }
        };
        _refreshers.Add(() =>
        {
            slider.Value = Math.Clamp(get(LightRig), min, max);
            value.Text = get(LightRig).ToString(format, CultureInfo.CurrentCulture);
        });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("104,*,Auto,Auto") };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(value, 2);
        grid.Children.Add(text);
        grid.Children.Add(slider);
        grid.Children.Add(value);
        if (swatch is not null)
        {
            var border = Swatch(swatch, _refreshers);
            border.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(border, 3);
            grid.Children.Add(border);
        }

        panel.Children.Add(grid);
    }

    private void AddToggle(StackPanel panel, string label, Func<LightRig, bool> get, Func<LightRig, bool, LightRig> set)
    {
        var check = new CheckBox { Content = label };
        check.IsCheckedChanged += (_, _) =>
        {
            if (!_refreshing)
            {
                LightRig = set(LightRig, check.IsChecked == true);
            }
        };
        _refreshers.Add(() => check.IsChecked = get(LightRig));
        panel.Children.Add(check);
    }

    private void AddColor(StackPanel panel, string label, Func<LightRig, Vector3> get, Func<LightRig, Vector3, LightRig> set)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(Swatch(() => LinearColor(get(LightRig)), _refreshers));
        header.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var sliders = new StackPanel { Spacing = 2 };
        AddSlider(sliders, "Red", 0, 1, r => get(r).X, (r, v) => set(r, get(r) with { X = v }));
        AddSlider(sliders, "Green", 0, 1, r => get(r).Y, (r, v) => set(r, get(r) with { Y = v }));
        AddSlider(sliders, "Blue", 0, 1, r => get(r).Z, (r, v) => set(r, get(r) with { Z = v }));
        panel.Children.Add(new Expander { Header = header, Content = sliders, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4) });
    }

    private void RefreshAll()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            foreach (var refresh in _refreshers)
            {
                refresh();
            }

            var names = _library.All.Select(p => p.Name).ToList();
            var selected = SelectedPresetName;
            if (selected is null)
            {
                names.Insert(0, CustomPresetName);
            }

            if (_presets.ItemsSource is not IReadOnlyList<string> current || !current.SequenceEqual(names))
            {
                _presets.ItemsSource = names;
            }

            _presets.SelectedItem = selected ?? CustomPresetName;
            var isUser = selected is not null && _library.UserPresets.Any(p => p.Name == selected);
            _rename.IsEnabled = isUser;
            _delete.IsEnabled = isUser;
            RefreshGizmoCore();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshGizmo()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            RefreshGizmoCore();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshGizmoCore()
    {
        var follow = ViewState?.KeyAzimuthOffsetDegrees ?? 0f;
        _gizmo.ViewYawDegrees = ViewState?.CameraYawDegrees ?? Cameras.OrbitCamera.DefaultYaw;
        _gizmo.AzimuthDegrees = LightMath.WrapDegrees(LightRig.Key.AzimuthDegrees + follow);
        _gizmo.ElevationDegrees = LightRig.Key.ElevationDegrees;
        _gizmo.LightColor = KelvinColor(LightRig.Key.TemperatureKelvin);
    }

    private Task BeginName(string prompt, string initial, Func<string, Task> action)
    {
        _nameAction = action;
        _nameBox.PlaceholderText = prompt;
        _nameBox.Text = initial;
        _nameRow.IsVisible = true;
        _status.IsVisible = false;
        _nameBox.Focus();
        _nameBox.SelectAll();
        return Task.CompletedTask;
    }

    private async Task CommitNameAsync()
    {
        if (_nameAction is { } action)
        {
            await action(_nameBox.Text ?? string.Empty).ConfigureAwait(true);
        }
    }

    private async Task SavePresetAsync(string name)
    {
        var existing = _library.UserPresets.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        var error = _library.ValidateName(name, existing?.Name);
        if (error is not null)
        {
            ShowStatus(error);
            return;
        }

        _library.Save(name, LightRig);
        await PersistPresetsAsync().ConfigureAwait(true);
    }

    private async Task RenamePresetAsync(string name)
    {
        if (SelectedPresetName is not { } old)
        {
            return;
        }

        var error = _library.ValidateName(name, old);
        if (error is not null)
        {
            ShowStatus(error);
            return;
        }

        _library.Rename(old, name);
        await PersistPresetsAsync().ConfigureAwait(true);
    }

    private async Task DeletePresetAsync()
    {
        if (SelectedPresetName is { } name && _library.UserPresets.Any(p => p.Name == name))
        {
            _library.Delete(name);
            await PersistPresetsAsync().ConfigureAwait(true);
        }
    }

    private async Task PersistPresetsAsync()
    {
        _nameRow.IsVisible = false;
        _status.IsVisible = false;
        RefreshAll();
        if (_store is null)
        {
            return;
        }

        try
        {
            await _store.SaveUserPresetsAsync(_library.UserPresets).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            ReportStoreError($"Could not save the light presets: {ex.Message}");
        }
    }

    private async Task SaveLastUsedAsync()
    {
        if (_store is null)
        {
            return;
        }

        try
        {
            await _store.SaveLastUsedAsync(LightRig).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            ReportStoreError($"Could not remember the lighting: {ex.Message}");
        }
    }

    private void ShowStatus(string message)
    {
        _status.Text = message;
        _status.IsVisible = true;
    }

    private void ReportStoreError(string message)
    {
        ShowStatus(message);
        StoreError?.Invoke(this, message);
    }
}
