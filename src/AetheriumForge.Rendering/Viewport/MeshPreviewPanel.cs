using Avalonia.Controls;

namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// The viewport with its split overlay on top; the two share <see cref="MeshViewport.SplitPosition"/>. This is the piece the Style
/// page embeds (9d).
/// </summary>
public sealed class MeshPreviewPanel : Panel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MeshPreviewPanel"/> class.
    /// </summary>
    public MeshPreviewPanel()
    {
        Viewport = new MeshViewport();
        Overlay = new SplitOverlay();
        Overlay.SplitPosition = Viewport.SplitPosition;
        Viewport.PropertyChanged += (_, e) =>
        {
            if (e.Property == MeshViewport.SplitPositionProperty)
            {
                Overlay.SplitPosition = Viewport.SplitPosition;
            }
        };
        Overlay.PropertyChanged += (_, e) =>
        {
            if (e.Property == SplitOverlay.SplitPositionProperty)
            {
                Viewport.SplitPosition = Overlay.SplitPosition;
            }
        };

        Children.Add(Viewport);
        Children.Add(Overlay);
    }

    /// <summary>Gets the GL viewport.</summary>
    public MeshViewport Viewport { get; }

    /// <summary>Gets the split overlay.</summary>
    public SplitOverlay Overlay { get; }
}
