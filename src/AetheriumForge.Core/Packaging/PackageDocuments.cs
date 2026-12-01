using System.Globalization;
using System.Text;
using System.Xml.Linq;
using AetheriumForge.Core.Rules;

namespace AetheriumForge.Core.Packaging;

/// <summary>
/// What the package's texts describe: the mod, the models and rules it was forged with, and when it was built.
/// </summary>
/// <param name="ModName">FOMOD name.</param>
/// <param name="Version">FOMOD version.</param>
/// <param name="Models">Distinct models of the packaged textures, sorted.</param>
/// <param name="Rules">The project's rules, or <see langword="null"/> when the project has none stored.</param>
/// <param name="TextureCount">Textures in the package.</param>
/// <param name="BuiltAt">Build time.</param>
public sealed record PackageFacts(string ModName, string Version, IReadOnlyList<string> Models, ForgeRules? Rules, int TextureCount, DateTimeOffset BuiltAt);

/// <summary>
/// Writes the texts of a package: the plugin SNAM description, <c>fomod\info.xml</c> and the readme (IMPLEMENTATION_GUIDE §7, §13).
/// </summary>
public static class PackageDocuments
{
    /// <summary>The author written to the plugins and the FOMOD metadata.</summary>
    public const string Author = "Aetherium Forge";

    /// <summary>The project website written to the FOMOD metadata and the readme.</summary>
    public const string Website = "https://github.com/panagiotispsichopedas/aetherium-forge";

    /// <summary>The first load-order sentence of the readme (§13).</summary>
    public const string LoadEarlyGuidance =
        "Load these plugins early: right after the base game and Creation Club plugins. Loose textures from any mod always win, and so do later mods' archives.";

    /// <summary>The second load-order sentence of the readme (§13).</summary>
    public const string RerunGuidance = "Re-run Aetherium Forge (Rescan → Forge → Package) after installing new texture mods.";

    /// <summary>The reminder about tools that consume textures (§13 step 6).</summary>
    public const string ToolsReminder =
        "After installing or updating this package, re-run PGPatcher/ParallaxGen (they need to see the new textures) and TexGen/DynDOLOD (LOD is generated from textures).";

    /// <summary>The Vortex note of the readme: check that the plugin is really enabled (seen in a live Vortex install, M6).</summary>
    public const string VortexPluginGuidance =
        "Vortex: after installing, open the Plugins tab and check that the AetheriumForge plugins are enabled. Vortex can show a plugin as enabled without writing Plugins.txt until it restarts; if the game does not load the textures, restart Vortex and enable the plugins again.";

    /// <summary>The Vortex note about the mod name: Vortex ignores <c>fomod\info.xml</c> for a local zip and names the mod after the zip.</summary>
    public const string VortexNameGuidance =
        "Vortex ignores fomod\\info.xml when you install a local zip, so the mod is named after the zip file (for example \"Aetherium Forge Textures 1.0.0\") and shows no version.";

    /// <summary>The Vortex note about the "no source assigned" warning a local zip install shows.</summary>
    public const string VortexSourceGuidance =
        "Vortex may warn that the mod has no source; set Source to 'Other' (the mod is generated locally, so there are no updates to check).";

    /// <summary>The licensing note (§13).</summary>
    public const string LicenceNote =
        "Output contains derivatives of Bethesda and mod textures and is for personal use only. Don't redistribute it.";

    /// <summary>The longest plugin description in characters; editors such as the Creation Kit expect a short SNAM.</summary>
    public const int MaxPluginDescriptionLength = 500;

    private const string NoModels = "unknown";

    private const int ModelsInPluginDescription = 3;

