using System.Globalization;
using System.Text;
using AetheriumForge.Core.Common;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;
using AetheriumForge.Core.Textures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Jobs;

/// <summary>
/// Imports the <c>TextureGapUpscale</c> prototype's finished textures (<c>mod\textures\...\*.dds</c>) as <see cref="JobState.Done"/> and its
/// <c>failed.txt</c> as <see cref="JobState.Failed"/> (IMPLEMENTATION_GUIDE §12, "Import").
/// </summary>
/// <remarks>
/// <para>
/// A texture is imported only when the project has a <see cref="JobState.Queued"/> or <see cref="JobState.Failed"/> job with the same canonical
/// path (or a <see cref="JobState.Done"/> one with <see cref="PrototypeImportRequest.Force"/>), and its DDS header is BC7 at the job's target size
/// (the larger side equals the job's target, the other side follows the source aspect ratio within one pixel). Everything else is reported with a reason.
/// </para>
/// <para>
/// Each texture is placed exactly where the pipeline writes it (<c>output\&lt;path&gt;</c>), as a hard link to the prototype file when both are on the
/// same volume, else as a copy, so the project never depends on the prototype folder. Files are staged in <c>output\.aetherium-tmp</c> first; a batch
/// is moved into place and saved in one transaction only after all its files are staged, so a cancel discards at most the current, unsaved batch.
/// </para>
/// </remarks>
public sealed partial class PrototypeImporter : IPrototypeImporter
{
    /// <summary>The error recorded on jobs listed in the prototype's <c>failed.txt</c>.</summary>
    public const string FailedError = "Failed in the prototype (imported from prototype)";

    /// <summary>The prototype's failure list file name.</summary>
    public const string FailedListFileName = "failed.txt";

    /// <summary>The prototype's output folder name.</summary>
    public const string ModFolderName = "mod";

    /// <summary>Textures staged and saved per transaction.</summary>
    public const int DefaultBatchSize = 64;

    private const string Bc7FormatName = "BC7_UNORM";

    private readonly Func<string, string, bool> _tryHardLink;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly int _batchSize;

    /// <summary>Initializes a new instance of the <see cref="PrototypeImporter"/> class.</summary>
    /// <param name="timeProvider">Clock for the report name; <see langword="null"/> uses the system clock.</param>
    /// <param name="logger">Logger; <see langword="null"/> disables logging.</param>
    public PrototypeImporter(TimeProvider? timeProvider = null, ILogger<PrototypeImporter>? logger = null)
        : this(HardLink.TryCreate, timeProvider, logger, DefaultBatchSize)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PrototypeImporter"/> class with a replaceable hard-link function (tests).</summary>
    /// <param name="tryHardLink">Creates a hard link (link path, existing path); returns <see langword="false"/> when refused.</param>
    /// <param name="timeProvider">Clock; <see langword="null"/> uses the system clock.</param>
    /// <param name="logger">Logger; <see langword="null"/> disables logging.</param>
    /// <param name="batchSize">Textures per transaction.</param>
    internal PrototypeImporter(Func<string, string, bool> tryHardLink, TimeProvider? timeProvider, ILogger? logger, int batchSize)
    {
        ArgumentNullException.ThrowIfNull(tryHardLink);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        _tryHardLink = tryHardLink;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        _batchSize = batchSize;
    }

