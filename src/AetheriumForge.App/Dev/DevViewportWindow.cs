using System.Numerics;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Geometry;
using AetheriumForge.Rendering.Lighting;
using AetheriumForge.Rendering.Textures;
using AetheriumForge.Rendering.Viewport;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace AetheriumForge.App.Dev;

/// <summary>
/// Developer window for the M9 3D preview proof of concept, opened with <c>--dev-3d</c>: synthetic meshes with procedural before/after
/// textures, NIF + DDS loading from disk, a slider for every <see cref="LightRig"/> field, and the GL renderer string and frame rate.
/// Built in code because it is a throwaway test harness, not product UI.
/// </summary>
internal sealed class DevViewportWindow : Window
{
    /// <summary>The command-line flag that opens this window instead of the main window.</summary>
    public const string Flag = "--dev-3d";

    private readonly IServiceProvider _services;
    private readonly MeshPreviewPanel _preview = new();
    private readonly TextBlock _renderer = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _stats = new();
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
    private readonly List<Action> _refreshers = [];
    private readonly ComboBox _meshPicker = new();
    private readonly ComboBox _sizePicker = new();
    private bool _refreshing;
    private readonly string? _capturePath;
    private int _textureSize = 1024;
    private MeshViewportStats? _lastStats;

    /// <summary>
    /// Initializes a new instance of the <see cref="DevViewportWindow"/> class.
    /// </summary>
    /// <param name="services">App services (texconv settings, and the NIF reader when registered).</param>
    /// <param name="capturePath">
    /// When set (<c>--capture &lt;file.png&gt;</c>), runs a scripted check instead of waiting for input: a frame-time benchmark on a
    /// 50k-triangle sphere with 2048² textures, then orbits the camera and saves frames next to this path, writes a report and closes.
    /// </param>
    public DevViewportWindow(IServiceProvider services, string? capturePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        _services = services;
        _capturePath = capturePath;
        Title = "Aetherium Forge – 3D preview (dev)";
        Width = 1400;
        Height = 900;

        var viewport = _preview.Viewport;
        viewport.RendererInfoChanged += (_, _) => _renderer.Text = viewport.RendererInfo;
        viewport.StatsUpdated += (_, s) => _lastStats = s;
        viewport.StatsUpdated += (_, s) => _stats.Text = $"{s.FramesPerSecond:0.0} fps · {s.AverageFrameMilliseconds:0.00} ms/frame · {s.TriangleCount:N0} triangles";
        viewport.PropertyChanged += (_, e) =>
        {
            if (e.Property == MeshViewport.LightRigProperty)
            {
                RefreshSliders();
            }
        };

        var status = new StackPanel { Margin = new Thickness(8, 4), Spacing = 2, Children = { _renderer, _stats, _message } };
        var root = new DockPanel();
        DockPanel.SetDock(status, Dock.Bottom);
        var side = new ScrollViewer { Width = 340, Content = BuildSidePanel() };
        DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(status);
        root.Children.Add(side);
        root.Children.Add(_preview);
        Content = root;

        Opened += async (_, _) =>
        {
            if (_capturePath is null)
            {
                await LoadSyntheticAsync().ConfigureAwait(true);
            }
            else
            {
                await RunCaptureScriptAsync(_capturePath).ConfigureAwait(true);
            }
        };
    }

    private MeshViewport Viewport => _preview.Viewport;

    private StackPanel BuildSidePanel()
    {
        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 6 };

        panel.Children.Add(Header("Mesh"));
        _meshPicker.ItemsSource = new[] { "UV sphere", "UV sphere (50k triangles)", "Cube", "Bumpy plane" };
        _meshPicker.SelectedIndex = 0;
        _meshPicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _meshPicker.SelectionChanged += async (_, _) => await LoadSyntheticAsync().ConfigureAwait(true);
        panel.Children.Add(_meshPicker);

