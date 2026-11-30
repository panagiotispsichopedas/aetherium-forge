using System.Globalization;
using AetheriumForge.App.Pages.Models;
using AetheriumForge.Core.Packaging;

namespace AetheriumForge.App.Pages.Package;

/// <summary>One archive in the plan list.</summary>
/// <param name="Name">The archive file name.</param>
/// <param name="SizeText">Its planned size.</param>
/// <param name="FilesText">Its file count, for example <c>1,204 files</c>.</param>
public sealed record PackageArchiveRow(string Name, string SizeText, string FilesText)
{
    /// <summary>Builds the row of a planned archive.</summary>
    /// <param name="archive">The archive.</param>
    /// <returns>The row.</returns>
    public static PackageArchiveRow From(PlannedArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        return new PackageArchiveRow(archive.ArchiveName, ModelFormatting.Bytes(archive.TotalBytes), PackageText.Files(archive.Files.Count));
    }
}

/// <summary>One plugin and its archives in the plan list.</summary>
/// <param name="Name">The plugin file name.</param>
/// <param name="Summary">Its totals, for example <c>2 archives · 1.8 GB · 2,410 files</c>.</param>
/// <param name="Archives">Its archives.</param>
public sealed record PackagePluginRow(string Name, string Summary, IReadOnlyList<PackageArchiveRow> Archives)
{
    /// <summary>Builds the row of a planned plugin.</summary>
    /// <param name="plugin">The plugin.</param>
    /// <returns>The row.</returns>
    public static PackagePluginRow From(PlannedPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var bytes = plugin.Archives.Sum(a => a.TotalBytes);
        var files = plugin.Archives.Sum(a => a.Files.Count);
        var archives = plugin.Archives.Count == 1 ? "1 archive" : string.Create(CultureInfo.CurrentCulture, $"{plugin.Archives.Count:N0} archives");
        return new PackagePluginRow(plugin.PluginName, $"{archives} · {ModelFormatting.Bytes(bytes)} · {PackageText.Files(files)}", [.. plugin.Archives.Select(PackageArchiveRow.From)]);
    }
}

/// <summary>Text shared by the Package page.</summary>
public static class PackageText
{
    /// <summary>The load-order note of IMPLEMENTATION_GUIDE §13 step 4.</summary>
    public const string LoadOrderNote =
        "Load these plugins early: right after the base game and Creation Club plugins. Loose textures from any mod always win, and so do later mods' archives.";

    /// <summary>The "afterwards" reminder of IMPLEMENTATION_GUIDE §13 step 6.</summary>
    public const string AfterwardsNote =
        "After installing, re-run PGPatcher/ParallaxGen (new textures) and TexGen/DynDOLOD (LOD uses textures). After installing new texture mods, re-run Aetherium Forge (Rescan → Forge → Package).";

    /// <summary>The licensing note of IMPLEMENTATION_GUIDE §13.</summary>
    public const string LicensingNote =
        "Personal use only. The package contains derivatives of Bethesda and mod textures. Don't redistribute it.";

    /// <summary>Formats a file count.</summary>
    /// <param name="count">The count.</param>
    /// <returns>For example <c>1 file</c> or <c>1,204 files</c>.</returns>
    public static string Files(int count) => count == 1 ? "1 file" : string.Create(CultureInfo.CurrentCulture, $"{count:N0} files");

    /// <summary>Formats a build duration.</summary>
    /// <param name="elapsed">The duration.</param>
    /// <returns>For example <c>42s</c>, <c>3m 05s</c> or <c>1h 02m</c>.</returns>
    public static string Duration(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1 ? string.Create(CultureInfo.CurrentCulture, $"{(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m")
        : elapsed.TotalMinutes >= 1 ? string.Create(CultureInfo.CurrentCulture, $"{elapsed.Minutes}m {elapsed.Seconds:D2}s")
        : string.Create(CultureInfo.CurrentCulture, $"{Math.Max(0, elapsed.Seconds)}s");

    /// <summary>Gets the 1-based number of a build step (Done counts as the last).</summary>
    /// <param name="step">The step.</param>
    /// <returns>The number, 1 to <see cref="StepCount"/>.</returns>
    public static int NumberOf(PackageStep step) => Math.Min((int)step + 1, StepCount);

    /// <summary>Gets the number of build steps shown (Planning to Zip).</summary>
    public static int StepCount => (int)PackageStep.Zip + 1;

    /// <summary>Gets a build step's label.</summary>
    /// <param name="step">The step.</param>
    /// <returns>The label.</returns>
    public static string LabelOf(PackageStep step) => step switch
    {
        PackageStep.Planning => "Planning archives",
        PackageStep.Archives => "Writing and validating archives",
        PackageStep.Plugins => "Writing plugins",
        PackageStep.Metadata => "Writing FOMOD metadata and readme",
        PackageStep.Zip => "Writing the zip",
        PackageStep.Done => "Finished",
        _ => step.ToString(),
    };
}
