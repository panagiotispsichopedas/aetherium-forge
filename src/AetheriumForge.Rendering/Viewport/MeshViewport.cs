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
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using static AetheriumForge.Rendering.Gl.GlConstants;

namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// A 3D mesh viewport on Avalonia's <see cref="OpenGlControlBase"/> (OpenGL ES 3.0 through ANGLE / Direct3D 11 on Windows). Draws a
/// <see cref="PreviewMesh"/> with two texture sets split at <see cref="SplitPosition"/>: geometry, camera and lights are identical on
/// both sides; only the textures differ. Renders only on change (or continuously while auto-orbit or
/// <see cref="ContinuousRendering"/> is on).
/// </summary>
/// <remarks>
/// Input: left drag orbits, middle drag or Shift+left drag pans, the wheel zooms, Alt+left drag moves the key light, double-click
/// frames the mesh, F frames and R resets the camera.
/// </remarks>
public sealed class MeshViewport : OpenGlControlBase
{
    /// <summary>Defines the <see cref="Mesh"/> property.</summary>
    public static readonly StyledProperty<PreviewMesh?> MeshProperty = AvaloniaProperty.Register<MeshViewport, PreviewMesh?>(nameof(Mesh));

    /// <summary>Defines the <see cref="BeforeTextures"/> property.</summary>
    public static readonly StyledProperty<PreviewTextureSet?> BeforeTexturesProperty = AvaloniaProperty.Register<MeshViewport, PreviewTextureSet?>(nameof(BeforeTextures));

    /// <summary>Defines the <see cref="AfterTextures"/> property.</summary>
    public static readonly StyledProperty<PreviewTextureSet?> AfterTexturesProperty = AvaloniaProperty.Register<MeshViewport, PreviewTextureSet?>(nameof(AfterTextures));

    /// <summary>Defines the <see cref="LightRig"/> property.</summary>
    public static readonly StyledProperty<LightRig> LightRigProperty =
        AvaloniaProperty.Register<MeshViewport, LightRig>(nameof(LightRig), Lighting.LightRig.Default, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Defines the <see cref="SplitPosition"/> property.</summary>
    public static readonly StyledProperty<double> SplitPositionProperty =
        AvaloniaProperty.Register<MeshViewport, double>(nameof(SplitPosition), 0.5, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay, coerce: (_, v) => Math.Clamp(v, 0, 1));

    /// <summary>Defines the <see cref="NormalGreenUp"/> property.</summary>
    public static readonly StyledProperty<bool> NormalGreenUpProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(NormalGreenUp), true);

