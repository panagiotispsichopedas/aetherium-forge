using System.Globalization;

namespace AetheriumForge.Core.Packaging;

/// <summary>
/// File and folder names of a package (IMPLEMENTATION_GUIDE §13).
/// </summary>
public static class PackageNames
{
    /// <summary>The common prefix of plugin and archive names.</summary>
    public const string Prefix = "AetheriumForge - Textures";

    /// <summary>The readme file name at the root of the package.</summary>
    public const string ReadmeFileName = "AetheriumForge - README.txt";

    /// <summary>The FOMOD metadata folder.</summary>
    public const string FomodFolder = "fomod";

    /// <summary>The FOMOD metadata file inside <see cref="FomodFolder"/>.</summary>
    public const string FomodInfoFileName = "info.xml";

    /// <summary>The staging folder inside the project folder where a build writes its intermediate files.</summary>
    public const string StagingFolderName = ".aetherium-package";

    /// <summary>The suffix of the temporary zip that is moved into place when the build succeeds.</summary>
    public const string PartialZipSuffix = ".partial";

    /// <summary>The mod name used when <see cref="PackageOptions.ModName"/> has no usable file-name characters.</summary>
    public const string DefaultModName = "Aetherium Forge Textures";

    /// <summary>Gets the plugin name for a 1-based plugin number, for example <c>AetheriumForge - Textures 01.esp</c>.</summary>
    /// <param name="number">The plugin number, starting at 1.</param>
    /// <returns>The plugin file name.</returns>
    public static string Plugin(int number) => $"{Stem(number)}.esp";

    /// <summary>Gets the first archive of a plugin, for example <c>AetheriumForge - Textures 01.bsa</c>.</summary>
    /// <param name="number">The plugin number, starting at 1.</param>
    /// <returns>The archive file name.</returns>
    public static string PrimaryArchive(int number) => $"{Stem(number)}.bsa";

    /// <summary>Gets the second archive of a plugin, for example <c>AetheriumForge - Textures 01 - Textures.bsa</c>.</summary>
    /// <param name="number">The plugin number, starting at 1.</param>
    /// <returns>The archive file name.</returns>
    public static string SecondaryArchive(int number) => $"{Stem(number)} - Textures.bsa";

    /// <summary>
    /// Gets the zip file name for a mod name and version, for example <c>Aetherium Forge Textures 1.0.0.zip</c>. Characters that are
    /// not valid in a file name become <c>_</c>.
    /// </summary>
    /// <param name="modName">The mod name.</param>
    /// <param name="version">The version.</param>
    /// <returns>The zip file name.</returns>
    public static string Zip(string modName, string version)
    {
        ArgumentNullException.ThrowIfNull(modName);
        ArgumentNullException.ThrowIfNull(version);

        var name = Sanitize(modName);
        var safeVersion = Sanitize(version);
        if (name.Length == 0)
        {
            name = DefaultModName;
        }

        return safeVersion.Length == 0 ? $"{name}.zip" : $"{name} {safeVersion}.zip";
    }

    /// <summary>
    /// Checks that a mod name or version holds no control characters, so it can be written to <c>fomod\info.xml</c>.
    /// </summary>
    /// <param name="value">The text.</param>
    /// <param name="paramName">The parameter name for the exception.</param>
    /// <exception cref="ArgumentException">The text contains a control or other XML-invalid character.</exception>
    public static void ValidateText(string value, string paramName)
    {
        if (!IsValidText(value))
        {
            throw new ArgumentException("The mod name and version must not contain control characters.", paramName);
        }
    }

    /// <summary>Gets whether a mod name or version holds only XML 1.0 characters and no control characters.</summary>
    /// <param name="value">The text.</param>
    /// <returns><see langword="true"/> when the text can be written to <c>fomod\info.xml</c>.</returns>
    public static bool IsValidText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return !value.Any(char.IsControl) && System.Xml.XmlConvert.VerifyXmlChars(value) is not null;
    }

    private static string Stem(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);

        return $"{Prefix} {number.ToString("00", CultureInfo.InvariantCulture)}";
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();

        // Windows drops trailing dots and spaces from file names, so they are trimmed here to keep the name predictable.
        return new string(chars).TrimEnd('.', ' ');
    }
}
