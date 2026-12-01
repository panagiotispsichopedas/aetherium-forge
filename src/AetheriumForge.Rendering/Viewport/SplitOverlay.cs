using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;

namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// The draggable before/after split line drawn over a <see cref="MeshViewport"/>. It only takes pointer input inside its grab area,
/// so camera input elsewhere reaches the viewport underneath.
/// </summary>
public sealed class SplitOverlay : Control, ICustomHitTest
{
    /// <summary>Defines the <see cref="SplitPosition"/> property.</summary>
    public static readonly StyledProperty<double> SplitPositionProperty =
        AvaloniaProperty.Register<SplitOverlay, double>(nameof(SplitPosition), 0.5, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay, coerce: (_, v) => Math.Clamp(v, 0, 1));

    /// <summary>Defines the <see cref="BeforeLabel"/> property.</summary>
    public static readonly StyledProperty<string> BeforeLabelProperty = AvaloniaProperty.Register<SplitOverlay, string>(nameof(BeforeLabel), "Before");

    /// <summary>Defines the <see cref="AfterLabel"/> property.</summary>
    public static readonly StyledProperty<string> AfterLabelProperty = AvaloniaProperty.Register<SplitOverlay, string>(nameof(AfterLabel), "After");

    private static readonly IPen LinePen = new Pen(Brushes.White, 2);
    private static readonly IPen ShadowPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), 4);
    private static readonly IBrush HandleFill = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255));
    private static readonly IBrush LabelBackground = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));

    private double _grabOffset;
    private bool _dragging;
    private bool _hover;

    static SplitOverlay()
    {
        AffectsRender<SplitOverlay>(SplitPositionProperty, BeforeLabelProperty, AfterLabelProperty);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SplitOverlay"/> class.
    /// </summary>
    public SplitOverlay()
    {
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    /// <summary>Gets or sets the split position as a fraction of the width.</summary>
    public double SplitPosition
    {
        get => GetValue(SplitPositionProperty);
        set => SetValue(SplitPositionProperty, value);
    }

    /// <summary>Gets or sets the label of the left side.</summary>
    public string BeforeLabel
    {
        get => GetValue(BeforeLabelProperty);
        set => SetValue(BeforeLabelProperty, value);
    }

    /// <summary>Gets or sets the label of the right side.</summary>
    public string AfterLabel
    {
        get => GetValue(AfterLabelProperty);
        set => SetValue(AfterLabelProperty, value);
    }

    /// <inheritdoc />
    public bool HitTest(Point point) => _dragging || SplitGeometry.IsInGrabArea(point.X, SplitPosition, Bounds.Width);

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var width = Bounds.Width;
        var height = Bounds.Height;
        var x = SplitGeometry.LineX(SplitPosition, width);

        context.DrawLine(ShadowPen, new Point(x, 0), new Point(x, height));
        context.DrawLine(LinePen, new Point(x, 0), new Point(x, height));

        var radius = _hover || _dragging ? 13 : 11;
        var middle = new Point(x, height / 2);
        context.DrawEllipse(HandleFill, ShadowPen, middle, radius, radius);
        var arrowPen = new Pen(Brushes.Black, 1.6);
        context.DrawLine(arrowPen, new Point(x - 6, middle.Y), new Point(x - 2, middle.Y - 4));
        context.DrawLine(arrowPen, new Point(x - 6, middle.Y), new Point(x - 2, middle.Y + 4));
        context.DrawLine(arrowPen, new Point(x + 6, middle.Y), new Point(x + 2, middle.Y - 4));
        context.DrawLine(arrowPen, new Point(x + 6, middle.Y), new Point(x + 2, middle.Y + 4));

        DrawLabel(context, BeforeLabel, new Point(x - 10, 10), alignRight: true);
        DrawLabel(context, AfterLabel, new Point(x + 10, 10), alignRight: false);
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _grabOffset = point.Position.X - SplitGeometry.LineX(SplitPosition, Bounds.Width);
        _dragging = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerMoved(e);
        if (_dragging)
        {
            SplitPosition = SplitGeometry.PositionFromX(e.GetPosition(this).X - _grabOffset, Bounds.Width);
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
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hover = true;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = false;
        InvalidateVisual();
    }

    private static void DrawLabel(DrawingContext context, string text, Point anchor, bool alignRight)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
        var left = alignRight ? anchor.X - formatted.Width - 12 : anchor.X;
        var box = new Rect(left, anchor.Y, formatted.Width + 12, formatted.Height + 6);
        context.DrawRectangle(LabelBackground, null, box, 4, 4);
        context.DrawText(formatted, new Point(box.X + 6, box.Y + 3));
    }
}