    /// <summary>
    /// Gets the SNAM description of one plugin: models, date, texture count and "fills gaps only" (§7).
    /// </summary>
    /// <param name="facts">The package facts.</param>
    /// <param name="pluginTextureCount">Textures in this plugin's archives.</param>
    /// <returns>The description.</returns>
    public static string PluginDescription(PackageFacts facts, int pluginTextureCount)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var models = facts.Models.Count <= ModelsInPluginDescription
            ? FormatModels(facts.Models)
            : string.Create(CultureInfo.InvariantCulture, $"{string.Join(", ", facts.Models.Take(ModelsInPluginDescription))} +{facts.Models.Count - ModelsInPluginDescription} more");
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{pluginTextureCount:N0} of {facts.TextureCount:N0} AI-upscaled vanilla textures. Fills gaps only: textures that installed mods provide are not replaced. Models: {models}. Built {facts.BuiltAt:yyyy-MM-dd} with {Author}. {facts.ModName} {facts.Version}");
        return text.Length <= MaxPluginDescriptionLength ? text : text[..MaxPluginDescriptionLength];
    }

    /// <summary>
    /// Builds <c>fomod\info.xml</c> with <c>Name</c>, <c>Author</c>, <c>Version</c>, <c>Description</c> and <c>Website</c> (§13 step 3).
    /// </summary>
    /// <param name="facts">The package facts.</param>
    /// <returns>The document.</returns>
    public static XDocument FomodInfo(PackageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var description = string.Create(
            CultureInfo.InvariantCulture,
            $"AI-upscaled versions of the {facts.TextureCount:N0} vanilla Skyrim SE textures that no installed mod replaces (fills gaps only). Models: {FormatModels(facts.Models)}. Built {facts.BuiltAt:yyyy-MM-dd}. {LicenceNote}");

        return new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(
                "fomod",
                new XElement("Name", facts.ModName),
                new XElement("Author", Author),
                new XElement("Version", facts.Version),
                new XElement("Description", description),
                new XElement("Website", Website)));
    }

    /// <summary>
    /// Writes <c>fomod\info.xml</c> as UTF-8 to <paramref name="path"/>.
    /// </summary>
    /// <param name="path">Destination file.</param>
    /// <param name="facts">The package facts.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the file is written.</returns>
    public static async Task WriteFomodInfoAsync(string path, PackageFacts facts, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            await FomodInfo(facts).SaveAsync(stream, SaveOptions.None, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Builds the readme: models, rules summary, texture count, date, load-order guidance and the tools reminder (§13 steps 4 and 6).
    /// </summary>
    /// <param name="facts">The package facts.</param>
    /// <param name="plugins">The planned plugins.</param>
    /// <returns>The readme text with Windows line endings.</returns>
    public static string Readme(PackageFacts facts, IReadOnlyList<PlannedPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(plugins);

        var title = $"{facts.ModName} {facts.Version}";
        var lines = new List<string>
        {
            title,
            new('=', title.Length),
            string.Empty,
            "AI-upscaled versions of the vanilla Skyrim Special Edition textures that none of your installed mods replace.",
            "This package fills gaps only: it never replaces a texture that an installed mod already provides.",
            string.Empty,
            string.Create(CultureInfo.InvariantCulture, $"Built:     {facts.BuiltAt:yyyy-MM-dd HH:mm zzz}"),
            string.Create(CultureInfo.InvariantCulture, $"Textures:  {facts.TextureCount:N0}"),
            $"Models:    {FormatModels(facts.Models)}",
            string.Empty,
            "Plugins and archives",
            "--------------------",
        };

        foreach (var plugin in plugins)
        {
            var count = plugin.Archives.Sum(a => a.Files.Count);
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{plugin.PluginName} ({count:N0} textures)"));
            lines.AddRange(plugin.Archives.Select(a => $"    {a.ArchiveName}"));
        }

        lines.Add("The plugins are ESL-flagged (light) and contain no records; they only make the game load their archives.");
        lines.Add(string.Empty);
        lines.Add("Rules");
        lines.Add("-----");
        lines.AddRange(RulesSummary(facts.Rules));
        lines.Add(string.Empty);
        lines.Add("Load order");
        lines.Add("----------");
        lines.Add(LoadEarlyGuidance);
        lines.Add(RerunGuidance);
        lines.Add(string.Empty);
        lines.Add("After installing");
        lines.Add("----------------");
        lines.Add(ToolsReminder);
        lines.Add(string.Empty);
        lines.Add("Vortex");
        lines.Add("------");
        lines.Add(VortexPluginGuidance);
        lines.Add(VortexNameGuidance);
        lines.Add(VortexSourceGuidance);
        lines.Add(string.Empty);
        lines.Add("Licence");
        lines.Add("-------");
        lines.Add(LicenceNote);
        lines.Add(string.Empty);
        lines.Add($"Made with {Author}: {Website}");

        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>
    /// Summarises rules for the readme: one line per group, then the minimum source size and the excluded folders.
    /// </summary>
    /// <param name="rules">The rules, or <see langword="null"/>.</param>
    /// <returns>The summary lines.</returns>
    public static IReadOnlyList<string> RulesSummary(ForgeRules? rules)
    {
        if (rules is null)
        {
            return ["No rules were stored with the project."];
        }

        var lines = new List<string>();
        foreach (var group in rules.Groups)
        {
            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"- {group.Name}: {string.Join(", ", group.Match)} → {group.Model}, up to ×{group.MaxFactor}, cap {group.Cap} px"));
        }

        lines.Add(string.Create(CultureInfo.InvariantCulture, $"Textures smaller than {rules.MinSource} px are left as they are."));
        lines.Add(rules.Exclude.Count == 0 ? "No folders are excluded." : $"Excluded folders: {string.Join(", ", rules.Exclude)}");
        return lines;
    }

    /// <summary>Gets the encoding of the readme: UTF-8 with a byte-order mark, so every text editor shows the arrows and symbols.</summary>
    public static Encoding ReadmeEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private static string FormatModels(IReadOnlyList<string> models) => models.Count == 0 ? NoModels : string.Join(", ", models);
}