        _sizePicker.ItemsSource = new[] { "512²", "1024²", "2048²" };
        _sizePicker.SelectedIndex = 1;
        _sizePicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _sizePicker.SelectionChanged += async (_, _) =>
        {
            _textureSize = 512 << _sizePicker.SelectedIndex;
            await LoadSyntheticAsync().ConfigureAwait(true);
        };
        panel.Children.Add(Labeled("Procedural texture size", _sizePicker));

        panel.Children.Add(Button("Load NIF…", LoadNifAsync));
        panel.Children.Add(Button("Load before DDS (diffuse, _n, _g)…", () => LoadDdsAsync(after: false)));
        panel.Children.Add(Button("Load after DDS (diffuse, _n, _g)…", () => LoadDdsAsync(after: true)));

        var cameraRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        cameraRow.Children.Add(Button("Frame (F)", () =>
        {
            Viewport.FrameMesh();
            return Task.CompletedTask;
        }));
        cameraRow.Children.Add(Button("Reset camera (R)", () =>
        {
            Viewport.ResetCamera();
            return Task.CompletedTask;
        }));
        panel.Children.Add(cameraRow);
        panel.Children.Add(Button("Save screenshot…", SaveScreenshotAsync));

        panel.Children.Add(Header("Shading"));
        panel.Children.Add(Check("Normal map green up (Y+)", Viewport.NormalGreenUp, v => Viewport.NormalGreenUp = v));
        panel.Children.Add(Check("Cull back faces", Viewport.CullBackFaces, v => Viewport.CullBackFaces = v));
        panel.Children.Add(Check("Continuous rendering (measure frame time)", Viewport.ContinuousRendering, v => Viewport.ContinuousRendering = v));
        var debug = new ComboBox { ItemsSource = Enum.GetValues<MeshDebugView>(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        debug.SelectionChanged += (_, _) => Viewport.DebugView = debug.SelectedItem is MeshDebugView view ? view : MeshDebugView.Lit;
        panel.Children.Add(Labeled("Debug view", debug));

        panel.Children.Add(Header("Light rig"));
        var presets = new ComboBox { ItemsSource = LightRig.Presets.Select(p => p.Name).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        presets.SelectionChanged += (_, _) => Viewport.LightRig = LightRig.Presets[Math.Max(presets.SelectedIndex, 0)].Rig;
        panel.Children.Add(Labeled("Preset", presets));

        panel.Children.Add(SubHeader("Key light (Alt+drag in the viewport)"));
        AddSlider(panel, "Azimuth°", -180, 180, r => r.Key.AzimuthDegrees, (r, v) => r with { Key = r.Key with { AzimuthDegrees = v } });
        AddSlider(panel, "Elevation°", -89, 89, r => r.Key.ElevationDegrees, (r, v) => r with { Key = r.Key with { ElevationDegrees = v } });
        AddSlider(panel, "Intensity", 0, 8, r => r.Key.Intensity, (r, v) => r with { Key = r.Key with { Intensity = v } });
        AddSlider(panel, "Temperature K", 1500, 12000, r => r.Key.TemperatureKelvin, (r, v) => r with { Key = r.Key with { TemperatureKelvin = v } });

        panel.Children.Add(SubHeader("Ambient (sky / ground hemisphere)"));
        AddSlider(panel, "Intensity", 0, 2, r => r.Ambient.Intensity, (r, v) => r with { Ambient = r.Ambient with { Intensity = v } });
        AddColorSliders(panel, "Sky", r => r.Ambient.SkyColor, (r, c) => r with { Ambient = r.Ambient with { SkyColor = c } });
        AddColorSliders(panel, "Ground", r => r.Ambient.GroundColor, (r, c) => r with { Ambient = r.Ambient with { GroundColor = c } });

        panel.Children.Add(SubHeader("Torch (point light)"));
        var torch = Check("Enabled", Viewport.LightRig.Torch.Enabled, v => Viewport.LightRig = Viewport.LightRig with { Torch = Viewport.LightRig.Torch with { Enabled = v } });
        _refreshers.Add(() => torch.IsChecked = Viewport.LightRig.Torch.Enabled);
        panel.Children.Add(torch);
        AddSlider(panel, "Offset X (radii)", -3, 3, r => r.Torch.Offset.X, (r, v) => r with { Torch = r.Torch with { Offset = r.Torch.Offset with { X = v } } });
        AddSlider(panel, "Offset Y (radii)", -3, 3, r => r.Torch.Offset.Y, (r, v) => r with { Torch = r.Torch with { Offset = r.Torch.Offset with { Y = v } } });
        AddSlider(panel, "Offset Z (radii)", -3, 3, r => r.Torch.Offset.Z, (r, v) => r with { Torch = r.Torch with { Offset = r.Torch.Offset with { Z = v } } });
        AddColorSliders(panel, "Colour", r => r.Torch.Color, (r, c) => r with { Torch = r.Torch with { Color = c } });
        AddSlider(panel, "Intensity", 0, 12, r => r.Torch.Intensity, (r, v) => r with { Torch = r.Torch with { Intensity = v } });
        AddSlider(panel, "Radius (radii)", 0.25, 10, r => r.Torch.Radius, (r, v) => r with { Torch = r.Torch with { Radius = v } });

        panel.Children.Add(SubHeader("Camera / output"));
        AddSlider(panel, "Exposure (stops)", -4, 4, r => r.ExposureStops, (r, v) => r with { ExposureStops = v });
        AddSlider(panel, "Auto-orbit °/s", -90, 90, r => r.AutoOrbitDegreesPerSecond, (r, v) => r with { AutoOrbitDegreesPerSecond = v });
        var follows = Check("Light follows camera", Viewport.LightRig.LightFollowsCamera, v => Viewport.LightRig = Viewport.LightRig with { LightFollowsCamera = v });
        _refreshers.Add(() => follows.IsChecked = Viewport.LightRig.LightFollowsCamera);
        panel.Children.Add(follows);

        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Text = "Left drag: orbit · Middle or Shift+left drag: pan · Wheel: zoom · Alt+left drag: key light · Double-click or F: frame · R: reset · Drag the white line to move the split.",
        });

        return panel;
    }

