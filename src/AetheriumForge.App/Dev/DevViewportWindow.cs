using System.Globalization;
using System.Text;
using AetheriumForge.App.Pages.Compare;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Controls;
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
/// Developer window for the M9 3D preview, opened with <c>--dev-3d</c>: real meshes from a project's load order (texture search → meshes
/// that use it → before = the game's winning textures, after = the project's upscaled output), synthetic test meshes, the
/// <see cref="LightingPanel"/>, convention toggles for debugging and the GL renderer string and frame rate. Built in code because it is
/// a test harness, not product UI.
/// </summary>
internal sealed class DevViewportWindow : Window
{
    /// <summary>The command-line flag that opens this window instead of the main window.</summary>
    public const string Flag = "--dev-3d";

    private static readonly string[] DefaultCaptureMeshes =
    [
        @"meshes\clutter\barrel01.nif",
        @"meshes\architecture\whiterun\wrclutter\wrcoffin01.nif",
        @"meshes\_byoh\architecture\byohhouse\coffin\byohcoffin01.nif",
    ];

    private readonly IServiceProvider _services;
    private readonly DevViewportOptions _options;
    private readonly MeshPreviewPanel _preview = new();
    private readonly LightingPanel _lighting = new();
    private readonly TextBlock _renderer = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
    private readonly TextBlock _stats = new();
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
    private readonly TextBlock _afterNote = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(10),
        Padding = new Thickness(8, 4),
        Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x20, 0x20, 0x24)),
        Foreground = Brushes.Orange,
        IsVisible = false,
        IsHitTestVisible = false,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 420,
    };

    private readonly TextBox _projectBox = new() { PlaceholderText = "Project folder" };
    private readonly TextBlock _indexStatus = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly TextBox _searchBox = new() { PlaceholderText = @"textures\...\x.dds or meshes\...\x.nif" };
    private readonly ListBox _usages = new() { MaxHeight = 260 };
    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly ComboBox _meshPicker = new();
    private readonly ComboBox _sizePicker = new();
    private DevMeshSource? _source;
    private int _textureSize = 1024;
    private MeshViewportStats? _lastStats;

    /// <summary>
    /// Initializes a new instance of the <see cref="DevViewportWindow"/> class.
    /// </summary>
    /// <param name="services">App services (settings, texconv, NIF reader, light preset store).</param>
    /// <param name="options">Command-line options; with a capture path the window runs the capture script and closes.</param>
    public DevViewportWindow(IServiceProvider services, DevViewportOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        _services = services;
        _options = options;
        Title = "Aetherium Forge – 3D preview (dev)";
        Width = 1500;
        Height = 950;

        var viewport = _preview.Viewport;
        viewport.RendererInfoChanged += (_, _) => _renderer.Text = viewport.RendererInfo;
        viewport.StatsUpdated += (_, s) => _lastStats = s;
        viewport.StatsUpdated += (_, s) => _stats.Text = $"{s.FramesPerSecond:0.0} fps · {s.AverageFrameMilliseconds:0.00} ms/frame · {s.TriangleCount:N0} triangles";
        _lighting.AttachTo(viewport);

        var status = new StackPanel { Margin = new Thickness(8, 4), Spacing = 2, Children = { _stats, _message, _renderer } };
        var root = new DockPanel();
        DockPanel.SetDock(status, Dock.Bottom);
        var left = new ScrollViewer { Width = 360, Content = BuildSourcePanel() };
        DockPanel.SetDock(left, Dock.Left);
        var right = new Border { Width = 340, Child = _lighting };
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(status);
        root.Children.Add(left);
        root.Children.Add(right);
        root.Children.Add(new Panel { Children = { _preview, _afterNote } });
        Content = root;

        Opened += async (_, _) => await OnOpenedAsync().ConfigureAwait(true);
        Closing += async (_, _) => await _lighting.FlushAsync().ConfigureAwait(true);
        Closed += (_, _) => _source?.Dispose();
    }

    private MeshViewport Viewport => _preview.Viewport;

    private async Task OnOpenedAsync()
    {
        _projectBox.Text = _options.ProjectFolder ?? await LastProjectAsync().ConfigureAwait(true);
        if (_options.CapturePath is { } capture)
        {
            await RunCaptureScriptAsync(capture).ConfigureAwait(true);
            return;
        }

        if (_services.GetService<ILightRigStore>() is { } store)
        {
            await _lighting.InitializeAsync(store).ConfigureAwait(true);
        }

        await LoadSyntheticAsync().ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(_projectBox.Text))
        {
            await OpenProjectAsync().ConfigureAwait(true);
        }
    }

    private async Task<string?> LastProjectAsync()
    {
        try
        {
            return _services.GetService<IAppSettingsDatabase>() is { } settings ? await settings.GetAsync(AppSettingKeys.LastProject).ConfigureAwait(true) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Data.Common.DbException)
        {
            _message.Text = $"Could not read the last project: {ex.Message}";
            return null;
        }
    }

    private StackPanel BuildSourcePanel()
    {
        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 6 };

        panel.Children.Add(Header("Project (real meshes)"));
        panel.Children.Add(_projectBox);
        var projectRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        projectRow.Children.Add(Button("Open", OpenProjectAsync));
        projectRow.Children.Add(Button("Build / update mesh index", BuildIndexAsync));
        panel.Children.Add(projectRow);
        panel.Children.Add(_indexStatus);

        panel.Children.Add(Header("Find meshes"));
        panel.Children.Add(_searchBox);
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                await FindAsync().ConfigureAwait(true);
            }
        };
        panel.Children.Add(Button("Find (texture → meshes, or load a mesh path)", FindAsync));
        _usages.SelectionChanged += async (_, _) =>
        {
            if (_usages.SelectedItem is UsageItem item)
            {
                await LoadProjectMeshAsync(item.Usage.MeshPath).ConfigureAwait(true);
            }
        };
        panel.Children.Add(_usages);
        panel.Children.Add(_info);

        panel.Children.Add(Header("Synthetic and loose files"));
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
        panel.Children.Add(Button("Load NIF file…", LoadNifFileAsync));

        panel.Children.Add(Header("Camera"));
        var cameraRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        cameraRow.Children.Add(Button("Frame (F)", () =>
        {
            Viewport.FrameMesh();
            return Task.CompletedTask;
        }));
        cameraRow.Children.Add(Button("Reset (R)", () =>
        {
            Viewport.ResetCamera();
            return Task.CompletedTask;
        }));
        cameraRow.Children.Add(Button("Screenshot…", SaveScreenshotAsync));
        panel.Children.Add(cameraRow);

        panel.Children.Add(Header("Conventions (debug)"));
        panel.Children.Add(Check("Normal map green up (Y+); Skyrim is Y-", Viewport.NormalGreenUp, v => Viewport.NormalGreenUp = v));
        panel.Children.Add(Check("NIF tangent arrays swapped (Skyrim)", Viewport.NifTangentsSwapped, v => Viewport.NifTangentsSwapped = v));
        panel.Children.Add(Check("_msn channel order X=R Y=B Z=G (Skyrim)", Viewport.ModelSpaceSkyrimOrder, v => Viewport.ModelSpaceSkyrimOrder = v));
        panel.Children.Add(Check("Cull back faces (CCW front)", Viewport.CullBackFaces, v => Viewport.CullBackFaces = v));
        panel.Children.Add(Check("Light-direction indicator", true, v => _preview.Indicator.IsVisible = v));
        panel.Children.Add(Check("Continuous rendering (measure frame time)", Viewport.ContinuousRendering, v => Viewport.ContinuousRendering = v));
        var debug = new ComboBox { ItemsSource = Enum.GetValues<MeshDebugView>(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        debug.SelectionChanged += (_, _) => Viewport.DebugView = debug.SelectedItem is MeshDebugView view ? view : MeshDebugView.Lit;
        panel.Children.Add(Labeled("Debug view", debug));

        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Text = "Left drag: orbit · Middle or Shift+left drag: pan · Wheel: zoom · Alt+left drag: key light · Double-click or F: frame · R: reset · Drag the white line to move the split (left = before, right = after).",
        });

        return panel;
    }

    private async Task OpenProjectAsync()
    {
        var folder = _projectBox.Text?.Trim();
        if (string.IsNullOrEmpty(folder))
        {
            _message.Text = "Enter a project folder.";
            return;
        }

        _source?.Dispose();
        _source = null;
        _indexStatus.Text = "Opening…";
        try
        {
            _source = await DevMeshSource.OpenAsync(folder).ConfigureAwait(true);
            await UpdateIndexStatusAsync().ConfigureAwait(true);
            _ = _source.GetLocatorAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            _indexStatus.Text = $"Could not open the project: {ex.Message}";
        }
    }

    private async Task UpdateIndexStatusAsync()
    {
        if (_source is null)
        {
            return;
        }

        var (meshes, vanilla) = await _source.CountMeshesAsync().ConfigureAwait(true);
        _indexStatus.Text = meshes == 0
            ? $"No mesh index yet. Build it (reads every mesh in the load order: seconds with a warm disk cache, minutes cold).\nIndex copy: {_source.ShadowDatabase}"
            : $"{meshes:N0} meshes indexed ({vanilla:N0} vanilla). The project's forge.db is only read; the index is in {_source.ShadowDatabase}.";
    }

    private async Task BuildIndexAsync()
    {
        if (_source is null)
        {
            await OpenProjectAsync().ConfigureAwait(true);
        }

        if (_source is not { } source)
        {
            return;
        }

        var progress = new Progress<MeshIndexProgress>(p => _indexStatus.Text = $"{p.Phase}: {p.Done:N0} / {p.Total:N0}");
        try
        {
            var result = await source.Index.BuildAsync(source.Profile, progress).ConfigureAwait(true);
            _message.Text = $"Mesh index: {result.Meshes:N0} meshes, {result.Parsed:N0} read, {result.Failed:N0} unreadable, {result.Elapsed.TotalSeconds:0.0} s.";
            await UpdateIndexStatusAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            _indexStatus.Text = $"Index build failed: {ex.Message}";
        }
    }

    private async Task FindAsync()
    {
        var query = _searchBox.Text?.Trim();
        if (string.IsNullOrEmpty(query))
        {
            return;
        }

        if (_source is null)
        {
            await OpenProjectAsync().ConfigureAwait(true);
        }

        if (_source is not { } source)
        {
            return;
        }

        if (query.EndsWith(MeshPaths.NifExtension, StringComparison.OrdinalIgnoreCase))
        {
            await LoadProjectMeshAsync(query).ConfigureAwait(true);
            return;
        }

        var usages = await source.Index.FindMeshesAsync(query, CancellationToken.None).ConfigureAwait(true);
        _usages.ItemsSource = usages.Select(u => new UsageItem(u)).ToList();
        _message.Text = usages.Count == 0 ? $"No indexed mesh uses {MeshPaths.CanonicalTexture(query)}." : $"{usages.Count} mesh(es) use {MeshPaths.CanonicalTexture(query)} (vanilla first).";
    }

    private async Task<bool> LoadProjectMeshAsync(string meshPath)
    {
        if (_source is not { } source)
        {
            return false;
        }

        var canonical = MeshPaths.CanonicalMesh(meshPath);
        _message.Text = $"Loading {canonical}…";
        var bytes = await source.Index.LoadMeshAsync(canonical, CancellationToken.None).ConfigureAwait(true);
        if (bytes is null)
        {
            _message.Text = $"{canonical} is not in the mesh index (build the index, or check the path).";
            return false;
        }

        return await ShowMeshAsync(canonical, bytes).ConfigureAwait(true);
    }

    private async Task<bool> ShowMeshAsync(string meshPath, byte[] bytes)
    {
        PreviewMesh mesh;
        try
        {
            mesh = (_services.GetService<INifReader>() ?? new NifReader()).Read(meshPath, bytes);
        }
        catch (InvalidDataException ex)
        {
            _message.Text = $"Cannot draw {meshPath}: {ex.Message} Try another mesh from the list.";
            return false;
        }

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"{meshPath}: {mesh.Parts.Count} part(s), {mesh.Parts.Sum(p => p.Indices.Count / 3):N0} triangles");
        foreach (var warning in mesh.Warnings)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"⚠ {warning}");
        }

        IReadOnlyList<PartTextureSets?>? sets = null;
        if (_source is { } source && FindCodec() is { } codec)
        {
            _message.Text = $"Decoding the textures of {meshPath}…";
            try
            {
                var loaded = await source.LoadTexturesAsync(mesh, codec).ConfigureAwait(true);
                sets = MeshTextureSets.Build(loaded);
                DescribeTextures(loaded, report);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or TexconvException)
            {
                report.AppendLine(CultureInfo.InvariantCulture, $"Texture loading failed: {ex.Message}");
            }
        }
        else
        {
            report.AppendLine("No project or texconv: neutral textures.");
            _afterNote.IsVisible = false;
        }

        AppendProbe(mesh, report);
        Viewport.PartTextures = sets;
        Viewport.Mesh = mesh;
        Viewport.ResetCamera();
        _info.Text = report.ToString();
        _message.Text = $"Loaded {meshPath}.";
        return true;
    }

    private void DescribeTextures(IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>> loaded, StringBuilder report)
    {
        var plans = loaded.SelectMany(p => p.Values).GroupBy(t => (t.Plan.Slot, t.Plan.TexturePath)).Select(g => g.First()).ToList();
        foreach (var texture in plans)
        {
            var origin = texture.Plan.Before is { } before ? (before.IsLoose ? "loose" : before.Origin) + (before.IsVanilla ? " (vanilla)" : string.Empty) : "missing";
            var after = texture.Plan.After switch
            {
                AfterTextureSource.Upscaled => "after = upscaled output",
                AfterTextureSource.SameAsBefore => "after = before (no upscaled version yet)",
                _ => "missing in the load order",
            };
            report.AppendLine(CultureInfo.InvariantCulture, $"{texture.Plan.Slot}: {texture.Plan.TexturePath} [{origin}] → {after}{(texture.Error is { } e ? $" ⚠ {e}" : string.Empty)}");
        }

        var notUpscaled = plans.Count(p => p.Plan.After == AfterTextureSource.SameAsBefore);
        var upscaled = plans.Count(p => p.Plan.After == AfterTextureSource.Upscaled);
        _afterNote.Text = upscaled == 0
            ? "No upscaled version yet: the after half shows the current textures."
            : notUpscaled == 0 ? $"After: {upscaled} upscaled texture(s)." : $"After: {upscaled} upscaled; {notUpscaled} with no upscaled version yet (shown unchanged).";
        _afterNote.IsVisible = true;
    }

    private static void AppendProbe(PreviewMesh mesh, StringBuilder report)
    {
        foreach (var part in mesh.Parts.Take(6))
        {
            var ccw = MeshConventionProbe.CounterClockwiseShare(part);
            var tangents = MeshConventionProbe.MeasureTangents(part);
            report.Append(CultureInfo.InvariantCulture, $"· {part.Name}: CCW {ccw:P0}");
            if (tangents is not null)
            {
                report.Append(CultureInfo.InvariantCulture, $", stored tangent·dP/dV {tangents.TangentVsV:0.00}, stored bitangent·dP/dU {tangents.BitangentVsU:0.00}");
            }

            report.AppendLine(part.Material.ModelSpaceNormals ? " (_msn)" : string.Empty);
        }
    }

    private Texconv? FindCodec()
    {
        var path = _services.GetService<IForgeSettingsService>()?.FindTexconv(out _);
        path ??= File.Exists(ProjectPreviewBackend.TexconvPath) ? ProjectPreviewBackend.TexconvPath : null;
        if (path is null)
        {
            _message.Text = "texconv not found: set it in Settings (Models & GPU) or run tools\\fetch-tools.ps1.";
            return null;
        }

        return new Texconv(new TexconvOptions { ExecutablePath = path });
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

        Viewport.PartTextures = null;
        Viewport.BeforeTextures = sets.Before;
        Viewport.AfterTextures = sets.After;
        Viewport.Mesh = mesh;
        Viewport.ResetCamera();
        _afterNote.IsVisible = false;
        _message.Text = string.Empty;
    }

    private async Task LoadNifFileAsync()
    {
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
            await ShowMeshAsync(Path.GetFileName(path), bytes).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _message.Text = $"Could not load {path}: {ex.Message}";
        }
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

    /// <summary>
    /// The scripted capture (<c>--capture</c>): opens the project, makes sure the mesh index exists, then saves frames of real meshes
    /// under several presets, with the torch, and with the normal-map conventions flipped for comparison, plus a report; then closes.
    /// Nothing is saved to app.db (the light store is not attached).
    /// </summary>
    private async Task RunCaptureScriptAsync(string capturePath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(capturePath)) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(capturePath);
        Directory.CreateDirectory(folder);
        var report = new StringBuilder();
        try
        {
            await OpenProjectAsync().ConfigureAwait(true);
            if (_source is null)
            {
                report.AppendLine(CultureInfo.InvariantCulture, $"No project: {_indexStatus.Text}");
                return;
            }

            if ((await _source.CountMeshesAsync().ConfigureAwait(true)).Meshes == 0)
            {
                await BuildIndexAsync().ConfigureAwait(true);
            }

            report.AppendLine(_indexStatus.Text);
            var meshes = _options.MeshPaths.Count > 0 ? _options.MeshPaths : DefaultCaptureMeshes;
            for (var m = 0; m < meshes.Count; m++)
            {
                if (!await LoadProjectMeshAsync(meshes[m]).ConfigureAwait(true))
                {
                    report.AppendLine(CultureInfo.InvariantCulture, $"SKIPPED {meshes[m]}: {_message.Text}");
                    continue;
                }

                report.AppendLine().AppendLine(_info.Text).AppendLine(CultureInfo.InvariantCulture, $"Overlay note: {(_afterNote.IsVisible ? _afterNote.Text : "(none)")}");
                var name = Path.GetFileNameWithoutExtension(meshes[m]);
                Viewport.Camera.Orbit(-40, 10);
                var presets = m == 0 ? new[] { "Exterior noon", "Dusk", "Dungeon torch", "Candle-lit interior" } : new[] { "Exterior noon", "Dungeon torch" };
                foreach (var preset in presets)
                {
                    _lighting.ApplyPreset(preset);
                    await SaveFrameAsync(Path.Combine(folder, $"{stem}-{name}-{Slug(preset)}.png")).ConfigureAwait(true);
                }

                if (m == 0)
                {
                    _lighting.ApplyPreset("Night (moon)");
                    _lighting.LightRig = _lighting.LightRig with { Background = PreviewBackground.SkyGradient, Torch = _lighting.LightRig.Torch with { Enabled = true, Intensity = 3f } };
                    await SaveFrameAsync(Path.Combine(folder, $"{stem}-{name}-night-torch-sky.png")).ConfigureAwait(true);
                    _lighting.LightRig = _lighting.LightRig with { Background = PreviewBackground.NeutralGrey };
                    SaveWindow(Path.Combine(folder, $"{stem}-window.png"));
                }

                if (m == 1)
                {
                    // Convention check under grazing torch light: the default (green down, swapped tangents) against each flip.
                    _lighting.ApplyPreset("Dungeon torch");
                    _lighting.LightRig = _lighting.LightRig with { Torch = _lighting.LightRig.Torch with { Height = 0.15f, Distance = 1.1f } };
                    Viewport.SplitPosition = 1;
                    await SaveFrameAsync(Path.Combine(folder, $"{stem}-{name}-convention-default.png")).ConfigureAwait(true);
                    Viewport.NormalGreenUp = true;
                    await SaveFrameAsync(Path.Combine(folder, $"{stem}-{name}-convention-green-up.png")).ConfigureAwait(true);
                    Viewport.NormalGreenUp = false;
                    Viewport.NifTangentsSwapped = false;
                    await SaveFrameAsync(Path.Combine(folder, $"{stem}-{name}-convention-unswapped.png")).ConfigureAwait(true);
                    Viewport.NifTangentsSwapped = true;
                    Viewport.SplitPosition = 0.5;
                }
            }
        }
        finally
        {
            report.Insert(0, $"Renderer: {Viewport.RendererInfo}{Environment.NewLine}Render scaling: {RenderScaling}{Environment.NewLine}Last stats: {_lastStats}{Environment.NewLine}");
            await File.WriteAllTextAsync(Path.Combine(folder, $"{stem}-report.txt"), report.ToString()).ConfigureAwait(true);
            Close();
        }
    }

    /// <summary>Saves the window's Avalonia layer (panels and overlays; the GL surface is not part of it) for checking the layout.</summary>
    private void SaveWindow(string path)
    {
        var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
        bitmap.Render(this);
        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static string Slug(string text) => string.Concat(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');

    private static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 15, Margin = new Thickness(0, 8, 0, 0) };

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
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException)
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

    private sealed record UsageItem(MeshUsage Usage)
    {
        public override string ToString() => $"{(Usage.IsVanilla ? "★ " : string.Empty)}{Usage.MeshPath}  [{Usage.Slot}, {Usage.Origin}]";
    }
}