    /// <summary>
    /// Finds the prototype's <c>mod</c> folder and <c>failed.txt</c>. <paramref name="folder"/> may be the prototype root or its <c>mod</c> folder.
    /// </summary>
    /// <param name="folder">The folder the user picked.</param>
    /// <returns>The full path of the folder that holds <c>textures</c>, and of <c>failed.txt</c> when it exists.</returns>
    /// <exception cref="DirectoryNotFoundException">Neither <c>&lt;folder&gt;\mod\textures</c> nor <c>&lt;folder&gt;\textures</c> exists.</exception>
    public static (string ModFolder, string? FailedList) Locate(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string modFolder;
        if (Directory.Exists(Path.Combine(root, ModFolderName, "textures")))
        {
            modFolder = Path.Combine(root, ModFolderName);
        }
        else if (Directory.Exists(Path.Combine(root, "textures")))
        {
            modFolder = root;
        }
        else
        {
            throw new DirectoryNotFoundException($"'{root}' is not a prototype folder: neither mod\\textures nor textures exists in it.");
        }

        string?[] candidates = [Path.Combine(root, FailedListFileName), Path.GetDirectoryName(modFolder) is { } parent ? Path.Combine(parent, FailedListFileName) : null];
        return (modFolder, candidates.FirstOrDefault(File.Exists));
    }

