using System.Diagnostics;
using System.Numerics;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Cameras;
using AetheriumForge.Rendering.Geometry;
using AetheriumForge.Rendering.Gl;
using AetheriumForge.Rendering.Lighting;
using AetheriumForge.Rendering.Textures;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Rendering;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using static AetheriumForge.Rendering.Gl.GlConstants;

namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// A 3D mesh viewport on Avalonia's <see cref="OpenGlControlBase"/> (OpenGL ES 3.0 through ANGLE / Direct3D 11 on Windows). Draws a
/// <see cref="PreviewMesh"/> with two texture sets split at <see cref="SplitPosition"/>: geometry, camera and lights are identical on
/// both sides; only the textures differ (one <see cref="SceneLighting"/> per frame, one draw pass, the half chosen per pixel). Renders
/// only on change (or continuously while auto-orbit or <see cref="ContinuousRendering"/> is on).
/// </summary>
/// <remarks>
/// Input: left drag orbits (or turns the object, <see cref="DragRotatesObject"/>), middle drag or Shift+left drag pans, the wheel zooms,
/// Alt+left drag moves the key light, double-click frames the mesh, F frames and R resets the camera. The whole control is hit-testable
/// (<see cref="ICustomHitTest"/>): the GL surface draws nothing Avalonia's hit tester can see, so without it the pointer would go to
/// whatever lies behind the viewport.
/// </remarks>
public sealed class MeshViewport : OpenGlControlBase, ICustomHitTest
{
    /// <summary>Defines the <see cref="Mesh"/> property.</summary>
    public static readonly StyledProperty<PreviewMesh?> MeshProperty = AvaloniaProperty.Register<MeshViewport, PreviewMesh?>(nameof(Mesh));

    /// <summary>Defines the <see cref="BeforeTextures"/> property.</summary>
    public static readonly StyledProperty<PreviewTextureSet?> BeforeTexturesProperty = AvaloniaProperty.Register<MeshViewport, PreviewTextureSet?>(nameof(BeforeTextures));

    /// <summary>Defines the <see cref="AfterTextures"/> property.</summary>
    public static readonly StyledProperty<PreviewTextureSet?> AfterTexturesProperty = AvaloniaProperty.Register<MeshViewport, PreviewTextureSet?>(nameof(AfterTextures));

    /// <summary>Defines the <see cref="PartTextures"/> property.</summary>
    public static readonly StyledProperty<IReadOnlyList<PartTextureSets?>?> PartTexturesProperty =
        AvaloniaProperty.Register<MeshViewport, IReadOnlyList<PartTextureSets?>?>(nameof(PartTextures));

    /// <summary>Defines the <see cref="LightRig"/> property.</summary>
    public static readonly StyledProperty<LightRig> LightRigProperty =
        AvaloniaProperty.Register<MeshViewport, LightRig>(nameof(LightRig), Lighting.LightRig.Default, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Defines the <see cref="SplitPosition"/> property.</summary>
    public static readonly StyledProperty<double> SplitPositionProperty =
        AvaloniaProperty.Register<MeshViewport, double>(nameof(SplitPosition), 0.5, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay, coerce: (_, v) => Math.Clamp(v, 0, 1));

    /// <summary>Defines the <see cref="NormalGreenUp"/> property.</summary>
    public static readonly StyledProperty<bool> NormalGreenUpProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(NormalGreenUp), false);