    private async Task LoadSyntheticAsync()
    {
        var meshIndex = _meshPicker.SelectedIndex;
        var size = _textureSize;
        _message.Text = $"Generating procedural {size}² textures…";
        var (mesh, sets) = await Task.Run(() =>
        {
            PreviewMesh m = meshIndex switch
            {
                1 => SyntheticMeshes.Sphere(segments: 160, rings: 161),
                2 => SyntheticMeshes.Cube(),
                3 => SyntheticMeshes.BumpyPlane(),
                _ => SyntheticMeshes.Sphere(),
            };
            return (m, ProceduralTextures.CreateBrickSets(size));
        }).ConfigureAwait(true);

        Viewport.BeforeTextures = sets.Before;
        Viewport.AfterTextures = sets.After;
        Viewport.Mesh = mesh;
        Viewport.ResetCamera();
        _message.Text = string.Empty;
    }

    private async Task SaveScreenshotAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the viewport frame",
            SuggestedFileName = "mesh-preview.png",
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
        }).ConfigureAwait(true);
        if (file?.TryGetLocalPath() is { } path)
        {
            await SaveFrameAsync(path).ConfigureAwait(true);
            _message.Text = $"Saved {path}";
        }
    }

    private async Task SaveFrameAsync(string path)
    {
        var frame = await Viewport.CaptureNextFrameAsync().ConfigureAwait(true);
        using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(
            new PixelSize(frame.Width, frame.Height), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
        using (var buffer = bitmap.Lock())
        {
            for (var y = 0; y < frame.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(frame.Rgba, y * frame.Width * 4, buffer.Address + (y * buffer.RowBytes), frame.Width * 4);
            }
        }

        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private async Task RunCaptureScriptAsync(string capturePath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(capturePath)) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(capturePath);
        Directory.CreateDirectory(folder);
        var report = new System.Text.StringBuilder();

        // 1. Benchmark: 50k-triangle sphere, 2048² before + after sets (12 textures' worth of mips), continuous rendering with glFinish.
        _textureSize = 2048;
        _sizePicker.SelectedIndex = 2;
        _meshPicker.SelectedIndex = 1;
        await LoadSyntheticAsync().ConfigureAwait(true);
        var uploadClock = System.Diagnostics.Stopwatch.StartNew();
        await Viewport.CaptureNextFrameAsync().ConfigureAwait(true);
        report.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"First frame after 2048² upload (2 sets: diffuse sRGB + normal, mipmapped): {uploadClock.ElapsedMilliseconds} ms");
        Viewport.LightRig = Viewport.LightRig with { AutoOrbitDegreesPerSecond = 30 };
        Viewport.ContinuousRendering = true;
        await Task.Delay(TimeSpan.FromSeconds(6)).ConfigureAwait(true);
        report.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Benchmark (50k-triangle sphere, 2048² textures, auto-orbit, glFinish per frame): {_lastStats}");
        Viewport.ContinuousRendering = false;
        Viewport.LightRig = Viewport.LightRig with { AutoOrbitDegreesPerSecond = 0 };

        // 2. Rotate (the same calls a left drag makes) and save frames.
        Viewport.ResetCamera();
        Viewport.Camera.Orbit(-120, 30);
        await SaveFrameAsync(Path.Combine(folder, $"{stem}-sphere.png")).ConfigureAwait(true);

        _meshPicker.SelectedIndex = 3;
        _textureSize = 1024;
        await LoadSyntheticAsync().ConfigureAwait(true);
        Viewport.Camera.Orbit(40, 60);
        Viewport.LightRig = LightRig.Presets.First(p => p.Name == "Torchlit dungeon").Rig;
        await SaveFrameAsync(Path.Combine(folder, $"{stem}-plane-torch.png")).ConfigureAwait(true);

        _meshPicker.SelectedIndex = 2;
        await LoadSyntheticAsync().ConfigureAwait(true);
        Viewport.LightRig = LightRig.Default;
        Viewport.Camera.Orbit(-70, 25);
        Viewport.DebugView = MeshDebugView.Normals;
        await SaveFrameAsync(Path.Combine(folder, $"{stem}-cube-normals.png")).ConfigureAwait(true);
        Viewport.DebugView = MeshDebugView.Lit;
        await SaveFrameAsync(Path.Combine(folder, $"{stem}-cube.png")).ConfigureAwait(true);

        report.Insert(0, $"Renderer: {Viewport.RendererInfo}{Environment.NewLine}Render scaling: {RenderScaling}{Environment.NewLine}");
        await File.WriteAllTextAsync(Path.Combine(folder, $"{stem}-report.txt"), report.ToString()).ConfigureAwait(true);
        Close();
    }

    private async Task LoadNifAsync()
    {
        var reader = _services.GetService<INifReader>();
        if (reader is null)
        {
            _message.Text = "NIF reader not available yet.";
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a Skyrim SE mesh",
            FileTypeFilter = [new FilePickerFileType("NIF mesh") { Patterns = ["*.nif"] }],
        }).ConfigureAwait(true);
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
            var mesh = reader.Read(Path.GetFileName(path), bytes);
            Viewport.Mesh = mesh;
            Viewport.ResetCamera();
            _message.Text = mesh.Warnings.Count == 0 ? $"Loaded {path}" : $"Loaded {path} with warnings: {string.Join("; ", mesh.Warnings)}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _message.Text = $"Could not load {path}: {ex.Message}";
        }
    }

    private async Task LoadDdsAsync(bool after)
    {
        var texconv = _services.GetService<IForgeSettingsService>()?.FindTexconv(out var problem);
        if (texconv is null)
        {
            _message.Text = "texconv not found: set it in Settings (Models & GPU) or run tools\\fetch-tools.ps1.";
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = after ? "Open the after textures" : "Open the before textures",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("DDS texture") { Patterns = ["*.dds"] }],
        }).ConfigureAwait(true);
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0)
        {
            return;
        }

        var codec = new Texconv(new TexconvOptions { ExecutablePath = texconv });
        var work = Path.Combine(Path.GetTempPath(), "AetheriumForge", "dev-3d");
        Directory.CreateDirectory(work);
        TextureImage? diffuse = null, normal = null, glow = null;
        try
        {
            foreach (var path in paths)
            {
                _message.Text = $"Decoding {Path.GetFileName(path)}…";
                var image = await codec.DecodeAsync(path, work).ConfigureAwait(true);
                var texture = new TextureImage(image.Width, image.Height, image.Pixels);
                var name = Path.GetFileNameWithoutExtension(path);
                if (name.EndsWith("_n", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_msn", StringComparison.OrdinalIgnoreCase))
                {
                    normal = texture;
                }
                else if (name.EndsWith("_g", StringComparison.OrdinalIgnoreCase))
                {
                    glow = texture;
                }
                else
                {
                    diffuse = texture;
                }
            }
        }
        catch (Exception ex) when (ex is TexconvException or IOException or InvalidDataException)
        {
            _message.Text = $"Decode failed: {ex.Message}";
            return;
        }

        var current = (after ? Viewport.AfterTextures : Viewport.BeforeTextures) ?? PreviewTextureSet.Neutral;
        var set = new PreviewTextureSet(diffuse ?? current.Diffuse, normal ?? current.Normal, glow ?? current.Glow);
        if (after)
        {
            Viewport.AfterTextures = set;
        }
        else
        {
            Viewport.BeforeTextures = set;
        }

        _message.Text = $"Loaded {paths.Count} texture(s) into the {(after ? "after" : "before")} set ({set.Diffuse.Width}×{set.Diffuse.Height} diffuse).";
    }

    private void AddSlider(StackPanel panel, string label, double min, double max, Func<LightRig, float> get, Func<LightRig, float, LightRig> set)
    {
        var value = new TextBlock { Width = 56, TextAlignment = TextAlignment.Right };
        var slider = new Slider { Minimum = min, Maximum = max, Value = get(Viewport.LightRig) };
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty)
            {
                value.Text = slider.Value.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
                if (!_refreshing)
                {
                    Viewport.LightRig = set(Viewport.LightRig, (float)slider.Value);
                }
            }
        };
        value.Text = slider.Value.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        _refreshers.Add(() => slider.Value = get(Viewport.LightRig));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*,Auto") };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(value, 2);
        value.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(text);
        grid.Children.Add(slider);
        grid.Children.Add(value);
        panel.Children.Add(grid);
    }

    private void AddColorSliders(StackPanel panel, string label, Func<LightRig, Vector3> get, Func<LightRig, Vector3, LightRig> set)
    {
        AddSlider(panel, $"{label} R", 0, 1, r => get(r).X, (r, v) => set(r, get(r) with { X = v }));
        AddSlider(panel, $"{label} G", 0, 1, r => get(r).Y, (r, v) => set(r, get(r) with { Y = v }));
        AddSlider(panel, $"{label} B", 0, 1, r => get(r).Z, (r, v) => set(r, get(r) with { Z = v }));
    }

    private void RefreshSliders()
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
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 15, Margin = new Thickness(0, 8, 0, 0) };

    private static TextBlock SubHeader(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Opacity = 0.8, Margin = new Thickness(0, 6, 0, 0) };

    private static StackPanel Labeled(string label, Control control) => new() { Spacing = 2, Children = { new TextBlock { Text = label, Opacity = 0.8 }, control } };

    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += async (_, _) =>
        {
            try
            {
                await action().ConfigureAwait(true);
            }
            catch (InvalidOperationException ex)
            {
                _message.Text = ex.Message;
            }
        };
        return button;
    }

    private static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var check = new CheckBox { Content = text, IsChecked = value };
        check.IsCheckedChanged += (_, _) => changed(check.IsChecked == true);
        return check;
    }
}
