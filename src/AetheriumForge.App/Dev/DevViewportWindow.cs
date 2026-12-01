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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.App.Dev;

/// <summary>
/// Developer window for the M9 3D preview, opened with <c>--dev-3d</c>: real meshes from a project's load order (texture search → meshes
/// that use it → before = the game's winning textures, after = the project's upscaled output), synthetic test meshes, the
/// <see cref="LightingPanel"/>, convention toggles for debugging and the GL renderer string and frame rate. Built in code because it is
/// a test harness, not product UI.
/// </summary>
internal sealed partial class DevViewportWindow : Window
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

    private readonly TextBox _projectBox = new() { PlaceholderText = "Project folder (contains forge.db)" };
    private readonly TextBlock _indexStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _searchBox = new() { PlaceholderText = @"textures\...\x.dds or meshes\...\x.nif" };
    private readonly TextBlock _findStatus = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, Height = 4, MinHeight = 4, IsVisible = false };
    private readonly ILogger _logger;
    private int _busyCount;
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
        _logger = services.GetService<ILogger<DevViewportWindow>>() ?? (ILogger)NullLogger.Instance;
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

        Opened += async (_, _) => await RunSafeAsync("Starting the window", _indexStatus, OnOpenedAsync).ConfigureAwait(true);
        Closing += async (_, _) => await RunSafeAsync("Saving the lighting", null, _lighting.FlushAsync).ConfigureAwait(true);
        Closed += (_, _) => _source?.Dispose();
    }

    private MeshViewport Viewport => _preview.Viewport;

    private async Task OnOpenedAsync()
    {
        _projectBox.Text = _options.ProjectFolder ?? await LastProjectAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(_projectBox.Text))
        {
            Report(_indexStatus, "No last project found in the app settings. Pick the project folder with Browse…, then Open.", error: true);
        }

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
            return await DevLastProject.ResolveAsync(_services.GetService<IAppSettingsStore>(), _services.GetService<IAppSettingsDatabase>()).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            LogActionFailed(_logger, ex, "Reading the last project");
            Report(_indexStatus, $"Could not read the last project: {ex.Message}", error: true);
            return null;
        }
    }

    private StackPanel BuildSourcePanel()
    {
        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 6 };
        panel.Children.Add(_busy);

        panel.Children.Add(Header("Project (real meshes)"));
        panel.Children.Add(_projectBox);
        var projectRow = new WrapPanel { Orientation = Orientation.Horizontal };
        projectRow.Children.Add(Button("Browse…", BrowseProjectAsync, _indexStatus));
        projectRow.Children.Add(Button("Open", OpenProjectAsync, _indexStatus));
        projectRow.Children.Add(Button("Build / update mesh index", BuildIndexAsync, _indexStatus));
        foreach (var child in projectRow.Children.OfType<Button>())
        {
            child.Margin = new Thickness(0, 0, 6, 6);
            child.HorizontalAlignment = HorizontalAlignment.Left;
        }

        panel.Children.Add(projectRow);
        panel.Children.Add(_indexStatus);

        panel.Children.Add(Header("Find meshes"));
        panel.Children.Add(_searchBox);
        var find = Button("Find (texture → meshes, or load a mesh path)", FindAsync, _findStatus);
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && find.IsEnabled)
            {
                await RunSafeAsync("Find", _findStatus, FindAsync, find).ConfigureAwait(true);
            }
        };
        panel.Children.Add(find);
        panel.Children.Add(_findStatus);
        _usages.SelectionChanged += async (_, _) =>
        {
            if (_usages.SelectedItem is UsageItem item)
            {
                await RunSafeAsync($"Loading {item.Usage.MeshPath}", _findStatus, () => LoadProjectMeshAsync(item.Usage.MeshPath), _usages).ConfigureAwait(true);
            }
        };
        panel.Children.Add(_usages);
        panel.Children.Add(_info);

        panel.Children.Add(Header("Synthetic and loose files"));
        _meshPicker.ItemsSource = new[] { "UV sphere", "UV sphere (50k triangles)", "Cube", "Bumpy plane" };
        _meshPicker.SelectedIndex = 0;
        _meshPicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _meshPicker.SelectionChanged += async (_, _) => await RunSafeAsync("Loading the synthetic mesh", null, LoadSyntheticAsync, _meshPicker).ConfigureAwait(true);
        panel.Children.Add(_meshPicker);
        _sizePicker.ItemsSource = new[] { "512²", "1024²", "2048²" };
        _sizePicker.SelectedIndex = 1;
        _sizePicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        _sizePicker.SelectionChanged += async (_, _) =>
        {
            _textureSize = 512 << _sizePicker.SelectedIndex;
            await RunSafeAsync("Generating textures", null, LoadSyntheticAsync, _sizePicker).ConfigureAwait(true);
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
        var folder = _projectBox.Text?.Trim().Trim('"');
        if (string.IsNullOrEmpty(folder))
        {
            Report(_indexStatus, "Enter or browse to a project folder first.", error: true);
            return;
        }

        _source?.Dispose();
        _source = null;
        Report(_indexStatus, $"Opening {folder}…");
        try
        {
            _source = await DevMeshSource.OpenAsync(folder).ConfigureAwait(true);
            await UpdateIndexStatusAsync().ConfigureAwait(true);
            _ = _source.GetLocatorAsync();
            if (_services.GetService<IAppSettingsDatabase>() is { } settings)
            {
                await DevLastProject.RememberAsync(settings, _source.Project.Root).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            LogActionFailed(_logger, ex, $"Opening {folder}");
            Report(_indexStatus, $"Could not open the project: {ex.Message}", error: true);
        }
    }

    private async Task UpdateIndexStatusAsync()
    {
        if (_source is null)
        {
            return;
        }

        var (meshes, vanilla) = await _source.CountMeshesAsync().ConfigureAwait(true);
        var shadow = new FileInfo(_source.ShadowDatabase);
        var copy = _source.ShadowState switch
        {
            ShadowState.Reused => "reused the existing index copy",
            ShadowState.Copied => "made a new copy of forge.db",
            ShadowState.Refreshed => "replaced an empty copy with the project's index",
            _ => "reused the existing copy (it has no index yet)",
        };
        var where = string.Create(CultureInfo.CurrentCulture, $"Index copy ({copy}): {shadow.FullName}, {shadow.Length / (1024 * 1024):N0} MiB, written {shadow.LastWriteTime:g}.");
        LogShadow(_logger, _source.Project.Root, shadow.FullName, _source.ShadowState, meshes);
        Report(_indexStatus, meshes == 0
            ? $"Opened. No mesh index yet: click Build (reads every mesh in the load order: seconds with a warm disk cache, minutes cold).\n{where}"
            : $"Opened. {meshes:N0} meshes indexed ({vanilla:N0} vanilla). The project's forge.db is only read.\n{where}", error: meshes == 0);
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

        var progress = new Progress<MeshIndexProgress>(p => Report(_indexStatus, $"Building the mesh index. {p.Phase}: {p.Done:N0} / {p.Total:N0}"));
        try
        {
            var result = await source.Index.BuildAsync(source.Profile, progress).ConfigureAwait(true);
            await UpdateIndexStatusAsync().ConfigureAwait(true);
            Report(_indexStatus, $"Mesh index built: {result.Meshes:N0} meshes, {result.Parsed:N0} read, {result.Failed:N0} unreadable, {result.Elapsed.TotalSeconds:0.0} s.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            LogActionFailed(_logger, ex, "Building the mesh index");
            Report(_indexStatus, $"Index build failed: {ex.Message}", error: true);
        }
    }

    private async Task FindAsync()
    {
        var query = _searchBox.Text?.Trim().Trim('"');
        if (string.IsNullOrEmpty(query))
        {
            Report(_findStatus, @"Type a texture path (textures\...\x.dds) or a mesh path (meshes\...\x.nif) first.", error: true);
            return;
        }

        if (_source is null)
        {
            await OpenProjectAsync().ConfigureAwait(true);
        }

        if (_source is not { } source)
        {
            Report(_findStatus, "No project is open: fix the project folder above, then Find again.", error: true);
            return;
        }

        if ((await source.CountMeshesAsync().ConfigureAwait(true)).Meshes == 0)
        {
            Report(_findStatus, "The mesh index is empty: click \"Build / update mesh index\" above first.", error: true);
            return;
        }

        if (query.EndsWith(MeshPaths.NifExtension, StringComparison.OrdinalIgnoreCase))
        {
            _usages.ItemsSource = null;
            await LoadProjectMeshAsync(query).ConfigureAwait(true);
            return;
        }

        var usages = await source.Index.FindMeshesAsync(query, CancellationToken.None).ConfigureAwait(true);
        _usages.ItemsSource = usages.Select(u => new UsageItem(u)).ToList();
        if (usages.Count == 0)
        {
            Report(_findStatus, $"No indexed mesh uses {MeshPaths.CanonicalTexture(query)}.", error: true);
            return;
        }

        Report(_findStatus, $"{usages.Count} mesh(es) use {MeshPaths.CanonicalTexture(query)} (vanilla first). Loading the first…");

        // One click shows a mesh: selecting the first result loads it (SelectionChanged).
        _usages.SelectedIndex = 0;
    }

    private async Task<bool> LoadProjectMeshAsync(string meshPath)
    {
        if (_source is not { } source)
        {
            return false;
        }

        var canonical = MeshPaths.CanonicalMesh(meshPath);
        Report(_findStatus, $"Loading {canonical}…");
        var bytes = await source.Index.LoadMeshAsync(canonical, CancellationToken.None).ConfigureAwait(true);
        if (bytes is null)
        {
            Report(_findStatus, $"{canonical} is not in the mesh index (build the index, or check the path).", error: true);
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
            Report(_findStatus, $"Cannot draw {meshPath}: {ex.Message} Try another mesh from the list.", error: true);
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
            Report(_findStatus, $"Decoding the textures of {meshPath}…");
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
        Report(_findStatus, $"Loaded {meshPath}.");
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
            Report(_findStatus, "texconv not found: set it in Settings (Models & GPU) or run tools\\fetch-tools.ps1. Showing neutral textures.", error: true);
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

            report.AppendLine(CultureInfo.InvariantCulture, $"Project folder: {_projectBox.Text} ({(_options.ProjectFolder is null ? "prefilled from the app settings" : "from --project")})");
            report.AppendLine(_indexStatus.Text);

            // The one-click path a user takes: type a texture, Find, and the first mesh loads by itself.
            Viewport.Mesh = null;
            _searchBox.Text = @"textures\clutter\barrel01.dds";
            await FindAsync().ConfigureAwait(true);
            for (var wait = 0; wait < 600 && Viewport.Mesh is null; wait++)
            {
                await Task.Delay(50).ConfigureAwait(true);
            }

            report.AppendLine(CultureInfo.InvariantCulture, $"Find textures\\clutter\\barrel01.dds: {(Viewport.Mesh is { } found ? $"loaded {found.SourcePath}" : "NOTHING LOADED")}; status: {_findStatus.Text}");
            if (Viewport.Mesh is not null)
            {
                await SaveFrameAsync(Path.Combine(folder, $"{stem}-find-barrel.png")).ConfigureAwait(true);
                SaveWindow(Path.Combine(folder, $"{stem}-find-window.png"));
            }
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

    private Button Button(string text, Func<Task> action, TextBlock? status = null)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += async (_, _) => await RunSafeAsync(text.TrimEnd('…'), status, action, button).ConfigureAwait(true);
        return button;
    }

    /// <summary>
    /// Runs a UI action: disables its control and shows the busy bar while it runs, and logs and shows any failure next to the control
    /// that caused it (and in the bottom bar). Nothing fails silently.
    /// </summary>
    private async Task RunSafeAsync(string what, TextBlock? status, Func<Task> action, Control? trigger = null)
    {
        var label = trigger is Button { Content: string text } ? text : null;
        if (trigger is not null)
        {
            trigger.IsEnabled = false;
        }

        if (trigger is Button button && label is not null)
        {
            button.Content = $"{label} ⏳";
        }

        _busyCount++;
        _busy.IsVisible = true;
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // The UI boundary: every failure is logged and shown, never swallowed.
            LogActionFailed(_logger, ex, what);
            Report(status, $"{what} failed: {ex.GetType().Name}: {ex.Message}", error: true);
        }
        finally
        {
            _busyCount--;
            _busy.IsVisible = _busyCount > 0;
            if (trigger is not null)
            {
                trigger.IsEnabled = true;
            }

            if (trigger is Button done && label is not null)
            {
                done.Content = label;
            }
        }
    }

    /// <summary>Shows a status line next to the control it belongs to and in the bottom bar.</summary>
    private void Report(TextBlock? near, string text, bool error = false)
    {
        _message.Text = text;
        if (near is null)
        {
            return;
        }

        near.Text = text;
        near.IsVisible = true;
        if (error)
        {
            near.Foreground = Brushes.OrangeRed;
        }
        else
        {
            near.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private async Task BrowseProjectAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Pick the Aetherium Forge project folder (it contains forge.db)" }).ConfigureAwait(true);
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        if (!DevLastProject.IsProjectFolder(path))
        {
            Report(_indexStatus, $"{path} has no forge.db; pick the project folder.", error: true);
            return;
        }

        _projectBox.Text = path;
        await OpenProjectAsync().ConfigureAwait(true);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Dev 3D window: {Action} failed")]
    private static partial void LogActionFailed(ILogger logger, Exception exception, string action);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dev 3D window: project {Project}, index copy {Shadow} ({State}), {Meshes} meshes indexed")]
    private static partial void LogShadow(ILogger logger, string project, string shadow, ShadowState state, long meshes);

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