    /// <summary>Defines the <see cref="NifTangentsSwapped"/> property.</summary>
    public static readonly StyledProperty<bool> NifTangentsSwappedProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(NifTangentsSwapped), true);

    /// <summary>Defines the <see cref="ModelSpaceSkyrimOrder"/> property.</summary>
    public static readonly StyledProperty<bool> ModelSpaceSkyrimOrderProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(ModelSpaceSkyrimOrder), true);

    /// <summary>Defines the <see cref="CullBackFaces"/> property.</summary>
    public static readonly StyledProperty<bool> CullBackFacesProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(CullBackFaces), true);

    /// <summary>Defines the <see cref="DebugView"/> property.</summary>
    public static readonly StyledProperty<MeshDebugView> DebugViewProperty = AvaloniaProperty.Register<MeshViewport, MeshDebugView>(nameof(DebugView));

    /// <summary>Defines the <see cref="ContinuousRendering"/> property.</summary>
    public static readonly StyledProperty<bool> ContinuousRenderingProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(ContinuousRendering));

    /// <summary>Defines the <see cref="DragRotatesObject"/> property.</summary>
    public static readonly StyledProperty<bool> DragRotatesObjectProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(DragRotatesObject));

    private static readonly TimeSpan StatsInterval = TimeSpan.FromMilliseconds(500);

    private static readonly string[] UniformNames =
    [
        "uViewProjection", "uDiffuseBefore", "uNormalBefore", "uGlowBefore", "uDiffuseAfter", "uNormalAfter", "uGlowAfter", "uSplitX",
        "uCameraPosition", "uKeyDirection", "uKeyRadiance", "uSkyColor", "uGroundColor", "uTorchPosition", "uTorchRadiance", "uTorchRadius",
        "uExposure", "uSpecularColor", "uSpecularStrength", "uGlossiness", "uEmissive", "uHasGlow", "uAlpha", "uAlphaTest",
        "uModelSpaceNormals", "uMsnSkyrimOrder", "uGreenUp", "uNormalStrength", "uDebugView", "uModel",
    ];

    private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);
    private readonly List<GpuPart> _parts = [];
    private readonly int[] _beforeTextures = new int[3];
    private readonly int[] _afterTextures = new int[3];
    private readonly List<(int[] Before, int[] After)?> _partTextures = [];
    private readonly Dictionary<(TextureImage Image, bool Srgb), int> _textureCache = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private GlExtras? _extras;
    private int _program;
    private int _backgroundProgram;
    private int _backgroundVertexArray;
    private int _backgroundBottom = -1;
    private int _backgroundTop = -1;
    private int _blackTexture;
    private float _maxAnisotropy;
    private bool _meshDirty = true;
    private bool _texturesDirty = true;
    private bool _framePending;
    private TimeSpan _lastFrame;
    private TimeSpan _statsWindowStart;
    private int _statsFrames;
    private double _statsRenderMilliseconds;
    private int _triangleCount;
    private MeshViewState? _lastViewState;

    private TaskCompletionSource<TextureImage>? _capture;
    private Point _lastPointer;
    private DragMode _drag;
    private Quaternion _modelRotation = Quaternion.Identity;

    /// <summary>
    /// Initializes a new instance of the <see cref="MeshViewport"/> class.
    /// </summary>
    public MeshViewport()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>Raised on the UI thread when <see cref="RendererInfo"/> changes (after GL initialisation or a shader error).</summary>
    public event EventHandler? RendererInfoChanged;

    /// <summary>Raised on the UI thread about twice a second while frames are being drawn.</summary>
    public event EventHandler<MeshViewportStats>? StatsUpdated;

    /// <summary>Raised on the UI thread after a frame in which the camera or the effective light directions changed.</summary>
    public event EventHandler<MeshViewState>? ViewStateChanged;

    private enum DragMode
    {
        None,
        Orbit,
        TurnObject,
        Pan,
        Light,
    }

    /// <summary>Gets or sets the mesh to draw.</summary>
    public PreviewMesh? Mesh
    {
        get => GetValue(MeshProperty);
        set => SetValue(MeshProperty, value);
    }

    /// <summary>Gets or sets the textures left of the split for parts without <see cref="PartTextures"/>; <see langword="null"/> uses a neutral set.</summary>
    public PreviewTextureSet? BeforeTextures
    {
        get => GetValue(BeforeTexturesProperty);
        set => SetValue(BeforeTexturesProperty, value);
    }

    /// <summary>Gets or sets the textures right of the split for parts without <see cref="PartTextures"/>; <see langword="null"/> uses <see cref="BeforeTextures"/>.</summary>
    public PreviewTextureSet? AfterTextures
    {
        get => GetValue(AfterTexturesProperty);
        set => SetValue(AfterTexturesProperty, value);
    }

    /// <summary>
    /// Gets or sets the per-part textures (index-aligned with the mesh's parts). A part without an entry, or with a <see langword="null"/>
    /// one, uses <see cref="BeforeTextures"/> and <see cref="AfterTextures"/>.
    /// </summary>
    public IReadOnlyList<PartTextureSets?>? PartTextures
    {
        get => GetValue(PartTexturesProperty);
        set => SetValue(PartTexturesProperty, value);
    }

    /// <summary>Gets or sets the lighting. Both halves of the split always use this one rig.</summary>
    public LightRig LightRig
    {
        get => GetValue(LightRigProperty);
        set => SetValue(LightRigProperty, value);
    }

    /// <summary>Gets or sets the split position as a fraction of the width (0 = all after, 1 = all before).</summary>
    public double SplitPosition
    {
        get => GetValue(SplitPositionProperty);
        set => SetValue(SplitPositionProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether tangent-space normal maps store +Y towards the top of the image ("OpenGL" / Y+). Off by
    /// default: vanilla Skyrim maps store +Y towards the bottom ("DirectX" / Y-), measured in M9c (a curl test preferred Y- for 29 of 31
    /// vanilla maps). The toggle stays for debugging.
    /// </summary>
    public bool NormalGreenUp
    {
        get => GetValue(NormalGreenUpProperty);
        set => SetValue(NormalGreenUpProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the NIF's tangent arrays are swapped (its "bitangents" are the +U tangents). On by default,
    /// as measured on vanilla meshes in M9c; see <see cref="GpuMeshData.Build"/>.
    /// </summary>
    public bool NifTangentsSwapped
    {
        get => GetValue(NifTangentsSwappedProperty);
        set => SetValue(NifTangentsSwappedProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether model-space (<c>_msn</c>) normal maps use Skyrim's channel order (X = red, Y = blue,
    /// Z = green; measured on vanilla bodies in M9c). Off reads them as X = red, Y = green, Z = blue.
    /// </summary>
    public bool ModelSpaceSkyrimOrder
    {
        get => GetValue(ModelSpaceSkyrimOrderProperty);
        set => SetValue(ModelSpaceSkyrimOrderProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether back faces of one-sided materials are culled. NIF triangles are counter-clockwise seen from
    /// the front (M9c: 1,480 of 1,489 vanilla parts agree with their normals), so culling is on by default.
    /// </summary>
    public bool CullBackFaces
    {
        get => GetValue(CullBackFacesProperty);
        set => SetValue(CullBackFacesProperty, value);
    }

    /// <summary>Gets or sets the debug view.</summary>
    public MeshDebugView DebugView
    {
        get => GetValue(DebugViewProperty);
        set => SetValue(DebugViewProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether frames are drawn continuously (for measuring frame time).</summary>
    public bool ContinuousRendering
    {
        get => GetValue(ContinuousRenderingProperty);
        set => SetValue(ContinuousRenderingProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether a left drag turns the object about its centre (the lights stay where they are relative to
    /// the view, so the light moves across the surface) instead of orbiting the camera. Ctrl+left drag does the other one.
    /// </summary>
    public bool DragRotatesObject
    {
        get => GetValue(DragRotatesObjectProperty);
        set => SetValue(DragRotatesObjectProperty, value);
    }

    /// <summary>Gets the rotation of the object about its centre ("turn the object" drags); the identity until the object is turned.</summary>
    public Quaternion ModelRotation => _modelRotation;

    /// <summary>Gets the camera. Call <see cref="Invalidate"/> after changing it directly.</summary>
    public OrbitCamera Camera { get; } = new();

    /// <summary>Gets the GL renderer description ("vendor | renderer | version"), or an error after a failed initialisation.</summary>
    public string RendererInfo { get; private set; } = "OpenGL not initialised";

    /// <summary>Frames the mesh to its bounds, keeping the view direction.</summary>
    public void FrameMesh()
    {
        if (Mesh is { } mesh)
        {
            Camera.FrameBounds(mesh.BoundsMin, mesh.BoundsMax, Aspect);
        }

        Invalidate();
    }

    /// <summary>Resets the camera to the default view of the mesh and undoes any object turn.</summary>
    public void ResetCamera()
    {
        _modelRotation = Quaternion.Identity;
        FrameMesh();
        Camera.Reset(Aspect);
        Invalidate();
    }

    /// <summary>Reads back the next rendered frame (for screenshots and automated checks).</summary>
    /// <returns>The frame as RGBA, top row first, in framebuffer pixels.</returns>
    public Task<TextureImage> CaptureNextFrameAsync()
    {
        var capture = new TaskCompletionSource<TextureImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _capture, capture)?.TrySetCanceled();
        Invalidate();
        return capture.Task;
    }

    /// <summary>Gets whether a point is on the viewport: anywhere inside its bounds.</summary>
    /// <param name="point">The point in the viewport's coordinates.</param>
    /// <returns><see langword="true"/> inside the bounds.</returns>
    public bool HitTest(Point point) => point.X >= 0 && point.Y >= 0 && point.X <= Bounds.Width && point.Y <= Bounds.Height;

    /// <summary>Requests a new frame.</summary>
    public void Invalidate()
    {
        if (!_framePending)
        {
            _framePending = true;
            RequestNextFrameRendering();
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MeshProperty)
        {
            _meshDirty = true;
            _modelRotation = Quaternion.Identity;
            FrameMesh();
        }
        else if (change.Property == NifTangentsSwappedProperty)
        {
            _meshDirty = true;
            Invalidate();
        }
        else if (change.Property == BeforeTexturesProperty || change.Property == AfterTexturesProperty || change.Property == PartTexturesProperty)
        {
            _texturesDirty = true;
            Invalidate();
        }
        else if (change.Property == LightRigProperty || change.Property == SplitPositionProperty || change.Property == NormalGreenUpProperty
            || change.Property == CullBackFacesProperty || change.Property == DebugViewProperty || change.Property == ContinuousRenderingProperty
            || change.Property == ModelSpaceSkyrimOrderProperty || change.Property == BoundsProperty)
        {
            Invalidate();
        }
    }

    /// <inheritdoc />
    protected override void OnOpenGlInit(GlInterface gl)
    {
        ArgumentNullException.ThrowIfNull(gl);

        base.OnOpenGlInit(gl);
        _meshDirty = _texturesDirty = true;

        try
        {
            _extras = new GlExtras(gl);
            _program = BuildProgram(gl);
            _backgroundProgram = Link(gl, MeshShaders.BackgroundVertex, MeshShaders.BackgroundFragment);
            _backgroundBottom = gl.GetUniformLocationString(_backgroundProgram, "uBottom");
            _backgroundTop = gl.GetUniformLocationString(_backgroundProgram, "uTop");
            _backgroundVertexArray = gl.GenVertexArray();

            var extensions = gl.GetExtensions();
            _maxAnisotropy = 1f;
            if (extensions.Contains("GL_EXT_texture_filter_anisotropic"))
            {
                gl.GetFloatv(MaxTextureMaxAnisotropy, out var max);
                _maxAnisotropy = MathF.Min(max, 16f);
            }

            _blackTexture = UploadTexture(gl, TextureImage.Solid(0, 0, 0, 255), srgb: false);
            SetRendererInfo($"{gl.GetString(Vendor)} | {gl.GetString(Renderer)} | {gl.GetString(GlConstants.Version)} | GLSL {gl.GetString(ShadingLanguageVersion)} | {GlVersion.Type} {GlVersion.Major}.{GlVersion.Minor} | aniso {_maxAnisotropy:0}x");
        }
        catch (InvalidOperationException ex)
        {
            _program = 0;
            SetRendererInfo($"GL init failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        ArgumentNullException.ThrowIfNull(gl);

        DeleteParts(gl);
        DeleteTextures(gl);
        if (_blackTexture != 0)
        {
            gl.DeleteTexture(_blackTexture);
            _blackTexture = 0;
        }

        if (_program != 0)
        {
            gl.DeleteProgram(_program);
            _program = 0;
        }

        if (_backgroundProgram != 0)
        {
            gl.DeleteProgram(_backgroundProgram);
            _backgroundProgram = 0;
        }

        if (_backgroundVertexArray != 0)
        {
            gl.DeleteVertexArray(_backgroundVertexArray);
            _backgroundVertexArray = 0;
        }

        _uniforms.Clear();
        _extras = null;
        _meshDirty = _texturesDirty = true;
        base.OnOpenGlDeinit(gl);
    }

    /// <inheritdoc />
    protected override void OnOpenGlLost()
    {
        // The context is gone with every object in it: forget the names without calling GL; init re-uploads from the CPU copies.
        _parts.Clear();
        Array.Clear(_beforeTextures);
        Array.Clear(_afterTextures);
        _partTextures.Clear();
        _textureCache.Clear();
        _blackTexture = 0;
        _program = 0;
        _backgroundProgram = 0;
        _backgroundVertexArray = 0;
        _uniforms.Clear();
        _extras = null;
        _meshDirty = _texturesDirty = true;
        SetRendererInfo("OpenGL context lost; re-initialising");
        base.OnOpenGlLost();
    }

    /// <inheritdoc />
    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        ArgumentNullException.ThrowIfNull(gl);

        _framePending = false;
        var start = _clock.Elapsed;
        var sinceLast = start - _lastFrame;
        var deltaSeconds = (float)Math.Min(sinceLast.TotalSeconds, 0.1);
        if (sinceLast > StatsInterval)
        {
            // Frames are drawn on change only: start a fresh statistics window after an idle gap instead of averaging it in.
            _statsWindowStart = start;
            _statsFrames = 0;
            _statsRenderMilliseconds = 0;
        }

        _lastFrame = start;

        var rig = LightRig;
        AdvanceAutoOrbit(rig, deltaSeconds);

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var width = Math.Max(1, (int)(Bounds.Width * scaling));
        var height = Math.Max(1, (int)(Bounds.Height * scaling));

        var (bottom, top) = SceneLighting.BackgroundColors(rig);
        gl.BindFramebuffer(0x8D40, fb);
        gl.Viewport(0, 0, width, height);
        gl.ClearColor(bottom.X, bottom.Y, bottom.Z, 1f);
        gl.ClearDepth(1f);
        gl.DepthMask(1);
        gl.Clear(ColorBufferBit | DepthBufferBit);

        if (_program != 0 && _extras is { } extras)
        {
            if (bottom != top)
            {
                DrawBackground(gl, extras, bottom, top);
            }

            UploadDirty(gl);
            Draw(gl, extras, width, height, rig);
        }

        if (Interlocked.Exchange(ref _capture, null) is { } capture)
        {
            capture.TrySetResult(ReadFramebuffer(gl, width, height));
        }

        if (ContinuousRendering)
        {
            // Include the GPU in the measured frame time.
            gl.Finish();
        }

        UpdateStats(start);
        PublishViewState(rig);

        if (ContinuousRendering || rig.AutoOrbitDegreesPerSecond != 0f)
        {
            Invalidate();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed && e.ClickCount == 2)
        {
            FrameMesh();
            e.Handled = true;
            return;
        }

        _drag = point.Properties switch
        {
            { IsMiddleButtonPressed: true } => DragMode.Pan,
            { IsLeftButtonPressed: true } when e.KeyModifiers.HasFlag(KeyModifiers.Alt) => DragMode.Light,
            { IsLeftButtonPressed: true } when e.KeyModifiers.HasFlag(KeyModifiers.Shift) => DragMode.Pan,
            { IsLeftButtonPressed: true } when e.KeyModifiers.HasFlag(KeyModifiers.Control) => DragRotatesObject ? DragMode.Orbit : DragMode.TurnObject,
            { IsLeftButtonPressed: true } => DragRotatesObject ? DragMode.TurnObject : DragMode.Orbit,
            _ => DragMode.None,
        };

        if (_drag != DragMode.None)
        {
            _lastPointer = point.Position;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerMoved(e);
        if (_drag == DragMode.None)
        {
            return;
        }

        var position = e.GetPosition(this);
        var dx = (float)(position.X - _lastPointer.X);
        var dy = (float)(position.Y - _lastPointer.Y);
        _lastPointer = position;

        switch (_drag)
        {
            case DragMode.Orbit:
                Camera.Orbit(dx, dy);
                break;
            case DragMode.TurnObject:
                TurnObject(dx, dy);
                break;
            case DragMode.Pan:
                Camera.Pan(dx, dy, (float)Bounds.Height);
                break;
            case DragMode.Light:
                LightRig = LightRig.WithKeyDragged(dx, dy);
                break;
            case DragMode.None:
            default:
                break;
        }

        Invalidate();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerReleased(e);
        if (_drag != DragMode.None)
        {
            _drag = DragMode.None;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = DragMode.None;
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerWheelChanged(e);
        Camera.Zoom((float)e.Delta.Y);
        Invalidate();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.F:
                FrameMesh();
                e.Handled = true;
                break;
            case Key.R:
                ResetCamera();
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    private float Aspect => Bounds.Height > 0 ? (float)(Bounds.Width / Bounds.Height) : 1f;

    private void Draw(GlInterface gl, GlExtras extras, int width, int height, LightRig rig)
    {
        var mesh = Mesh;
        if (mesh is null || _parts.Count == 0)
        {
            return;
        }

        var aspect = (float)width / height;
        var viewProjection = Camera.GetViewMatrix() * Camera.GetProjectionMatrix(aspect);
        var center = (mesh.BoundsMin + mesh.BoundsMax) / 2f;
        var model = Matrix4x4.CreateTranslation(-center) * Matrix4x4.CreateFromQuaternion(_modelRotation) * Matrix4x4.CreateTranslation(center);
        var radius = MathF.Max(Vector3.Distance(mesh.BoundsMin, mesh.BoundsMax) / 2f, 1e-3f);

        // Fair comparison: the lighting is resolved once from one rig snapshot and set once for the whole frame. The before and after
        // halves are drawn in the same pass with these uniforms; the shader only picks the texture set per pixel (uSplitX).
        var lighting = SceneLighting.Resolve(rig, Camera.Yaw, center, radius);

        gl.UseProgram(_program);
        SetMatrix(gl, "uViewProjection", viewProjection);
        SetMatrix(gl, "uModel", model);
        SetInt(gl, "uDiffuseBefore", 0);
        SetInt(gl, "uNormalBefore", 1);
        SetInt(gl, "uGlowBefore", 2);
        SetInt(gl, "uDiffuseAfter", 3);
        SetInt(gl, "uNormalAfter", 4);
        SetInt(gl, "uGlowAfter", 5);
        SetFloat(gl, "uSplitX", (float)(SplitPosition * width));

        SetVector(extras, "uCameraPosition", Camera.Position);
        SetVector(extras, "uKeyDirection", lighting.KeyDirection);
        SetVector(extras, "uKeyRadiance", lighting.KeyRadiance);
        SetVector(extras, "uSkyColor", lighting.SkyColor);
        SetVector(extras, "uGroundColor", lighting.GroundColor);
        SetVector(extras, "uTorchPosition", lighting.TorchPosition);
        SetVector(extras, "uTorchRadiance", lighting.TorchRadiance);
        SetFloat(gl, "uTorchRadius", lighting.TorchRadius);
        SetFloat(gl, "uExposure", lighting.Exposure);
        SetFloat(gl, "uNormalStrength", lighting.NormalStrength);
        SetInt(gl, "uGreenUp", NormalGreenUp ? 1 : 0);
        SetInt(gl, "uMsnSkyrimOrder", ModelSpaceSkyrimOrder ? 1 : 0);
        SetInt(gl, "uDebugView", (int)DebugView);

        gl.Enable(DepthTest);
        gl.DepthFunc(Lequal);
        extras.FrontFace(Ccw);
        extras.CullFace(Back);

        // Opaque and alpha-tested parts first, then blended parts without depth writes.
        foreach (var blended in new[] { false, true })
        {
            foreach (var part in _parts.Where(p => p.Material.AlphaBlend == blended))
            {
                DrawPart(gl, extras, part, lighting.SpecularScale);
            }
        }

        gl.Disable(Blend);
        gl.Disable(CullFace);
        gl.Disable(DepthTest);
        gl.DepthMask(1);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
        gl.ActiveTexture(Texture0);
    }

    private void DrawPart(GlInterface gl, GlExtras extras, GpuPart part, float specularScale)
    {
        var material = part.Material;
        if (material.TwoSided || !CullBackFaces)
        {
            gl.Disable(CullFace);
        }
        else
        {
            gl.Enable(CullFace);
        }

        if (material.AlphaBlend)
        {
            gl.Enable(Blend);
            extras.BlendFunc(SrcAlpha, OneMinusSrcAlpha);
            gl.DepthMask(0);
        }
        else
        {
            gl.Disable(Blend);
            gl.DepthMask(1);
        }

        // The only per-half difference: which textures are bound to the before units (0-2) and the after units (3-5).
        var (before, after) = part.PartIndex < _partTextures.Count && _partTextures[part.PartIndex] is { } own ? own : (_beforeTextures, _afterTextures);
        BindSet(gl, 0, before);
        BindSet(gl, 3, after);

        SetVector(extras, "uSpecularColor", material.SpecularColor);
        SetFloat(gl, "uSpecularStrength", material.SpecularStrength * specularScale);
        SetFloat(gl, "uGlossiness", material.Glossiness);
        SetVector(extras, "uEmissive", material.EmissiveColor * material.EmissiveMultiple);
        var hasGlow = material.Textures.ContainsKey(TextureSlot.Glow) && (before[2] != _blackTexture || after[2] != _blackTexture);
        SetInt(gl, "uHasGlow", hasGlow ? 1 : 0);
        SetFloat(gl, "uAlpha", material.Alpha);
        SetFloat(gl, "uAlphaTest", material.AlphaTestThreshold is { } threshold ? threshold / 255f : -1f);
        SetInt(gl, "uModelSpaceNormals", material.ModelSpaceNormals ? 1 : 0);

        gl.BindVertexArray(part.VertexArray);
        gl.DrawElements(Triangles, part.IndexCount, UnsignedInt, IntPtr.Zero);
    }

    private void DrawBackground(GlInterface gl, GlExtras extras, Vector3 bottom, Vector3 top)
    {
        gl.Disable(DepthTest);
        gl.DepthMask(0);
        gl.UseProgram(_backgroundProgram);
        extras.Uniform3F(_backgroundBottom, bottom.X, bottom.Y, bottom.Z);
        extras.Uniform3F(_backgroundTop, top.X, top.Y, top.Z);
        gl.BindVertexArray(_backgroundVertexArray);
        extras.DrawArrays(Triangles, 0, 3);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
        gl.DepthMask(1);
    }

    private void AdvanceAutoOrbit(LightRig rig, float deltaSeconds)
    {
        var step = rig.AutoOrbitDegreesPerSecond * deltaSeconds;
        if (step == 0f)
        {
            return;
        }

        if (rig.AutoOrbit == AutoOrbitTarget.Camera)
        {
            Camera.Yaw += step;
            return;
        }

        // Turning a light edits the rig itself, so the panel, the gizmo and the saved rig show where the light really is.
        void Apply()
        {
            var current = LightRig;
            LightRig = current.AutoOrbit switch
            {
                AutoOrbitTarget.KeyLight => current with { Key = current.Key with { AzimuthDegrees = LightMath.WrapDegrees(current.Key.AzimuthDegrees + step) } },
                AutoOrbitTarget.Torch => current with { Torch = current.Torch with { OrbitAngleDegrees = LightMath.WrapDegrees(current.Torch.OrbitAngleDegrees + step) } },
                _ => current,
            };
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.UIThread.Post(Apply);
        }
    }

    /// <summary>Turns the object about its centre: a horizontal drag about the view's up axis, a vertical drag about its right axis.</summary>
    private void TurnObject(float dx, float dy)
    {
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Camera.Up), dx * OrbitCamera.OrbitDegreesPerPixel * (MathF.PI / 180f));
        var pitch = Quaternion.CreateFromAxisAngle(Camera.Right, dy * OrbitCamera.OrbitDegreesPerPixel * (MathF.PI / 180f));
        _modelRotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(_modelRotation, yaw), pitch));
    }

    private void PublishViewState(LightRig rig)
    {
        var view = Camera.GetViewMatrix();
        var follow = SceneLighting.FollowOffset(rig, Camera.Yaw);
        var key = Vector3.Normalize(Vector3.TransformNormal(rig.Key.GetDirection(follow), view));
        var torchOffset = rig.Torch.GetOffset();
        var torch = torchOffset.LengthSquared() > 1e-8f ? Vector3.Normalize(Vector3.TransformNormal(torchOffset, view)) : Vector3.UnitZ;
        var state = new MeshViewState(Camera.Yaw, follow, key, torch, rig.Torch.Enabled);
        if (state == _lastViewState)
        {
            return;
        }

        _lastViewState = state;
        Dispatcher.UIThread.Post(() => ViewStateChanged?.Invoke(this, state));
    }

    private void BindSet(GlInterface gl, int firstUnit, int[] textures)
    {
        for (var i = 0; i < 3; i++)
        {
            gl.ActiveTexture(Texture0 + firstUnit + i);
            gl.BindTexture(Texture2D, textures[i] != 0 ? textures[i] : _blackTexture);
        }
    }

    private void UploadDirty(GlInterface gl)
    {
        if (_meshDirty)
        {
            DeleteParts(gl);
            _triangleCount = 0;
            if (Mesh is { } mesh)
            {
                for (var index = 0; index < mesh.Parts.Count; index++)
                {
                    var part = mesh.Parts[index];
                    if (part.Positions.Count == 0 || part.Indices.Count == 0)
                    {
                        continue;
                    }

                    var data = GpuMeshData.Build(part, NifTangentsSwapped);
                    _parts.Add(UploadPart(gl, data, index));
                    _triangleCount += data.Indices.Length / 3;
                }
            }

            _meshDirty = false;
        }

        if (_texturesDirty)
        {
            // Re-upload everything; an image shared between parts or halves is uploaded once (the cache is keyed by instance).
            DeleteTextures(gl);
            var before = BeforeTextures ?? PreviewTextureSet.Neutral;
            UploadSet(gl, _beforeTextures, before);
            UploadSet(gl, _afterTextures, AfterTextures ?? before);
            foreach (var sets in PartTextures ?? [])
            {
                if (sets is null)
                {
                    _partTextures.Add(null);
                    continue;
                }

                var partBefore = new int[3];
                var partAfter = new int[3];
                UploadSet(gl, partBefore, sets.Before);
                UploadSet(gl, partAfter, sets.After);
                _partTextures.Add((partBefore, partAfter));
            }

            _texturesDirty = false;
        }
    }

    private void UploadSet(GlInterface gl, int[] textures, PreviewTextureSet set)
    {
        textures[0] = CachedTexture(gl, set.Diffuse, srgb: true);
        textures[1] = CachedTexture(gl, set.Normal, srgb: false);
        textures[2] = set.Glow is { } glow ? CachedTexture(gl, glow, srgb: true) : _blackTexture;
    }

    private int CachedTexture(GlInterface gl, TextureImage image, bool srgb)
    {
        if (!_textureCache.TryGetValue((image, srgb), out var texture))
        {
            texture = UploadTexture(gl, image, srgb);
            _textureCache[(image, srgb)] = texture;
        }

        return texture;
    }

    private unsafe int UploadTexture(GlInterface gl, TextureImage image, bool srgb)
    {
        var texture = gl.GenTexture();
        gl.ActiveTexture(Texture0);
        gl.BindTexture(Texture2D, texture);
        _extras!.PixelStorei(UnpackAlignment, 1);
        fixed (byte* pixels = image.Rgba)
        {
            gl.TexImage2D(Texture2D, 0, srgb ? Srgb8Alpha8 : Rgba8, image.Width, image.Height, 0, Rgba, UnsignedByte, (IntPtr)pixels);
        }

        _extras.GenerateMipmap(Texture2D);
        gl.TexParameteri(Texture2D, TextureMinFilter, LinearMipmapLinear);
        gl.TexParameteri(Texture2D, TextureMagFilter, Linear);
        gl.TexParameteri(Texture2D, TextureWrapS, Repeat);
        gl.TexParameteri(Texture2D, TextureWrapT, Repeat);
        if (_maxAnisotropy > 1f)
        {
            _extras.TexParameterF(Texture2D, TextureMaxAnisotropy, _maxAnisotropy);
        }

        gl.BindTexture(Texture2D, 0);
        return texture;
    }

    private static unsafe GpuPart UploadPart(GlInterface gl, GpuMeshData data, int partIndex)
    {
        var vertexArray = gl.GenVertexArray();
        gl.BindVertexArray(vertexArray);

        var vertexBuffer = gl.GenBuffer();
        gl.BindBuffer(ArrayBuffer, vertexBuffer);
        fixed (float* vertices = data.Vertices)
        {
            gl.BufferData(ArrayBuffer, data.Vertices.Length * sizeof(float), (IntPtr)vertices, StaticDraw);
        }

        var indexBuffer = gl.GenBuffer();
        gl.BindBuffer(ElementArrayBuffer, indexBuffer);
        fixed (uint* indices = data.Indices)
        {
            gl.BufferData(ElementArrayBuffer, data.Indices.Length * sizeof(uint), (IntPtr)indices, StaticDraw);
        }

        Attribute(gl, MeshShaders.PositionLocation, 3, 0);
        Attribute(gl, MeshShaders.NormalLocation, 3, GpuMeshData.NormalOffset);
        Attribute(gl, MeshShaders.TangentLocation, 4, GpuMeshData.TangentOffset);
        Attribute(gl, MeshShaders.TexCoordLocation, 2, GpuMeshData.TexCoordOffset);
        Attribute(gl, MeshShaders.ColorLocation, 4, GpuMeshData.ColorOffset);

        gl.BindVertexArray(0);
        gl.BindBuffer(ArrayBuffer, 0);
        gl.BindBuffer(ElementArrayBuffer, 0);
        return new GpuPart(vertexArray, vertexBuffer, indexBuffer, data.Indices.Length, data.Material, partIndex);
    }

    private static void Attribute(GlInterface gl, int location, int components, int floatOffset)
    {
        gl.EnableVertexAttribArray(location);
        gl.VertexAttribPointer(location, components, Float, 0, GpuMeshData.StrideBytes, (IntPtr)(floatOffset * sizeof(float)));
    }

    private static int Link(GlInterface gl, string vertexSource, string fragmentSource)
    {
        var vertex = gl.CreateShader(VertexShader);
        var vertexError = gl.CompileShaderAndGetError(vertex, vertexSource);
        if (vertexError is not null)
        {
            gl.DeleteShader(vertex);
            throw new InvalidOperationException($"vertex shader: {vertexError}");
        }

        var fragment = gl.CreateShader(FragmentShader);
        var fragmentError = gl.CompileShaderAndGetError(fragment, fragmentSource);
        if (fragmentError is not null)
        {
            gl.DeleteShader(vertex);
            gl.DeleteShader(fragment);
            throw new InvalidOperationException($"fragment shader: {fragmentError}");
        }

        var program = gl.CreateProgram();
        gl.AttachShader(program, vertex);
        gl.AttachShader(program, fragment);
        var linkError = gl.LinkProgramAndGetError(program);
        gl.DeleteShader(vertex);
        gl.DeleteShader(fragment);
        if (linkError is not null)
        {
            gl.DeleteProgram(program);
            throw new InvalidOperationException($"link: {linkError}");
        }

        return program;
    }

    private int BuildProgram(GlInterface gl)
    {
        var program = Link(gl, MeshShaders.Vertex, MeshShaders.Fragment);
        _uniforms.Clear();
        foreach (var name in UniformNames)
        {
            _uniforms[name] = gl.GetUniformLocationString(program, name);
        }

        return program;
    }

    private void DeleteParts(GlInterface gl)
    {
        foreach (var part in _parts)
        {
            gl.DeleteVertexArray(part.VertexArray);
            gl.DeleteBuffer(part.VertexBuffer);
            gl.DeleteBuffer(part.IndexBuffer);
        }

        _parts.Clear();
    }

    private void DeleteTextures(GlInterface gl)
    {
        foreach (var texture in _textureCache.Values)
        {
            gl.DeleteTexture(texture);
        }

        _textureCache.Clear();
        _partTextures.Clear();
        Array.Clear(_beforeTextures);
        Array.Clear(_afterTextures);
    }

    private static unsafe TextureImage ReadFramebuffer(GlInterface gl, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        fixed (byte* p = pixels)
        {
            gl.ReadPixels(0, 0, width, height, Rgba, UnsignedByte, (IntPtr)p);
        }

        // GL rows are bottom-up; flip to top-down.
        var row = width * 4;
        var flipped = new byte[pixels.Length];
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(pixels, y * row, flipped, (height - 1 - y) * row, row);
        }

        return new TextureImage(width, height, flipped);
    }

    private void UpdateStats(TimeSpan frameStart)
    {
        _statsFrames++;
        _statsRenderMilliseconds += (_clock.Elapsed - frameStart).TotalMilliseconds;
        var window = _clock.Elapsed - _statsWindowStart;
        if (window < StatsInterval)
        {
            return;
        }

        var stats = new MeshViewportStats(_statsFrames / window.TotalSeconds, _statsRenderMilliseconds / _statsFrames, _triangleCount);
        _statsWindowStart = _clock.Elapsed;
        _statsFrames = 0;
        _statsRenderMilliseconds = 0;
        Dispatcher.UIThread.Post(() => StatsUpdated?.Invoke(this, stats));
    }

    private void SetRendererInfo(string info)
    {
        RendererInfo = info;
        Dispatcher.UIThread.Post(() => RendererInfoChanged?.Invoke(this, EventArgs.Empty));
    }

    private unsafe void SetMatrix(GlInterface gl, string name, Matrix4x4 matrix) => gl.UniformMatrix4fv(_uniforms[name], 1, false, &matrix);

    private void SetFloat(GlInterface gl, string name, float value) => gl.Uniform1f(_uniforms[name], value);

    private void SetInt(GlInterface gl, string name, int value) => gl.Uniform1i(_uniforms[name], value);

    private void SetVector(GlExtras extras, string name, Vector3 value) => extras.Uniform3F(_uniforms[name], value.X, value.Y, value.Z);

    private sealed record GpuPart(int VertexArray, int VertexBuffer, int IndexBuffer, int IndexCount, MeshMaterial Material, int PartIndex);
}
