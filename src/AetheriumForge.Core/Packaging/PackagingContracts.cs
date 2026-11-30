namespace AetheriumForge.Core.Packaging;

/// <summary>
/// One file to store in a BSA archive (IMPLEMENTATION_GUIDE §6).
/// </summary>
/// <param name="ArchivePath">Canonical path inside the archive, for example <c>textures\clutter\bucket01.dds</c> (lowercase, backslashes).</param>
/// <param name="SourcePath">Absolute path of the finished file on disk.</param>
/// <param name="Length">Source file length in bytes; used for planning and progress.</param>
public sealed record ArchiveFile(string ArchivePath, string SourcePath, long Length);

/// <summary>
/// Progress of one archive write.
/// </summary>
/// <param name="FilesWritten">Files written so far.</param>
/// <param name="FileCount">Total files in the archive.</param>
/// <param name="BytesRead">Source bytes consumed so far.</param>
public readonly record struct ArchiveWriteProgress(int FilesWritten, int FileCount, long BytesRead);

/// <summary>
/// Result of one archive write.
/// </summary>
/// <param name="Path">The written archive.</param>
/// <param name="FileCount">Files stored.</param>
/// <param name="ArchiveLength">Archive size on disk in bytes.</param>
/// <param name="Validated">Whether the post-write validation (reopen with <c>BsaReader</c> and byte-compare a sample) passed.</param>
public sealed record ArchiveWriteResult(string Path, int FileCount, long ArchiveLength, bool Validated);