    /// <summary>Parses <c>failed.txt</c>: one game path per line; blank lines are ignored and paths are normalised (<see cref="GamePath.Normalize"/>).</summary>
    /// <param name="lines">The file's lines.</param>
    /// <returns>The distinct canonical paths, in file order.</returns>
    public static IReadOnlyList<string> ParseFailedList(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var seen = new HashSet<string>(GamePath.Comparer);
        var paths = new List<string>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var path = GamePath.Normalize(line);
            if (path.Length > 0 && seen.Add(path))
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    /// <summary>
    /// Checks a DDS header against a job: BC7, the larger side equal to the job's target and the other side within one pixel of the source aspect ratio.
    /// </summary>
    /// <param name="header">The header of the prototype texture.</param>
    /// <param name="job">The project job.</param>
    /// <returns><see langword="null"/> when compatible; otherwise the reason and a detail text.</returns>
    public static (PrototypeSkipReason Reason, string Detail)? CheckCompatibility(DdsHeader header, JobRecord job)
    {
        ArgumentNullException.ThrowIfNull(job);

        if (!string.Equals(header.FormatName, Bc7FormatName, StringComparison.Ordinal))
        {
            return (PrototypeSkipReason.WrongFormat, $"BC7 expected, found {header.FormatName}");
        }

        if (job.SourceWidth <= 0 || job.SourceHeight <= 0 || job.Target <= 0)
        {
            return (PrototypeSkipReason.WrongSize, "the job has no usable source size or target");
        }

        var (width, height) = FitToMax(job.SourceWidth, job.SourceHeight, job.Target);
        if (header.MaxDimension != job.Target || Math.Abs(header.Width - width) > 1 || Math.Abs(header.Height - height) > 1)
        {
            return (PrototypeSkipReason.WrongSize, string.Create(CultureInfo.InvariantCulture, $"{width}×{height} expected, found {header.Width}×{header.Height}"));
        }

        return null;
    }

    /// <inheritdoc/>
    public async Task<PrototypeImportReport> ImportAsync(
        JobStore store,
        ProjectLayout project,
        PrototypeImportRequest request,
        IProgress<PrototypeImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(request);

        var (modFolder, failedList) = Locate(request.PrototypeFolder);
        if (Overlaps(modFolder, project.Root))
        {
            throw new ArgumentException($"The prototype folder '{modFolder}' and the project '{project.Root}' must not contain each other.", nameof(request));
        }

        LogStarting(modFolder, project.Root, request.DryRun, request.Force);
        var skipped = new List<PrototypeSkippedEntry>();
        var imported = new List<PrototypeImportedTexture>();
        var markedFailed = new List<string>();

        var jobs = new Dictionary<string, JobRecord>(GamePath.Comparer);
        await foreach (var job in store.GetJobsAsync(ct: cancellationToken).ConfigureAwait(false))
        {
            jobs[job.Path] = job;
        }

        var files = EnumerateTextures(modFolder);
        var (candidates, cancelled) = CheckTextures(files, modFolder, jobs, request.Force, skipped, progress, cancellationToken);
        var failedCandidates = cancelled ? [] : CheckFailedList(failedList, files.Keys, jobs, skipped);

        if (request.DryRun || cancelled)
        {
            if (request.DryRun)
            {
                var predicted = SameVolume(modFolder, project.OutputRoot) ? PrototypePlacement.HardLink : PrototypePlacement.Copy;
                imported.AddRange(candidates.Select(c => new PrototypeImportedTexture(c.Path, predicted)));
                markedFailed.AddRange(failedCandidates);
            }

            return await FinishAsync(project, modFolder, failedList, request, cancelled, imported, markedFailed, skipped).ConfigureAwait(false);
        }

        cancelled = await ImportTexturesAsync(store, project, candidates, request.Force, imported, skipped, progress, cancellationToken).ConfigureAwait(false);
        if (!cancelled && failedCandidates.Count > 0)
        {
            progress?.Report(new PrototypeImportProgress(PrototypeImportStage.SavingFailed, 0, failedCandidates.Count));
            try
            {
                var (_, failed) = await store.ApplyPrototypeImportAsync([], failedCandidates, FailedError, replaceDone: false, ct: cancellationToken).ConfigureAwait(false);
                markedFailed.AddRange(failedCandidates.Where(failed.Contains));
                skipped.AddRange(failedCandidates.Where(p => !failed.Contains(p))
                    .Select(p => new PrototypeSkippedEntry(p, PrototypeEntrySource.FailedList, PrototypeSkipReason.StateChanged, null)));
                progress?.Report(new PrototypeImportProgress(PrototypeImportStage.SavingFailed, failedCandidates.Count, failedCandidates.Count));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
            }
        }

        return await FinishAsync(project, modFolder, failedList, request, cancelled, imported, markedFailed, skipped).ConfigureAwait(false);
    }

    /// <summary>Formats a report as the text written to the log folder (and printed by the CLI).</summary>
    /// <param name="report">The report.</param>
    /// <returns>The summary text.</returns>
    public static string FormatSummary(PrototypeImportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = new StringBuilder();
        var verb = report.DryRun ? "Would import" : "Imported";
        text.AppendLine(CultureInfo.InvariantCulture, $"Prototype: {report.ModFolder}");
        text.AppendLine(CultureInfo.InvariantCulture, $"failed.txt: {report.FailedListPath ?? "(none)"}");
        if (report.Cancelled)
        {
            text.AppendLine("Cancelled: batches saved before the cancel are kept.");
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"{verb}: {report.Imported.Count:N0} textures as Done ({report.LinkedCount:N0} hard-linked, {report.CopiedCount:N0} copied)");
        text.AppendLine(CultureInfo.InvariantCulture, $"{verb}: {report.MarkedFailed.Count:N0} failed.txt entries as Failed");
        text.AppendLine(CultureInfo.InvariantCulture, $"Skipped: {report.Skipped.Count:N0}");
        foreach (var (reason, count) in report.SkippedByReason)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {DescribeReason(reason)}: {count:N0}");
        }

        if (report.Skipped.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Skipped entries:");
            foreach (var entry in report.Skipped)
            {
                var detail = entry.Detail is null ? string.Empty : $" ({entry.Detail})";
                text.AppendLine(CultureInfo.InvariantCulture, $"  [{entry.Source}] {entry.Path}: {DescribeReason(entry.Reason)}{detail}");
            }
        }

        return text.ToString();
    }

    /// <summary>Describes a skip reason in a few words.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>The description.</returns>
    public static string DescribeReason(PrototypeSkipReason reason) => reason switch
    {
        PrototypeSkipReason.UnknownPath => "not a job in this project",
        PrototypeSkipReason.AlreadyDone => "already done (use force to replace)",
        PrototypeSkipReason.NotUpscaled => "skipped by the project's rules",
        PrototypeSkipReason.Running => "being processed",
        PrototypeSkipReason.AlreadyFailed => "already failed in this project",
        PrototypeSkipReason.WrongFormat => "not BC7",
        PrototypeSkipReason.WrongSize => "wrong size",
        PrototypeSkipReason.Unreadable => "unreadable",
        PrototypeSkipReason.StateChanged => "job changed during the import",
        _ => reason.ToString(),
    };

