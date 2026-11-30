namespace AetheriumForge.Core.Jobs;

/// <summary>
/// What to import from a <c>TextureGapUpscale</c> prototype folder (IMPLEMENTATION_GUIDE §12, "Import").
/// </summary>
/// <param name="PrototypeFolder">
/// The prototype root (holding <c>mod\textures\...</c> and <c>failed.txt</c>), or its <c>mod</c> folder.
/// </param>
/// <param name="Force">Replace the output of jobs that are already <see cref="JobState.Done"/>.</param>
/// <param name="DryRun">Only report what would happen: nothing is written to the project.</param>
public sealed record PrototypeImportRequest(string PrototypeFolder, bool Force = false, bool DryRun = false);

/// <summary>How an imported texture reached the project's output folder.</summary>
public enum PrototypePlacement
{
    /// <summary>A hard link to the prototype file (same volume): no extra disk space.</summary>
    HardLink,

    /// <summary>A full copy (different volume, or the file system refused the link).</summary>
    Copy,
}

/// <summary>Where a reported entry came from.</summary>
public enum PrototypeEntrySource
{
    /// <summary>A finished DDS under <c>mod\textures</c>.</summary>
    Texture,

    /// <summary>A line of <c>failed.txt</c>.</summary>
    FailedList,
}

/// <summary>Why a prototype entry was not imported.</summary>
public enum PrototypeSkipReason
{
    /// <summary>The project has no job with this path.</summary>
    UnknownPath,

    /// <summary>The job is already <see cref="JobState.Done"/> (use force to replace a texture).</summary>
    AlreadyDone,

    /// <summary>The job is <see cref="JobState.Skipped"/> by the project's rules or rescan.</summary>
    NotUpscaled,

    /// <summary>The job is being processed right now.</summary>
    Running,

    /// <summary>The job has already failed in this project (failed.txt entries only).</summary>
    AlreadyFailed,

    /// <summary>The DDS is not BC7.</summary>
    WrongFormat,

    /// <summary>The DDS size does not match the job's target size.</summary>
    WrongSize,

    /// <summary>The file could not be read or is not a valid DDS.</summary>
    Unreadable,

    /// <summary>The job changed state between the check and the save.</summary>
    StateChanged,
}

/// <summary>A texture that was (or, in a dry run, would be) imported as <see cref="JobState.Done"/>.</summary>
/// <param name="Path">Canonical game path.</param>
/// <param name="Placement">Hard link or copy; in a dry run, the expected method.</param>
public sealed record PrototypeImportedTexture(string Path, PrototypePlacement Placement);

/// <summary>A prototype entry that was not imported.</summary>
/// <param name="Path">Canonical game path.</param>
/// <param name="Source">Where the entry came from.</param>
/// <param name="Reason">Why it was skipped.</param>
/// <param name="Detail">A human-readable detail (for example the size found), or <see langword="null"/>.</param>
public sealed record PrototypeSkippedEntry(string Path, PrototypeEntrySource Source, PrototypeSkipReason Reason, string? Detail);

/// <summary>The stage of a running import.</summary>
public enum PrototypeImportStage
{
    /// <summary>Reading DDS headers and matching them to jobs.</summary>
    Checking,

    /// <summary>Linking or copying textures into the output folder and saving each batch.</summary>
    Importing,

    /// <summary>Saving the failed.txt entries.</summary>
    SavingFailed,
}

/// <summary>Progress of an import.</summary>
/// <param name="Stage">The current stage.</param>
/// <param name="Completed">Entries handled in this stage.</param>
/// <param name="Total">Entries in this stage.</param>
public readonly record struct PrototypeImportProgress(PrototypeImportStage Stage, int Completed, int Total)
{
    /// <summary>Gets the fraction done in this stage, 0–1.</summary>
    public double Fraction => Total <= 0 ? 1 : Math.Clamp((double)Completed / Total, 0, 1);
}

/// <summary>The outcome of an import or dry run.</summary>
/// <param name="ModFolder">The prototype's <c>mod</c> folder that was read.</param>
/// <param name="FailedListPath">The <c>failed.txt</c> that was read, or <see langword="null"/> when there is none.</param>
/// <param name="DryRun">Whether nothing was written.</param>
/// <param name="Force">Whether finished jobs were replaced.</param>
/// <param name="Cancelled">Whether the import was cancelled; batches saved before the cancel are kept.</param>
/// <param name="Imported">Textures imported as Done (in a dry run: that would be).</param>
/// <param name="MarkedFailed">failed.txt paths marked Failed (in a dry run: that would be).</param>
/// <param name="Skipped">Entries that were not imported, with the reason.</param>
/// <param name="ReportPath">The summary report written to the project's log folder, or <see langword="null"/> for a dry run.</param>
public sealed record PrototypeImportReport(
    string ModFolder,
    string? FailedListPath,
    bool DryRun,
    bool Force,
    bool Cancelled,
    IReadOnlyList<PrototypeImportedTexture> Imported,
    IReadOnlyList<string> MarkedFailed,
    IReadOnlyList<PrototypeSkippedEntry> Skipped,
    string? ReportPath)
{
    /// <summary>Gets the number of imported textures that are hard links.</summary>
    public int LinkedCount => Imported.Count(t => t.Placement == PrototypePlacement.HardLink);

    /// <summary>Gets the number of imported textures that are copies.</summary>
    public int CopiedCount => Imported.Count(t => t.Placement == PrototypePlacement.Copy);

    /// <summary>Gets the skipped entries counted by reason.</summary>
    public IReadOnlyDictionary<PrototypeSkipReason, int> SkippedByReason =>
        Skipped.GroupBy(s => s.Reason).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
}

/// <summary>
/// Imports the finished textures and the failure list of the <c>TextureGapUpscale</c> prototype into a project (IMPLEMENTATION_GUIDE §12).
/// </summary>
/// <remarks>The importer does not take the <see cref="Concurrency.ProjectLock"/>: the caller must hold it.</remarks>
public interface IPrototypeImporter
{
    /// <summary>Imports (or, with <see cref="PrototypeImportRequest.DryRun"/>, only checks) a prototype folder.</summary>
    /// <param name="store">The project's job store.</param>
    /// <param name="project">The project layout.</param>
    /// <param name="request">What to import.</param>
    /// <param name="progress">Optional progress.</param>
    /// <param name="cancellationToken">Cancels the import between files; saved batches stay, the current batch is rolled back.</param>
    /// <returns>The report; <see cref="PrototypeImportReport.Cancelled"/> tells whether it stopped early.</returns>
    Task<PrototypeImportReport> ImportAsync(
        JobStore store,
        Projects.ProjectLayout project,
        PrototypeImportRequest request,
        IProgress<PrototypeImportProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
