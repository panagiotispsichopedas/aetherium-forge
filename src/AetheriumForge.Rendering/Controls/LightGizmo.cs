using System.Numerics;
using AetheriumForge.Rendering.Lighting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace AetheriumForge.Rendering.Controls;

/// <summary>
/// The key-light direction gizmo: a small shaded sphere seen from above with a sun dot where the light is (see
/// <see cref="LightGizmoMath"/>). The top of the gizmo is the camera's view direction, so a dot near the bottom lights the side facing
/// the camera. Click or drag to move the light; the rim is the horizon.
/// </summary>
public sealed class LightGizmo : Control
{
    /// <summary>Defines the <see cref="AzimuthDegrees"/> property.</summary>
    public static readonly StyledProperty<float> AzimuthDegreesProperty =
        AvaloniaProperty.Register<LightGizmo, float>(nameof(AzimuthDegrees), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Defines the <see cref="ElevationDegrees"/> property.</summary>
    public static readonly StyledProperty<float> ElevationDegreesProperty =
        AvaloniaProperty.Register<LightGizmo, float>(nameof(ElevationDegrees), 45f, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Defines the <see cref="ViewYawDegrees"/> property.</summary>
    public static readonly StyledProperty<float> ViewYawDegreesProperty = AvaloniaProperty.Register<LightGizmo, float>(nameof(ViewYawDegrees), Cameras.OrbitCamera.DefaultYaw);

    /// <summary>Defines the <see cref="LightColor"/> property.</summary>
    public static readonly StyledProperty<Color> LightColorProperty = AvaloniaProperty.Register<LightGizmo, Color>(nameof(LightColor), Colors.White);

    private bool _dragging;

    static LightGizmo()
    {
        AffectsRender<LightGizmo>(AzimuthDegreesProperty, ElevationDegreesProperty, ViewYawDegreesProperty, LightColorProperty);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LightGizmo"/> class.
    /// </summary>
    public LightGizmo()
    {
        Width = 120;
        Height = 120;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Drag to move the key light. Top = the direction the camera looks; centre = straight above; rim = horizon.");
    }

    /// <summary>Gets or sets the light azimuth shown, in the gizmo's frame (world azimuth plus any follow-camera offset).</summary>
    public float AzimuthDegrees
    {
        get => GetValue(AzimuthDegreesProperty);
        set => SetValue(AzimuthDegreesProperty, value);
    }

    /// <summary>Gets or sets the light elevation.</summary>
    public float ElevationDegrees
    {
        get => GetValue(ElevationDegreesProperty);
        set => SetValue(ElevationDegreesProperty, value);
    }

    /// <summary>Gets or sets the camera yaw (the gizmo turns with the camera).</summary>
    public float ViewYawDegrees
    {
        get => GetValue(ViewYawDegreesProperty);
        set => SetValue(ViewYawDegreesProperty, value);
    }

    /// <summary>Gets or sets the colour of the sun dot.</summary>
    public Color LightColor
    {
        get => GetValue(LightColorProperty);
        set => SetValue(LightColorProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var radius = (Math.Min(Bounds.Width, Bounds.Height) / 2) - 8;
        if (radius <= 4)
        {
            return;
        }

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var dot = LightGizmoMath.ToPoint(AzimuthDegrees, ElevationDegrees, ViewYawDegrees);
        var dotPoint = new Point(center.X + (dot.X * radius), center.Y + (dot.Y * radius));

        // The sphere, lit from the dot's side.
        var shading = new RadialGradientBrush
        {
            GradientOrigin = new RelativePoint(0.5 + (dot.X * 0.35), 0.5 + (dot.Y * 0.35), RelativeUnit.Relative),
            Center = new RelativePoint(0.5 + (dot.X * 0.2), 0.5 + (dot.Y * 0.2), RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.75, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.75, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0xC8, 0xC8, 0xC8), 0),
                new GradientStop(Color.FromRgb(0x3A, 0x3A, 0x40), 1),
            },
        };
        context.DrawEllipse(shading, new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), 1), center, radius, radius);

        // Elevation rings at 30° and 60°, and the view direction tick at the top.
        var ring = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), 1, DashStyle.Dash);
        foreach (var elevation in new[] { 30.0, 60.0 })
        {
            var r = Math.Cos(elevation * Math.PI / 180) * radius;
            context.DrawEllipse(null, ring, center, r, r);
        }

        var tick = new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), 2);
        context.DrawLine(tick, new Point(center.X, center.Y - radius - 6), new Point(center.X, center.Y - radius + 4));

        // The sun: filled above the horizon, hollow when the light is below it (drawn on the rim).
        var sun = new SolidColorBrush(LightColor);
        var outline = new Pen(Brushes.Black, 1);
        if (ElevationDegrees >= 0)
        {
            context.DrawEllipse(sun, outline, dotPoint, 6, 6);
        }
        else
        {
            context.DrawEllipse(null, new Pen(sun, 2), dotPoint, 6, 6);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragging = true;
            e.Pointer.Capture(this);
            MoveTo(e.GetPosition(this));
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerMoved(e);
        if (_dragging)
        {
            MoveTo(e.GetPosition(this));
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerReleased(e);
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    private void MoveTo(Point position)
    {
        var radius = (Math.Min(Bounds.Width, Bounds.Height) / 2) - 8;
        if (radius <= 4)
        {
            return;
        }

        var point = new Vector2((float)((position.X - (Bounds.Width / 2)) / radius), (float)((position.Y - (Bounds.Height / 2)) / radius));
        var (azimuth, elevation) = LightGizmoMath.FromPoint(point, ViewYawDegrees, AzimuthDegrees);
        SetCurrentValue(AzimuthDegreesProperty, azimuth);
        SetCurrentValue(ElevationDegreesProperty, elevation);
    }
}
