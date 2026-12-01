using AetheriumForge.Rendering.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace AetheriumForge.Rendering.Viewport;

/// <summary>
/// The viewport with its split overlay and the corner light-direction indicator on top; the viewport and the overlay share
/// <see cref="MeshViewport.SplitPosition"/>. This is the piece the Style page embeds (9d), next to a <see cref="LightingPanel"/>
/// attached with <see cref="LightingPanel.AttachTo"/>.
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
        Indicator = new LightDirectionIndicator
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10),
        };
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
        Viewport.ViewStateChanged += (_, state) => Indicator.State = state;

        Children.Add(Viewport);
        Children.Add(Overlay);
        Children.Add(Indicator);
    }

    /// <summary>Gets the GL viewport.</summary>
    public MeshViewport Viewport { get; }

    /// <summary>Gets the split overlay.</summary>
    public SplitOverlay Overlay { get; }

    /// <summary>Gets the corner light-direction indicator (hide it with <see cref="Visual.IsVisible"/>).</summary>
    public LightDirectionIndicator Indicator { get; }
}