    private static (int Width, int Height) FitToMax(int width, int height, int target) =>
        width >= height
            ? (target, Math.Max(1, (int)Math.Round((double)height * target / width)))
            : (Math.Max(1, (int)Math.Round((double)width * target / height)), target);

    /// <summary>Gets the smallest length of a BC7 DDS with this header: the DX10 header plus 16 bytes per 4×4 block on every mip level.</summary>
    /// <param name="header">The header.</param>
    /// <returns>The length in bytes.</returns>
    internal static long ExpectedBc7Length(DdsHeader header)
    {
        long total = DdsHeader.MinimumLength;
        int width = header.Width;
        int height = header.Height;
        for (var level = 0; level < header.MipCount; level++)
        {
            total += (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * 16;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }

        return total;
    }

    private static bool Overlaps(string a, string b)
    {
        static string WithSeparator(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;

        var first = WithSeparator(a);
        var second = WithSeparator(b);
        return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) || second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Lists the DDS files under <c>&lt;mod&gt;\textures</c>, keyed by canonical game path.</summary>
    private static SortedDictionary<string, string> EnumerateTextures(string modFolder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = false };
        var files = new SortedDictionary<string, string>(GamePath.Comparer);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(modFolder, "textures"), "*.dds", options))
        {
            files[GamePath.Normalize(Path.GetRelativePath(modFolder, file))] = file;
        }

