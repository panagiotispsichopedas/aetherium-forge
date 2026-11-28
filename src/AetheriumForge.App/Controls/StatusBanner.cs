using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace AetheriumForge.App.Controls;

/// <summary>The kind of a <see cref="StatusBanner"/> (also the semantic brush it uses).</summary>
public enum BannerKind
{
    /// <summary>Neutral information.</summary>
    Info,

    /// <summary>Something finished well.</summary>
    Success,

    /// <summary>A recoverable problem or a blocked action.</summary>
    Warning,

    /// <summary>A failure.</summary>
    Danger,
}

/// <summary>
/// The one pattern for errors, warnings and information (IMPLEMENTATION_GUIDE §14 "Rules for every page"). Shows a glyph and a label for
/// the kind (state is never shown by colour alone), the message, optional actions (the content, for example a fix button) and an optional
/// dismiss button.
/// </summary>
public sealed class StatusBanner : ContentControl
{
    /// <summary>Defines the <see cref="Kind"/> property.</summary>
    public static readonly StyledProperty<BannerKind> KindProperty = AvaloniaProperty.Register<StatusBanner, BannerKind>(nameof(Kind));

    /// <summary>Defines the <see cref="Message"/> property.</summary>
    public static readonly StyledProperty<string?> MessageProperty = AvaloniaProperty.Register<StatusBanner, string?>(nameof(Message));

    /// <summary>Defines the <see cref="DismissCommand"/> property.</summary>
    public static readonly StyledProperty<ICommand?> DismissCommandProperty = AvaloniaProperty.Register<StatusBanner, ICommand?>(nameof(DismissCommand));

    /// <summary>Defines the <see cref="Glyph"/> property.</summary>
    public static readonly StyledProperty<string> GlyphProperty = AvaloniaProperty.Register<StatusBanner, string>(nameof(Glyph), GlyphOf(BannerKind.Info));

    /// <summary>Defines the <see cref="KindLabel"/> property.</summary>
    public static readonly StyledProperty<string> KindLabelProperty = AvaloniaProperty.Register<StatusBanner, string>(nameof(KindLabel), LabelOf(BannerKind.Info));

    /// <summary>Initializes a new instance of the <see cref="StatusBanner"/> class.</summary>
    public StatusBanner() => UpdateKind(BannerKind.Info);

    /// <summary>Gets or sets the kind.</summary>
    public BannerKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>Gets or sets the message.</summary>
    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    /// <summary>Gets or sets the command of the dismiss button; the button is hidden when <see langword="null"/>.</summary>
    public ICommand? DismissCommand
    {
        get => GetValue(DismissCommandProperty);
        set => SetValue(DismissCommandProperty, value);
    }

    /// <summary>Gets the glyph of the kind (set from <see cref="Kind"/>).</summary>
    public string Glyph
    {
        get => GetValue(GlyphProperty);
        private set => SetValue(GlyphProperty, value);
    }

    /// <summary>Gets the spoken label of the kind (set from <see cref="Kind"/>).</summary>
    public string KindLabel
    {
        get => GetValue(KindLabelProperty);
        private set => SetValue(KindLabelProperty, value);
    }

    /// <summary>Gets the glyph shown for a kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The glyph.</returns>
    public static string GlyphOf(BannerKind kind) => kind switch
    {
        BannerKind.Success => "✓",
        BannerKind.Warning => "⚠",
        BannerKind.Danger => "✖",
        _ => "ⓘ",
    };

    /// <summary>Gets the label read out for a kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The label.</returns>
    public static string LabelOf(BannerKind kind) => kind switch
    {
        BannerKind.Success => "Success",
        BannerKind.Warning => "Warning",
        BannerKind.Danger => "Error",
        _ => "Information",
    };

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty)
        {
            UpdateKind(change.GetNewValue<BannerKind>());
        }
    }

    private void UpdateKind(BannerKind kind)
    {
        Glyph = GlyphOf(kind);
        KindLabel = LabelOf(kind);
        PseudoClasses.Set(":info", kind == BannerKind.Info);
        PseudoClasses.Set(":success", kind == BannerKind.Success);
        PseudoClasses.Set(":warning", kind == BannerKind.Warning);
        PseudoClasses.Set(":danger", kind == BannerKind.Danger);
    }
}
