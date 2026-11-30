using AetheriumForge.Core.Common;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.Core.Packaging;

/// <summary>
/// Splits finished textures into archives and plugins (IMPLEMENTATION_GUIDE §13 step 1), and maps job paths to output files.
/// </summary>
public static class ArchivePlanner
{
    /// <summary>The textures subfolder of the output root.</summary>
    public const string TexturesFolder = "textures";

    /// <summary>The largest accepted fill limit per archive: archive offsets are 32-bit and about 2 GB is the community-safe size (§6).</summary>
    public const long MaxAllowedArchiveBytes = int.MaxValue;

    /// <summary>
    /// Sorts <paramref name="files"/> by archive path and fills archives up to <paramref name="maxArchiveBytes"/> each, two archives per
    /// plugin: <c>AetheriumForge - Textures NN.bsa</c> first, then <c>AetheriumForge - Textures NN - Textures.bsa</c>. A file larger than
    /// the limit gets an archive of its own.
    /// </summary>
    /// <param name="files">The files to package; archive paths must be unique.</param>
    /// <param name="maxArchiveBytes">The fill limit per archive, from 1 to <see cref="MaxAllowedArchiveBytes"/>.</param>
    /// <returns>The plugins with their archives, numbered from 01; empty when there are no files.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxArchiveBytes"/> is out of range.</exception>
    /// <exception cref="ArgumentException">Two files share an archive path.</exception>
    public static IReadOnlyList<PlannedPlugin> Split(IEnumerable<ArchiveFile> files, long maxArchiveBytes)
    {
        ArgumentNullException.ThrowIfNull(files);
        ValidateMaxArchiveBytes(maxArchiveBytes);

        var sorted = files.OrderBy(f => f.ArchivePath, StringComparer.Ordinal).ToList();
        var seen = new HashSet<string>(GamePath.Comparer);
        foreach (var file in sorted)
        {
            if (!seen.Add(file.ArchivePath))
            {
                throw new ArgumentException($"The archive path {file.ArchivePath} appears more than once.", nameof(files));
            }
        }

        var archives = new List<(List<ArchiveFile> Files, long Bytes)>();
        List<ArchiveFile>? current = null;
        long currentBytes = 0;
        foreach (var file in sorted)
        {
            if (current is null || (current.Count > 0 && currentBytes + file.Length > maxArchiveBytes))
            {
                if (current is not null)
                {
                    archives.Add((current, currentBytes));
                }

                current = [];
                currentBytes = 0;
            }

            current.Add(file);
            currentBytes += file.Length;
        }

        if (current is { Count: > 0 })
        {
            archives.Add((current, currentBytes));
        }

        var plugins = new List<PlannedPlugin>();
        for (var i = 0; i < archives.Count; i += 2)
        {
            var number = (i / 2) + 1;
            var planned = new List<PlannedArchive> { new(PackageNames.PrimaryArchive(number), archives[i].Files, archives[i].Bytes) };
            if (i + 1 < archives.Count)
            {
                planned.Add(new PlannedArchive(PackageNames.SecondaryArchive(number), archives[i + 1].Files, archives[i + 1].Bytes));
            }

            plugins.Add(new PlannedPlugin(PackageNames.Plugin(number), planned));
        }

        return plugins;
    }

    /// <summary>Checks a fill limit.</summary>
    /// <param name="maxArchiveBytes">The fill limit per archive.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit is below 1 byte or above <see cref="MaxAllowedArchiveBytes"/>.</exception>
    public static void ValidateMaxArchiveBytes(long maxArchiveBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxArchiveBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxArchiveBytes, MaxAllowedArchiveBytes);
    }

    /// <summary>
    /// Resolves the finished output file of a job path. Only a relative path without <c>.</c> or <c>..</c> segments that lands inside
    /// <c>&lt;outputRoot&gt;\textures</c>, and not inside the pipeline's staging folder (<see cref="TextureProcessor.StagingFolderName"/>),
    /// is accepted.
    /// </summary>
    /// <param name="outputRoot">The project's output root.</param>
    /// <param name="jobPath">The job's game path, for example <c>textures\clutter\bucket01.dds</c>.</param>
    /// <param name="archivePath">The canonical archive path when accepted.</param>
    /// <param name="outputFile">The full output file path when accepted.</param>
    /// <returns><see langword="true"/> when the path is accepted.</returns>
    public static bool TryResolveOutput(string outputRoot, string jobPath, out string archivePath, out string outputFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentNullException.ThrowIfNull(jobPath);

        archivePath = string.Empty;
        outputFile = string.Empty;
        var canonical = GamePath.Normalize(jobPath);
        if (canonical.Length == 0 || Path.IsPathRooted(canonical) || canonical.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var segments = canonical.Split('\\');
        if (segments.Length < 2
            || !string.Equals(segments[0], TexturesFolder, StringComparison.Ordinal)
            || segments.Any(s => s is "" or "." or ".." || string.Equals(s, TextureProcessor.StagingFolderName, StringComparison.OrdinalIgnoreCase) || IsDeviceName(s)))
        {
            return false;
        }

        string fullPath;
        string texturesRoot;
        try
        {
            var root = Path.GetFullPath(outputRoot);
            texturesRoot = Path.TrimEndingDirectorySeparator(Path.Combine(root, TexturesFolder)) + Path.DirectorySeparatorChar;
            fullPath = Path.GetFullPath(Path.Combine(root, canonical));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!fullPath.StartsWith(texturesRoot, StringComparison.OrdinalIgnoreCase) || fullPath.Length == texturesRoot.Length)
        {
            return false;
        }

        archivePath = canonical;
        outputFile = fullPath;
        return true;
    }

    /// <summary>
    /// Checks that nothing between <c>&lt;outputRoot&gt;\textures</c> and <paramref name="outputFile"/> is a reparse point (junction or
    /// symbolic link), so a package never picks up files from outside the output folder through a link.
    /// </summary>
    /// <param name="outputRoot">The project's output root.</param>
    /// <param name="outputFile">A file accepted by <see cref="TryResolveOutput"/>.</param>
    /// <returns><see langword="true"/> when the textures folder, every folder below it on the way to the file and the file itself (those
    /// that exist) are ordinary entries.</returns>
    public static bool IsFreeOfLinks(string outputRoot, string outputFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFile);

        var texturesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(outputRoot, TexturesFolder)));
        var current = Path.GetFullPath(outputFile);
        if (!current.StartsWith(texturesRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        while (current.Length >= texturesRoot.Length)
        {
            // FileSystemInfo.Attributes reads the entry itself (a link is not followed) and is -1 when the entry is missing.
            var attributes = new FileInfo(current).Attributes;
            if ((int)attributes != -1 && attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            if (current.Length == texturesRoot.Length)
            {
                break;
            }

            current = Path.GetDirectoryName(current) ?? string.Empty;
        }

        return true;
    }

    private static bool IsDeviceName(string segment)
    {
        var stem = segment.Split('.')[0].TrimEnd(' ');
        return stem is "con" or "prn" or "aux" or "nul"
            || (stem.Length == 4 && (stem.StartsWith("com", StringComparison.Ordinal) || stem.StartsWith("lpt", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3]));
    }
}