        return files;
    }

    private static PrototypeSkipReason? StateBlocks(JobRecord job, bool force) => job.State switch
    {
        JobState.Running => PrototypeSkipReason.Running,
        JobState.Skipped => PrototypeSkipReason.NotUpscaled,
        JobState.Done when !force => PrototypeSkipReason.AlreadyDone,
        _ => null,
    };

    private static (PrototypeSkipReason Reason, string? Detail)? CheckFile(string file, JobRecord job)
    {
        var buffer = new byte[DdsHeader.MinimumLength];
        int read;
        long length;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = stream.Length;
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (PrototypeSkipReason.Unreadable, ex.Message);
        }

        if (!DdsHeader.TryParse(buffer.AsSpan(0, read), out var header))
        {
            return (PrototypeSkipReason.Unreadable, "not a valid DDS header");
        }

        if (CheckCompatibility(header, job) is { } problem)
        {
            return (problem.Reason, problem.Detail);
        }

        // A header alone does not prove a finished file: the prototype may still be writing it.
        var expected = ExpectedBc7Length(header);
        return length < expected
            ? (PrototypeSkipReason.Unreadable, string.Create(CultureInfo.InvariantCulture, $"file is {length:N0} bytes, its header needs {expected:N0} (still being written?)"))
            : null;
    }

    private static List<string> CheckFailedList(string? failedList, IEnumerable<string> texturePaths, Dictionary<string, JobRecord> jobs, List<PrototypeSkippedEntry> skipped)
    {
        var candidates = new List<string>();
        if (failedList is null)
        {
            return candidates;
        }

        // A finished DDS wins over a stale failure line (the prototype retried after failed.txt was cleared).
        var finished = new HashSet<string>(texturePaths, GamePath.Comparer);
        foreach (var path in ParseFailedList(File.ReadLines(failedList)))
        {
            if (finished.Contains(path))
            {
                continue;
            }

            PrototypeSkipReason? reason = !jobs.TryGetValue(path, out var job)
                ? PrototypeSkipReason.UnknownPath
                : job.State switch
                {
                    JobState.Queued => null,
                    JobState.Failed => PrototypeSkipReason.AlreadyFailed,
                    JobState.Done => PrototypeSkipReason.AlreadyDone,
                    _ => StateBlocks(job, force: false),
                };
            if (reason is { } blocked)
            {
                skipped.Add(new PrototypeSkippedEntry(path, PrototypeEntrySource.FailedList, blocked, null));
            }
            else
            {
                candidates.Add(path);
            }
        }

        return candidates;
    }

    private (List<(string Path, string File)> Candidates, bool Cancelled) CheckTextures(
        SortedDictionary<string, string> files,
        string modFolder,
        Dictionary<string, JobRecord> jobs,
        bool force,
        List<PrototypeSkippedEntry> skipped,
        IProgress<PrototypeImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var candidates = new List<(string Path, string File)>();
        var checkedCount = 0;
        foreach (var (path, file) in files)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return (candidates, true);
            }

            (PrototypeSkipReason Reason, string? Detail)? problem = !jobs.TryGetValue(path, out var job)
                ? (PrototypeSkipReason.UnknownPath, null)
                : StateBlocks(job, force) is { } blocked ? (blocked, null) : CheckFile(file, job);
            if (problem is { } skip)
            {
                skipped.Add(new PrototypeSkippedEntry(path, PrototypeEntrySource.Texture, skip.Reason, skip.Detail));
            }
            else
            {
                candidates.Add((path, file));
            }

            progress?.Report(new PrototypeImportProgress(PrototypeImportStage.Checking, ++checkedCount, files.Count));
        }

        LogChecked(files.Count, candidates.Count, modFolder);
        return (candidates, false);
    }

    private async Task<bool> ImportTexturesAsync(
        JobStore store,
        ProjectLayout project,
        List<(string Path, string File)> candidates,
        bool force,
        List<PrototypeImportedTexture> imported,
        List<PrototypeSkippedEntry> skipped,
        IProgress<PrototypeImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return false;
        }

        var outputRoot = Path.GetFullPath(project.OutputRoot);
        var staging = Path.Combine(outputRoot, TextureProcessor.StagingFolderName, $"import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var handled = 0;
        try
        {
            foreach (var batch in candidates.Chunk(_batchSize))
            {
                var staged = new List<(string Path, string Staged, PrototypePlacement Placement)>(batch.Length);
                foreach (var (path, file) in batch)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        // Nothing of this batch is in place or saved yet: discard what was staged.
                        LogCancelled(imported.Count);
                        return true;
                    }

                    var stagedPath = Path.Combine(staging, $"{staged.Count.ToString(CultureInfo.InvariantCulture)}.dds");
                    try
                    {
                        staged.Add((path, stagedPath, Place(file, stagedPath)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped.Add(new PrototypeSkippedEntry(path, PrototypeEntrySource.Texture, PrototypeSkipReason.Unreadable, ex.Message));
                    }

                    progress?.Report(new PrototypeImportProgress(PrototypeImportStage.Importing, ++handled, candidates.Count));
                }

                // Commit point: the batch is staged. Move it into place and save it without honouring the token, so the files and the database agree.
                await CommitBatchAsync(store, outputRoot, staging, staged, force, imported, skipped).ConfigureAwait(false);
            }
        }
        finally
        {
            TryDeleteFolder(staging);
        }

        var linked = imported.Count(t => t.Placement == PrototypePlacement.HardLink);
        LogImported(imported.Count, linked);

        return false;
    }

    /// <summary>
    /// Saves one staged batch: the rows change first, inside the transaction; then only the files of the rows that changed are moved into place
    /// (existing outputs are kept as backups) before the commit. A failed move or commit restores every output, so files and rows always agree.
    /// </summary>
    private static async Task CommitBatchAsync(
        JobStore store,
        string outputRoot,
        string staging,
        List<(string Path, string Staged, PrototypePlacement Placement)> staged,
        bool force,
        List<PrototypeImportedTexture> imported,
        List<PrototypeSkippedEntry> skipped)
    {
        var byPath = staged.ToDictionary(s => s.Path, GamePath.Comparer);
        var (done, _) = await store.ApplyPrototypeImportAsync(
            [.. byPath.Keys],
            [],
            FailedError,
            force,
            changed => MoveIntoPlace(changed, byPath, outputRoot, staging),
            CancellationToken.None).ConfigureAwait(false);
        foreach (var (path, _, placement) in staged)
        {
            if (done.Contains(path))
            {
                imported.Add(new PrototypeImportedTexture(path, placement));
            }
            else
            {
                skipped.Add(new PrototypeSkippedEntry(path, PrototypeEntrySource.Texture, PrototypeSkipReason.StateChanged, null));
            }
        }
    }

    /// <summary>Moves the staged files of <paramref name="changed"/> into place; returns an action that puts the previous outputs back.</summary>
    private static Action MoveIntoPlace(
        IReadOnlySet<string> changed,
        Dictionary<string, (string Path, string Staged, PrototypePlacement Placement)> byPath,
        string outputRoot,
        string staging)
    {
        var moved = new List<(string Destination, string? Backup)>(changed.Count);
        void Undo()
        {
            for (var i = moved.Count - 1; i >= 0; i--)
            {
                var (destination, backup) = moved[i];
                File.Delete(destination);
                if (backup is not null)
                {
                    File.Move(backup, destination);
                }
            }
        }

        try
        {
            foreach (var path in changed)
            {
                var destination = Path.GetFullPath(Path.Combine(outputRoot, path));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string? backup = null;
                if (File.Exists(destination))
                {
                    backup = Path.Combine(staging, $"backup-{moved.Count.ToString(CultureInfo.InvariantCulture)}.dds");
                    File.Move(destination, backup);
                }

                moved.Add((destination, backup));
                File.Move(byPath[path].Staged, destination);
            }
        }
        catch
        {
            Undo();
            throw;
        }

        return Undo;
    }

    private PrototypePlacement Place(string source, string stagedPath)
    {
        if (_tryHardLink(stagedPath, source))
        {
            return PrototypePlacement.HardLink;
        }

        File.Copy(source, stagedPath, overwrite: true);
        return PrototypePlacement.Copy;
    }

    private void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The pipeline wipes the staging folder at the start of every run, so a leftover is harmless.
            LogStagingNotDeleted(folder, ex);
        }
    }

    private async Task<PrototypeImportReport> FinishAsync(
        ProjectLayout project,
        string modFolder,
        string? failedList,
        PrototypeImportRequest request,
        bool cancelled,
        List<PrototypeImportedTexture> imported,
        List<string> markedFailed,
        List<PrototypeSkippedEntry> skipped)
    {
        var report = new PrototypeImportReport(modFolder, failedList, request.DryRun, request.Force, cancelled, imported, markedFailed, skipped, null);
        if (request.DryRun)
        {
            return report;
        }

        var reportPath = Path.Combine(project.LogsFolder, string.Create(CultureInfo.InvariantCulture, $"prototype-import-{_timeProvider.GetLocalNow():yyyyMMdd-HHmmss}.txt"));
        report = report with { ReportPath = reportPath };
        try
        {
            Directory.CreateDirectory(project.LogsFolder);
            await File.WriteAllTextAsync(reportPath, FormatSummary(report), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogReportNotWritten(reportPath, ex);
            report = report with { ReportPath = null };
        }

        return report;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Prototype import from {ModFolder} into {Project} (dry run: {DryRun}, force: {Force})")]
    private partial void LogStarting(string modFolder, string project, bool dryRun, bool force);

    [LoggerMessage(Level = LogLevel.Information, Message = "Checked {Files} prototype textures in {ModFolder}: {Candidates} can be imported")]
    private partial void LogChecked(int files, int candidates, string modFolder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Imported {Count} prototype textures ({Linked} hard-linked)")]
    private partial void LogImported(int count, int linked);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prototype import cancelled; {Count} textures from saved batches are kept")]
    private partial void LogCancelled(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the import staging folder {Folder}")]
    private partial void LogStagingNotDeleted(string folder, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not write the import report {Path}")]
    private partial void LogReportNotWritten(string path, Exception exception);
}