    /// <summary>Defines the <see cref="CullBackFaces"/> property.</summary>
    public static readonly StyledProperty<bool> CullBackFacesProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(CullBackFaces), true);

    /// <summary>Defines the <see cref="DebugView"/> property.</summary>
    public static readonly StyledProperty<MeshDebugView> DebugViewProperty = AvaloniaProperty.Register<MeshViewport, MeshDebugView>(nameof(DebugView));

    /// <summary>Defines the <see cref="ContinuousRendering"/> property.</summary>
    public static readonly StyledProperty<bool> ContinuousRenderingProperty = AvaloniaProperty.Register<MeshViewport, bool>(nameof(ContinuousRendering));

    private static readonly TimeSpan StatsInterval = TimeSpan.FromMilliseconds(500);

    private static readonly string[] UniformNames =
    [
        "uViewProjection", "uDiffuseBefore", "uNormalBefore", "uGlowBefore", "uDiffuseAfter", "uNormalAfter", "uGlowAfter", "uSplitX",
        "uCameraPosition", "uKeyDirection", "uKeyRadiance", "uSkyColor", "uGroundColor", "uTorchPosition", "uTorchRadiance", "uTorchRadius",
        "uExposure", "uSpecularColor", "uSpecularStrength", "uGlossiness", "uEmissive", "uHasGlow", "uAlpha", "uAlphaTest",
        "uModelSpaceNormals", "uGreenUp", "uDebugView",
    ];

    private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);
    private readonly List<GpuPart> _parts = [];
    private readonly int[] _beforeTextures = new int[3];
    private readonly int[] _afterTextures = new int[3];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private GlExtras? _extras;
    private int _program;
    private int _blackTexture;
    private float _maxAnisotropy;
    private bool _meshDirty = true;
    private bool _beforeDirty = true;
    private bool _afterDirty = true;
    private bool _framePending;
    private TimeSpan _lastFrame;
    private TimeSpan _statsWindowStart;
    private int _statsFrames;
    private double _statsRenderMilliseconds;
    private int _triangleCount;

    private TaskCompletionSource<TextureImage>? _capture;
    private Point _lastPointer;
    private DragMode _drag;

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

    private enum DragMode
    {
        None,
        Orbit,
        Pan,
        Light,
    }

    /// <summary>Gets or sets the mesh to draw.</summary>
    public PreviewMesh? Mesh
    {
        get => GetValue(MeshProperty);
        set => SetValue(MeshProperty, value);
    }

    /// <summary>Gets or sets the textures left of the split (applied to every part); <see langword="null"/> uses a neutral set.</summary>
    public PreviewTextureSet? BeforeTextures
    {
        get => GetValue(BeforeTexturesProperty);
        set => SetValue(BeforeTexturesProperty, value);
    }

    /// <summary>Gets or sets the textures right of the split; <see langword="null"/> uses <see cref="BeforeTextures"/>.</summary>
    public PreviewTextureSet? AfterTextures
    {
        get => GetValue(AfterTexturesProperty);
        set => SetValue(AfterTexturesProperty, value);
    }

    /// <summary>Gets or sets the lighting.</summary>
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
    /// Gets or sets a value indicating whether normal maps store +Y towards the top of the image ("OpenGL" / Y+ convention). Turn it off
    /// for "DirectX" / Y- maps. Which one Skyrim uses is to be verified against real assets, hence the toggle.
    /// </summary>
    public bool NormalGreenUp
    {
        get => GetValue(NormalGreenUpProperty);
        set => SetValue(NormalGreenUpProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether back faces of one-sided materials are culled (counter-clockwise front faces).</summary>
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

    /// <summary>Resets the camera to the default view of the mesh.</summary>
    public void ResetCamera()
    {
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
            FrameMesh();
        }
        else if (change.Property == BeforeTexturesProperty)
        {
            _beforeDirty = true;
            _afterDirty |= AfterTextures is null;
            Invalidate();
        }
        else if (change.Property == AfterTexturesProperty)
        {
            _afterDirty = true;
            Invalidate();
        }
        else if (change.Property == LightRigProperty || change.Property == SplitPositionProperty || change.Property == NormalGreenUpProperty
            || change.Property == CullBackFacesProperty || change.Property == DebugViewProperty || change.Property == ContinuousRenderingProperty
            || change.Property == BoundsProperty)
        {
            Invalidate();
        }
    }

    /// <inheritdoc />
    protected override void OnOpenGlInit(GlInterface gl)
    {
        ArgumentNullException.ThrowIfNull(gl);

        base.OnOpenGlInit(gl);
        _meshDirty = _beforeDirty = _afterDirty = true;

        try
        {
            _extras = new GlExtras(gl);
            _program = BuildProgram(gl);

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
        DeleteTextures(gl, _beforeTextures);
        DeleteTextures(gl, _afterTextures);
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

        _uniforms.Clear();
        _extras = null;
        _meshDirty = _beforeDirty = _afterDirty = true;
        base.OnOpenGlDeinit(gl);
    }

    /// <inheritdoc />
    protected override void OnOpenGlLost()
    {
        // The context is gone with every object in it: forget the names without calling GL; init re-uploads from the CPU copies.
        _parts.Clear();
        Array.Clear(_beforeTextures);
        Array.Clear(_afterTextures);
        _blackTexture = 0;
        _program = 0;
        _uniforms.Clear();
        _extras = null;
        _meshDirty = _beforeDirty = _afterDirty = true;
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
        if (rig.AutoOrbitDegreesPerSecond != 0f)
        {
            Camera.Yaw += rig.AutoOrbitDegreesPerSecond * deltaSeconds;
        }

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var width = Math.Max(1, (int)(Bounds.Width * scaling));
        var height = Math.Max(1, (int)(Bounds.Height * scaling));

        gl.BindFramebuffer(0x8D40, fb);
        gl.Viewport(0, 0, width, height);
        gl.ClearColor(0.11f, 0.115f, 0.13f, 1f);
        gl.ClearDepth(1f);
        gl.DepthMask(1);
        gl.Clear(ColorBufferBit | DepthBufferBit);

        if (_program != 0 && _extras is { } extras)
        {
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
            { IsLeftButtonPressed: true } => DragMode.Orbit,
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
        var radius = MathF.Max(Vector3.Distance(mesh.BoundsMin, mesh.BoundsMax) / 2f, 1e-3f);

        gl.UseProgram(_program);
        SetMatrix(gl, "uViewProjection", viewProjection);
        SetInt(gl, "uDiffuseBefore", 0);
        SetInt(gl, "uNormalBefore", 1);
        SetInt(gl, "uGlowBefore", 2);
        SetInt(gl, "uDiffuseAfter", 3);
        SetInt(gl, "uNormalAfter", 4);
        SetInt(gl, "uGlowAfter", 5);
        SetFloat(gl, "uSplitX", (float)(SplitPosition * width));

        SetVector(extras, "uCameraPosition", Camera.Position);
        var azimuthOffset = rig.LightFollowsCamera ? Camera.Yaw - OrbitCamera.DefaultYaw : 0f;
        SetVector(extras, "uKeyDirection", rig.Key.GetDirection(azimuthOffset));
        SetVector(extras, "uKeyRadiance", rig.Key.Radiance);
        SetVector(extras, "uSkyColor", rig.Ambient.SkyColor * rig.Ambient.Intensity);
        SetVector(extras, "uGroundColor", rig.Ambient.GroundColor * rig.Ambient.Intensity);
        SetVector(extras, "uTorchPosition", rig.Torch.GetPosition(center, radius));
        SetVector(extras, "uTorchRadiance", rig.Torch.Enabled ? rig.Torch.Color * rig.Torch.Intensity : Vector3.Zero);
        SetFloat(gl, "uTorchRadius", rig.Torch.Radius * radius);
        SetFloat(gl, "uExposure", MathF.Pow(2f, rig.ExposureStops));
        SetInt(gl, "uGreenUp", NormalGreenUp ? 1 : 0);
        SetInt(gl, "uDebugView", (int)DebugView);

        BindSet(gl, 0, _beforeTextures);
        BindSet(gl, 3, _afterTextures[0] != 0 ? _afterTextures : _beforeTextures);

        gl.Enable(DepthTest);
        gl.DepthFunc(Lequal);
        extras.FrontFace(Ccw);
        extras.CullFace(Back);

        // Opaque and alpha-tested parts first, then blended parts without depth writes.
        foreach (var blended in new[] { false, true })
        {
            foreach (var part in _parts.Where(p => p.Material.AlphaBlend == blended))
            {
                DrawPart(gl, extras, part);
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

    private void DrawPart(GlInterface gl, GlExtras extras, GpuPart part)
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

        SetVector(extras, "uSpecularColor", material.SpecularColor);
        SetFloat(gl, "uSpecularStrength", material.SpecularStrength);
        SetFloat(gl, "uGlossiness", material.Glossiness);
        SetVector(extras, "uEmissive", material.EmissiveColor * material.EmissiveMultiple);
        var hasGlow = material.Textures.ContainsKey(Core.Meshes.TextureSlot.Glow) && (_beforeTextures[2] != _blackTexture || _afterTextures[2] != _blackTexture);
        SetInt(gl, "uHasGlow", hasGlow ? 1 : 0);
        SetFloat(gl, "uAlpha", material.Alpha);
        SetFloat(gl, "uAlphaTest", material.AlphaTestThreshold is { } threshold ? threshold / 255f : -1f);
        SetInt(gl, "uModelSpaceNormals", material.ModelSpaceNormals ? 1 : 0);

        gl.BindVertexArray(part.VertexArray);
        gl.DrawElements(Triangles, part.IndexCount, UnsignedInt, IntPtr.Zero);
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
                foreach (var part in mesh.Parts)
                {
                    if (part.Positions.Count == 0 || part.Indices.Count == 0)
                    {
                        continue;
                    }

                    var data = GpuMeshData.Build(part);
                    _parts.Add(UploadPart(gl, data));
                    _triangleCount += data.Indices.Length / 3;
                }
            }

            _meshDirty = false;
        }

        if (_beforeDirty)
        {
            UploadSet(gl, _beforeTextures, BeforeTextures ?? PreviewTextureSet.Neutral);
            _beforeDirty = false;
        }

        if (_afterDirty)
        {
            UploadSet(gl, _afterTextures, AfterTextures ?? BeforeTextures ?? PreviewTextureSet.Neutral);
            _afterDirty = false;
        }
    }

    private void UploadSet(GlInterface gl, int[] textures, PreviewTextureSet set)
    {
        DeleteTextures(gl, textures);
        textures[0] = UploadTexture(gl, set.Diffuse, srgb: true);
        textures[1] = UploadTexture(gl, set.Normal, srgb: false);
        textures[2] = set.Glow is { } glow ? UploadTexture(gl, glow, srgb: true) : _blackTexture;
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

    private static unsafe GpuPart UploadPart(GlInterface gl, GpuMeshData data)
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
        return new GpuPart(vertexArray, vertexBuffer, indexBuffer, data.Indices.Length, data.Material);
    }

    private static void Attribute(GlInterface gl, int location, int components, int floatOffset)
    {
        gl.EnableVertexAttribArray(location);
        gl.VertexAttribPointer(location, components, Float, 0, GpuMeshData.StrideBytes, (IntPtr)(floatOffset * sizeof(float)));
    }

    private int BuildProgram(GlInterface gl)
    {
        var vertex = gl.CreateShader(VertexShader);
        var vertexError = gl.CompileShaderAndGetError(vertex, MeshShaders.Vertex);
        if (vertexError is not null)
        {
            gl.DeleteShader(vertex);
            throw new InvalidOperationException($"vertex shader: {vertexError}");
        }

        var fragment = gl.CreateShader(FragmentShader);
        var fragmentError = gl.CompileShaderAndGetError(fragment, MeshShaders.Fragment);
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

    private void DeleteTextures(GlInterface gl, int[] textures)
    {
        for (var i = 0; i < textures.Length; i++)
        {
            if (textures[i] != 0 && textures[i] != _blackTexture)
            {
                gl.DeleteTexture(textures[i]);
            }

            textures[i] = 0;
        }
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

    private sealed record GpuPart(int VertexArray, int VertexBuffer, int IndexBuffer, int IndexCount, MeshMaterial Material);
}