/// <summary>
/// Writes Skyrim SE version 105 texture archives (IMPLEMENTATION_GUIDE §6, "Writer rules").
/// </summary>
public interface IBsaArchiveWriter
{
    /// <summary>
    /// Writes <paramref name="files"/> into a new archive at <paramref name="archivePath"/> and validates it by reopening it.
    /// The archive is written to a temporary name and moved into place only after validation passes.
    /// </summary>
    /// <param name="archivePath">Destination <c>.bsa</c> path; an existing file is replaced.</param>
    /// <param name="files">Files to store; paths must be unique.</param>
    /// <param name="progress">Optional progress sink.</param>
    /// <param name="cancellationToken">Cancels the write; a partial archive is deleted.</param>
    /// <returns>The write result.</returns>
    Task<ArchiveWriteResult> WriteAsync(string archivePath, IReadOnlyList<ArchiveFile> files, IProgress<ArchiveWriteProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Header values of an ESL-flagged, record-less plugin (IMPLEMENTATION_GUIDE §7).
/// </summary>
/// <param name="Author">CNAM author, for example <c>Aetherium Forge</c>.</param>
/// <param name="Description">SNAM description (models, date, texture count, "fills gaps only").</param>
public sealed record PluginHeader(string Author, string Description);

/// <summary>
/// Writes the ESL-flagged ESP that makes the game load its archives (IMPLEMENTATION_GUIDE §7).
/// </summary>
public interface IPluginWriter
{
    /// <summary>
    /// Writes a TES4-only plugin to <paramref name="pluginPath"/>, replacing any existing file.
    /// </summary>
    /// <param name="pluginPath">Destination <c>.esp</c> path.</param>
    /// <param name="header">Author and description.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the file is written.</returns>
    Task WriteAsync(string pluginPath, PluginHeader header, CancellationToken cancellationToken);
}

/// <summary>
/// One plugin and its archives in a package plan (IMPLEMENTATION_GUIDE §13 step 1).
/// </summary>
/// <param name="PluginName">For example <c>AetheriumForge - Textures 01.esp</c>.</param>
/// <param name="Archives">One or two archives: <c>AetheriumForge - Textures 01.bsa</c> and <c>AetheriumForge - Textures 01 - Textures.bsa</c>.</param>
public sealed record PlannedPlugin(string PluginName, IReadOnlyList<PlannedArchive> Archives);

/// <summary>
/// One archive in a package plan.
/// </summary>
/// <param name="ArchiveName">Archive file name.</param>
/// <param name="Files">Files in path order.</param>
/// <param name="TotalBytes">Sum of the source lengths.</param>
public sealed record PlannedArchive(string ArchiveName, IReadOnlyList<ArchiveFile> Files, long TotalBytes);

/// <summary>
/// What a package build will produce, computed before anything is written.
/// </summary>
/// <param name="Plugins">Plugins with their archives.</param>
/// <param name="TextureCount">Finished textures included.</param>
/// <param name="TotalBytes">Sum of all source lengths.</param>
/// <param name="OutputZipPath">The zip that the build writes into the project folder.</param>
/// <param name="FreeBytesAtOutput">Free space on the output drive when the plan was made.</param>
/// <param name="Warnings">Human-readable warnings (for example low disk space, or no finished textures).</param>
public sealed record PackagePlan(IReadOnlyList<PlannedPlugin> Plugins, int TextureCount, long TotalBytes, string OutputZipPath, long FreeBytesAtOutput, IReadOnlyList<string> Warnings);

/// <summary>
/// Package build steps, in order (IMPLEMENTATION_GUIDE §13).
/// </summary>
public enum PackageStep
{
    /// <summary>Planning archives.</summary>
    Planning,

    /// <summary>Writing and validating archives.</summary>
    Archives,

    /// <summary>Writing plugins.</summary>
    Plugins,

    /// <summary>Writing FOMOD metadata and the readme.</summary>
    Metadata,

    /// <summary>Writing the zip.</summary>
    Zip,

    /// <summary>Finished.</summary>
    Done,
}

/// <summary>
/// Progress of a package build.
/// </summary>
/// <param name="Step">Current step.</param>
/// <param name="Fraction">Overall progress from 0 to 1.</param>
/// <param name="Detail">Short text for the current item, for example an archive name.</param>
public readonly record struct PackageProgress(PackageStep Step, double Fraction, string Detail);

/// <summary>
/// Result of a package build.
/// </summary>
/// <param name="ZipPath">The written zip.</param>
/// <param name="ZipLength">Zip size in bytes.</param>
/// <param name="Plugins">Plugin file names written.</param>
/// <param name="Archives">Archive results.</param>
/// <param name="Elapsed">Build duration.</param>
public sealed record PackageResult(string ZipPath, long ZipLength, IReadOnlyList<string> Plugins, IReadOnlyList<ArchiveWriteResult> Archives, TimeSpan Elapsed);

/// <summary>
/// Options for a package build.
/// </summary>
/// <param name="ModName">Mod name used for FOMOD <c>Name</c> and the zip file name; defaults to <c>Aetherium Forge Textures</c>.</param>
/// <param name="Version">FOMOD version, for example <c>1.0.0</c>.</param>
/// <param name="MaxArchiveBytes">Fill limit per archive; defaults to about 1.9 GB.</param>
public sealed record PackageOptions(string ModName = "Aetherium Forge Textures", string Version = "1.0.0", long MaxArchiveBytes = PackageOptions.DefaultMaxArchiveBytes)
{
    /// <summary>The default fill limit per archive (1.9 GiB).</summary>
    public const long DefaultMaxArchiveBytes = 1_900L * 1024 * 1024;
}

/// <summary>
/// Plans and builds the installable mod from the finished textures of a project (IMPLEMENTATION_GUIDE §13).
/// </summary>
public interface IPackageBuilder
{
    /// <summary>
    /// Plans the package from the project's Done jobs without writing anything.
    /// </summary>
    /// <param name="projectRoot">The project folder.</param>
    /// <param name="options">Build options.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plan.</returns>
    Task<PackagePlan> PlanAsync(string projectRoot, PackageOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// Builds the package described by <paramref name="plan"/>: archives, plugins, FOMOD metadata, readme and zip.
    /// Intermediate files go to a staging folder that is removed afterwards; a cancelled or failed build leaves no partial zip.
    /// </summary>
    /// <param name="projectRoot">The project folder.</param>
    /// <param name="plan">A plan from <see cref="PlanAsync"/>.</param>
    /// <param name="options">Build options.</param>
    /// <param name="progress">Optional progress sink.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    Task<PackageResult> BuildAsync(string projectRoot, PackagePlan plan, PackageOptions options, IProgress<PackageProgress>? progress, CancellationToken cancellationToken);
}
