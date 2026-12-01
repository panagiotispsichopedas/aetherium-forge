using AetheriumForge.Rendering.Viewport;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AetheriumForge.Rendering.Controls;

/// <summary>
/// The small light-direction indicator drawn in a corner of the viewport: a disc in view space (right is screen right, up is screen up)
/// with the key light as a yellow dot and the torch as an orange dot. A filled dot is in front of the mesh (towards the viewer), a ring
/// is behind it.
/// </summary>
public sealed class LightDirectionIndicator : Control
{
    /// <summary>Defines the <see cref="State"/> property.</summary>
    public static readonly StyledProperty<MeshViewState?> StateProperty = AvaloniaProperty.Register<LightDirectionIndicator, MeshViewState?>(nameof(State));

    private static readonly IBrush KeyBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x6A));
    private static readonly IBrush TorchBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x8C, 0x2A));

    static LightDirectionIndicator()
    {
        AffectsRender<LightDirectionIndicator>(StateProperty);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LightDirectionIndicator"/> class.
    /// </summary>
    public LightDirectionIndicator()
    {
        Width = 64;
        Height = 64;
        IsHitTestVisible = false;
    }

    /// <summary>Gets or sets the view state of the last frame.</summary>
    public MeshViewState? State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var radius = (Math.Min(Bounds.Width, Bounds.Height) / 2) - 6;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        context.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x70, 0x10, 0x10, 0x14)), new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1), center, radius, radius);
        var cross = new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), 1);
        context.DrawLine(cross, new Point(center.X - radius, center.Y), new Point(center.X + radius, center.Y));
        context.DrawLine(cross, new Point(center.X, center.Y - radius), new Point(center.X, center.Y + radius));
        if (State is not { } state)
        {
            return;
        }

        if (state.TorchEnabled)
        {
            DrawDot(context, center, radius, state.TorchDirectionView, TorchBrush, 4);
        }

        DrawDot(context, center, radius, state.KeyDirectionView, KeyBrush, 5);
    }

    private static void DrawDot(DrawingContext context, Point center, double radius, System.Numerics.Vector3 direction, IBrush brush, double size)
    {
        var point = new Point(center.X + (direction.X * radius), center.Y - (direction.Y * radius));
        if (direction.Z >= 0)
        {
            context.DrawEllipse(brush, new Pen(Brushes.Black, 1), point, size, size);
        }
        else
        {
            context.DrawEllipse(null, new Pen(brush, 2), point, size, size);
        }
    }
}
