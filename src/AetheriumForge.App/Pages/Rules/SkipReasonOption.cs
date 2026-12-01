using System.Globalization;
using AetheriumForge.Core.Rules;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AetheriumForge.App.Pages.Rules;

/// <summary>
/// One "forge anyway" choice of Style → All groups: a skip reason the user may include (stored in <see cref="ForgeRules.IncludeSkipped"/>),
/// with how many textures it skips now.
/// </summary>
public sealed partial class SkipReasonOption : ObservableObject
{
    private readonly Action _edited;
    private bool _populating;

    /// <summary>Initializes a new instance of the <see cref="SkipReasonOption"/> class.</summary>
    /// <param name="reason">The skip reason.</param>
    /// <param name="edited">Called when the user toggles the option.</param>
    public SkipReasonOption(SkipReason reason, Action edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        Reason = reason;
        _edited = edited;
    }

    /// <summary>Gets the skip reason.</summary>
    public SkipReason Reason { get; }

    /// <summary>Gets a value indicating whether the pipeline can forge textures skipped for this reason (cube maps: not yet).</summary>
    public bool IsSupported => ForgeRules.IncludableSkipReasons.Contains(Reason);

    /// <summary>Gets the label, for example <c>Smaller than the minimum size</c>.</summary>
    public string Label => LabelOf(Reason);

    /// <summary>Gets what including does, or why it is not possible.</summary>
    public string ToolTip => Reason switch
    {
        SkipReason.TooSmall => "Forge textures below the minimum source size too (icons, tiny details). They are usually not worth the time.",
        SkipReason.SkippedKind => "Forge model-space normal maps, environment maps and skin tints too. The AI can damage these; check them in the preview first.",
        SkipReason.AlreadyAtCap => "Forge textures already at or above their group's largest size too: the AI adds detail at their own size, without enlarging them.",
        SkipReason.Cubemap => "Cube maps cannot be forged yet: the pipeline handles 2D textures only.",
        _ => string.Empty,
    };

    /// <summary>Gets or sets a value indicating whether textures skipped for this reason are forged anyway.</summary>
    [ObservableProperty]
    public partial bool IsIncluded { get; set; }

    /// <summary>Gets how many textures this reason skips under the current edits, or <see langword="null"/> before the count.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int? Count { get; internal set; }

    /// <summary>Gets the count as text: "123 skipped", "included", or an ellipsis before the count.</summary>
    public string CountText => IsIncluded ? "included" : Count is { } count ? string.Create(CultureInfo.CurrentCulture, $"{count:N0} skipped") : "…";

    /// <summary>Returns the display label of a skip reason.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>The label.</returns>
    public static string LabelOf(SkipReason reason) => reason switch
    {
        SkipReason.TooSmall => "Smaller than the minimum size",
        SkipReason.SkippedKind => "Kinds skipped by default",
        SkipReason.AlreadyAtCap => "Already at the largest size",
        SkipReason.Cubemap => "Cube maps",
        SkipReason.ExcludedFolder => "In an excluded folder",
        SkipReason.NoMatchingGroup => "No matching group",
        SkipReason.InvalidHeader => "Invalid header",
        _ => reason.ToString(),
    };

    /// <summary>Sets <see cref="IsIncluded"/> from stored rules without reporting an edit.</summary>
    /// <param name="included">The stored value.</param>
    internal void Load(bool included)
    {
        _populating = true;
        try
        {
            IsIncluded = included;
        }
        finally
        {
            _populating = false;
        }
    }

    partial void OnIsIncludedChanged(bool value)
    {
        OnPropertyChanged(nameof(CountText));
        if (!_populating)
        {
            _edited();
        }
    }
}
