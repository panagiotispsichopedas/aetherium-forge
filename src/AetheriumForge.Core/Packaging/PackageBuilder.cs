using System.Globalization;
using System.IO.Compression;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Projects;
using AetheriumForge.Core.Rules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Packaging;

/// <summary>
/// Plans and builds the installable mod from a project's finished textures (IMPLEMENTATION_GUIDE §13): archives through
/// <see cref="IBsaArchiveWriter"/>, plugins through <see cref="IPluginWriter"/>, <c>fomod\info.xml</c>, the readme, and one zip in the
/// project folder.
/// </summary>
/// <remarks>
/// The builder does not take the project lock (<see cref="Concurrency.ProjectLock"/>): the desktop app already holds it while a project
/// is open, and the CLI takes it before calling the builder.
/// </remarks>
public sealed partial class PackageBuilder : IPackageBuilder
{
    /// <summary>How many example paths a warning lists.</summary>
    public const int WarningExamples = 5;

    private const int CopyBufferSize = 1024 * 1024;

    // Overall progress weights: archives dominate (read + compress every texture), the zip copies the archives once more.
    private const double ArchivesWeight = 0.55;
    private const double PluginsWeight = 0.02;
    private const double MetadataWeight = 0.01;
    private const double ZipStart = ArchivesWeight + PluginsWeight + MetadataWeight;
    private const double ZipWeight = 1.0 - ZipStart;

    private readonly IBsaArchiveWriter _archiveWriter;
    private readonly IPluginWriter _pluginWriter;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, long?> _freeSpace;
    private readonly ILogger<PackageBuilder> _logger;

    /// <summary>Initializes a new instance of the <see cref="PackageBuilder"/> class.</summary>
    /// <param name="archiveWriter">Writes the BSA archives.</param>
    /// <param name="pluginWriter">Writes the ESL-flagged plugins.</param>
    /// <param name="timeProvider">Clock for the build date and duration; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    /// <param name="freeSpace">Returns the free bytes of the volume holding a folder, or <see langword="null"/> when unknown; reads
    /// <see cref="DriveInfo"/> when <see langword="null"/>.</param>
    /// <param name="logger">Logger; a null logger when <see langword="null"/>.</param>
    public PackageBuilder(
        IBsaArchiveWriter archiveWriter,
        IPluginWriter pluginWriter,
        TimeProvider? timeProvider = null,
        Func<string, long?>? freeSpace = null,
        ILogger<PackageBuilder>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(archiveWriter);
        ArgumentNullException.ThrowIfNull(pluginWriter);

        _archiveWriter = archiveWriter;
        _pluginWriter = pluginWriter;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _freeSpace = freeSpace ?? ReadFreeSpace;
        _logger = logger ?? NullLogger<PackageBuilder>.Instance;
    }

    /// <inheritdoc />
    public async Task<PackagePlan> PlanAsync(string projectRoot, PackageOptions options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        var layout = ProjectLayout.For(projectRoot);
        var collected = await CollectFinishedAsync(layout, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>(collected.Warnings);

        var plugins = ArchivePlanner.Split(collected.Files, options.MaxArchiveBytes);
        var textureCount = collected.Files.Count;
        var totalBytes = collected.Files.Sum(f => f.Length);
        if (textureCount == 0)
        {
            warnings.Add("There are no finished textures to package. Run Forge first.");
        }

        var zipPath = Path.Combine(layout.Root, PackageNames.Zip(options.ModName, options.Version));
        var free = _freeSpace(layout.Root);
        var needed = EstimateRequiredBytes(totalBytes);
        if (free is not { } freeBytes)
        {
            warnings.Add($"Could not read the free space of {layout.Root}; the build needs about {ProjectLocator.FormatBytes(needed)}.");
        }
        else if (freeBytes < needed)
        {
            warnings.Add($"Low disk space: the build needs about {ProjectLocator.FormatBytes(needed)} in {layout.Root} (archives plus zip), "
                + $"but only {ProjectLocator.FormatBytes(freeBytes)} is free.");
        }

        var archiveCount = plugins.Sum(p => p.Archives.Count);
        LogPlanned(textureCount, plugins.Count, archiveCount, totalBytes, zipPath, warnings.Count);
        return new PackagePlan(plugins, textureCount, totalBytes, zipPath, free ?? 0, warnings);
    }

    /// <inheritdoc />
    public async Task<PackageResult> BuildAsync(
        string projectRoot,
        PackagePlan plan,
        PackageOptions options,
        IProgress<PackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        var layout = ProjectLayout.For(projectRoot);
        var zipPath = Path.GetFullPath(plan.OutputZipPath);
        if (!string.Equals(Path.GetDirectoryName(zipPath), layout.Root, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"The plan's zip {zipPath} is not in the project folder {layout.Root}.", nameof(plan));
        }

        if (plan.TextureCount == 0 || plan.Plugins.Count == 0)
        {
            throw new InvalidOperationException("There are no finished textures to package. Run Forge first.");
        }

        EnsurePlanFilesAreOutputs(layout, plan);

        var started = _timeProvider.GetTimestamp();
        var builtAt = _timeProvider.GetLocalNow();
        var staging = Path.Combine(layout.Root, PackageNames.StagingFolderName);
        var partialZip = zipPath + PackageNames.PartialZipSuffix;
        progress?.Report(new PackageProgress(PackageStep.Planning, 0, plan.OutputZipPath));
        LogBuilding(plan.TextureCount, zipPath, staging);

        var succeeded = false;
        try
        {
            ResetStaging(staging);
            var facts = await ReadFactsAsync(layout, plan, options, builtAt, cancellationToken).ConfigureAwait(false);

            var archives = await WriteArchivesAsync(staging, plan, progress, cancellationToken).ConfigureAwait(false);
            var plugins = await WritePluginsAsync(staging, plan, facts, progress, cancellationToken).ConfigureAwait(false);
            var metadata = await WriteMetadataAsync(staging, plan, facts, progress, cancellationToken).ConfigureAwait(false);

            // Order inside the zip: metadata first (mod managers peek at it), then plugins, then archives.
            var entries = new List<(string EntryName, string SourcePath)>(metadata);
            entries.AddRange(plugins.Select(p => (p, Path.Combine(staging, p))));
            entries.AddRange(archives.Select(a => (Path.GetFileName(a.Path), a.Path)));
            await WriteZipAsync(partialZip, entries, builtAt, progress, cancellationToken).ConfigureAwait(false);
            File.Move(partialZip, zipPath, overwrite: true);

            var zipLength = new FileInfo(zipPath).Length;
            var elapsed = _timeProvider.GetElapsedTime(started);
            progress?.Report(new PackageProgress(PackageStep.Done, 1, zipPath));
            LogBuilt(zipPath, zipLength, elapsed.TotalSeconds);
            succeeded = true;
            // The staged archives are deleted below, so each result names its entry in the zip instead of a staging path.
            var archiveResults = archives.Select(a => a with { Path = Path.GetFileName(a.Path) }).ToList();
            return new PackageResult(zipPath, zipLength, plugins, archiveResults, elapsed);
        }
        finally
        {
            if (!succeeded)
            {
                TryDeleteFile(partialZip);
            }

            TryDeleteStaging(staging);
        }
    }

    /// <summary>
    /// Estimates the free space a build needs next to the project: the archives in staging (at most the source bytes, since an archive
    /// stores a file uncompressed when compression does not help) plus the zip (the archives stored again), plus 64 MiB for names and
    /// metadata.
    /// </summary>
    /// <param name="totalSourceBytes">Sum of the finished textures' lengths.</param>
    /// <returns>The estimate in bytes.</returns>
    public static long EstimateRequiredBytes(long totalSourceBytes) => (2 * totalSourceBytes) + (64L * 1024 * 1024);

    private static void ValidateOptions(PackageOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ModName, nameof(options));
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Version, nameof(options));
        ArchivePlanner.ValidateMaxArchiveBytes(options.MaxArchiveBytes);
        PackageNames.ValidateText(options.ModName, nameof(options));
        PackageNames.ValidateText(options.Version, nameof(options));
    }

    /// <summary>
    /// Checks that every planned file is still the finished output of its archive path: inside <c>output\textures</c> and not reached
    /// through a link, so a hand-built or stale plan cannot pack other files.
    /// </summary>
    private static void EnsurePlanFilesAreOutputs(ProjectLayout layout, PackagePlan plan)
    {
        foreach (var file in plan.Plugins.SelectMany(p => p.Archives).SelectMany(a => a.Files))
        {
            if (!ArchivePlanner.TryResolveOutput(layout.OutputRoot, file.ArchivePath, out _, out var expected)
                || !string.Equals(expected, Path.GetFullPath(file.SourcePath), StringComparison.OrdinalIgnoreCase)
                || !ArchivePlanner.IsFreeOfLinks(layout.OutputRoot, expected))
            {
                throw new ArgumentException($"The planned file {file.SourcePath} is not the finished output of {file.ArchivePath}. Plan the package again.", nameof(plan));
            }
        }
    }

    private static long? ReadFreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string DescribeExamples(List<string> paths)
    {
        var shown = string.Join(", ", paths.Take(WarningExamples));
        return paths.Count > WarningExamples ? $"{shown}, …" : shown;
    }

    private async Task<CollectedFiles> CollectFinishedAsync(ProjectLayout layout, CancellationToken cancellationToken)
    {
        if (!File.Exists(layout.DatabasePath))
        {
            throw new ProjectException($"{layout.Root} is not an Aetherium Forge project: {ProjectLayout.DatabaseFileName} is missing.");
        }

        var files = new List<ArchiveFile>();
        var rejected = new List<string>();
        var missing = new List<string>();
        var empty = new List<string>();

        var store = await JobStore.OpenAsync(layout.DatabasePath, _timeProvider, cancellationToken).ConfigureAwait(false);
        await using (store.ConfigureAwait(false))
        {
            await foreach (var job in store.GetJobsAsync(JobState.Done, cancellationToken).ConfigureAwait(false))
            {
                if (!ArchivePlanner.TryResolveOutput(layout.OutputRoot, job.Path, out var archivePath, out var outputFile)
                    || !ArchivePlanner.IsFreeOfLinks(layout.OutputRoot, outputFile))
                {
                    rejected.Add(job.Path);
                    continue;
                }

                var info = new FileInfo(outputFile);
                if (!info.Exists)
                {
                    missing.Add(archivePath);
                }
                else if (info.Length == 0)
                {
                    empty.Add(archivePath);
                }
                else
                {
                    files.Add(new ArchiveFile(archivePath, info.FullName, info.Length));
                }
            }
        }

        var warnings = new List<string>();
        if (missing.Count > 0)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{missing.Count:N0} finished texture(s) have no output file and are left out (re-queue them on the Queue page): {DescribeExamples(missing)}"));
        }

        if (empty.Count > 0)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{empty.Count:N0} finished texture(s) have an empty output file and are left out (re-queue them on the Queue page): {DescribeExamples(empty)}"));
        }

        if (rejected.Count > 0)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{rejected.Count:N0} finished job(s) have a path outside output\\textures (or in the temporary folder, or through a link) and are left out: {DescribeExamples(rejected)}"));
        }

        foreach (var warning in warnings)
        {
            LogExcluded(warning);
        }

        return new CollectedFiles(files, warnings);
    }

    private async Task<PackageFacts> ReadFactsAsync(ProjectLayout layout, PackagePlan plan, PackageOptions options, DateTimeOffset builtAt, CancellationToken cancellationToken)
    {
        var planned = new HashSet<string>(plan.Plugins.SelectMany(p => p.Archives).SelectMany(a => a.Files).Select(f => f.ArchivePath), Common.GamePath.Comparer);
        var models = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        ForgeRules? rules = null;

        var store = await JobStore.OpenAsync(layout.DatabasePath, _timeProvider, cancellationToken).ConfigureAwait(false);
        await using (store.ConfigureAwait(false))
        {
            await foreach (var job in store.GetJobsAsync(JobState.Done, cancellationToken).ConfigureAwait(false))
            {
                if (job.Model is { Length: > 0 } model && planned.Contains(Common.GamePath.Normalize(job.Path)))
                {
                    models.Add(model);
                }
            }

            var rulesJson = await store.GetProjectValueAsync(ProjectKeys.RulesJson, cancellationToken).ConfigureAwait(false);
            if (rulesJson is not null)
            {
                try
                {
                    rules = ForgeRules.FromJson(rulesJson);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException or FormatException)
                {
                    // The readme then says no rules were stored; the package itself does not depend on them.
                    LogRulesUnreadable(ex);
                }
            }
        }

        return new PackageFacts(options.ModName.Trim(), options.Version.Trim(), [.. models], rules, plan.TextureCount, builtAt);
    }

    private async Task<List<ArchiveWriteResult>> WriteArchivesAsync(string staging, PackagePlan plan, IProgress<PackageProgress>? progress, CancellationToken cancellationToken)
    {
        var totalBytes = Math.Max(1, plan.Plugins.SelectMany(p => p.Archives).Sum(a => a.TotalBytes));
        long doneBytes = 0;
        var results = new List<ArchiveWriteResult>();
        foreach (var archive in plan.Plugins.SelectMany(p => p.Archives))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = archive.ArchiveName;
            var before = doneBytes;
            progress?.Report(new PackageProgress(PackageStep.Archives, ArchivesWeight * before / totalBytes, name));
            var archiveProgress = progress is null
                ? null
                : new SyncProgress<ArchiveWriteProgress>(p =>
                    progress.Report(new PackageProgress(PackageStep.Archives, ArchivesWeight * Math.Min(before + p.BytesRead, totalBytes) / totalBytes, name)));

            var result = await _archiveWriter.WriteAsync(Path.Combine(staging, name), archive.Files, archiveProgress, cancellationToken).ConfigureAwait(false);
            if (!result.Validated)
            {
                throw new InvalidDataException($"The archive {name} failed validation after it was written.");
            }

            LogArchiveWritten(name, result.FileCount, result.ArchiveLength);
            results.Add(result);
            doneBytes += archive.TotalBytes;
        }

        return results;
    }

    private async Task<List<string>> WritePluginsAsync(
        string staging,
        PackagePlan plan,
        PackageFacts facts,
        IProgress<PackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        var written = new List<string>();
        for (var i = 0; i < plan.Plugins.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plugin = plan.Plugins[i];
            progress?.Report(new PackageProgress(PackageStep.Plugins, ArchivesWeight + (PluginsWeight * i / plan.Plugins.Count), plugin.PluginName));
            var count = plugin.Archives.Sum(a => a.Files.Count);
            var header = new PluginHeader(PackageDocuments.Author, PackageDocuments.PluginDescription(facts, count));
            await _pluginWriter.WriteAsync(Path.Combine(staging, plugin.PluginName), header, cancellationToken).ConfigureAwait(false);
            written.Add(plugin.PluginName);
        }

        return written;
    }

    private static async Task<List<(string EntryName, string SourcePath)>> WriteMetadataAsync(
        string staging,
        PackagePlan plan,
        PackageFacts facts,
        IProgress<PackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PackageProgress(PackageStep.Metadata, ArchivesWeight + PluginsWeight, PackageNames.FomodInfoFileName));

        var fomodFolder = Path.Combine(staging, PackageNames.FomodFolder);
        Directory.CreateDirectory(fomodFolder);
        var infoPath = Path.Combine(fomodFolder, PackageNames.FomodInfoFileName);
        await PackageDocuments.WriteFomodInfoAsync(infoPath, facts, cancellationToken).ConfigureAwait(false);

        var readmePath = Path.Combine(staging, PackageNames.ReadmeFileName);
        await File.WriteAllTextAsync(readmePath, PackageDocuments.Readme(facts, plan.Plugins), PackageDocuments.ReadmeEncoding, cancellationToken).ConfigureAwait(false);

        return
        [
            ($"{PackageNames.FomodFolder}/{PackageNames.FomodInfoFileName}", infoPath),
            (PackageNames.ReadmeFileName, readmePath),
        ];
    }

    private static async Task WriteZipAsync(
        string partialZip,
        List<(string EntryName, string SourcePath)> entries,
        DateTimeOffset builtAt,
        IProgress<PackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        var lengths = entries.Select(e => new FileInfo(e.SourcePath).Length).ToList();
        var totalBytes = Math.Max(1, lengths.Sum());
        long copied = 0;
        var buffer = new byte[CopyBufferSize];

        var stream = new FileStream(partialZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            await using (zip.ConfigureAwait(false))
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (entryName, sourcePath) = entries[i];
                    progress?.Report(new PackageProgress(PackageStep.Zip, ZipStart + (ZipWeight * copied / totalBytes), entryName));

                    // Archives are already LZ4-compressed, so they are stored; deflating them again costs time and saves nothing.
                    var level = entryName.EndsWith(".bsa", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    var entry = zip.CreateEntry(entryName, level);
                    entry.LastWriteTime = builtAt;

                    var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await using (source.ConfigureAwait(false))
                    {
                        var target = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                        await using (target.ConfigureAwait(false))
                        {
                            int read;
                            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                                copied += read;
                                progress?.Report(new PackageProgress(PackageStep.Zip, ZipStart + (ZipWeight * copied / totalBytes), entryName));
                            }
                        }
                    }
                }
            }

            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void ResetStaging(string staging)
    {
        TryDeleteStaging(staging);
        if (Directory.Exists(staging))
        {
            throw new IOException($"Could not clear the package staging folder {staging}. Close any program that uses it and try again.");
        }

        Directory.CreateDirectory(staging);
    }

    private void TryDeleteStaging(string staging)
    {
        try
        {
            if (Directory.Exists(staging))
            {
                // A junction or symbolic link in place of the staging folder is removed itself; its target is never touched.
                var attributes = File.GetAttributes(staging);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    Directory.Delete(staging, recursive: false);
                }
                else
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogCleanupFailed(staging, ex);
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogCleanupFailed(path, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Package plan: {TextureCount} textures in {PluginCount} plugins / {ArchiveCount} archives ({TotalBytes} bytes) → {ZipPath}; {WarningCount} warning(s)")]
    private partial void LogPlanned(int textureCount, int pluginCount, int archiveCount, long totalBytes, string zipPath, int warningCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Package: {Warning}")]
    private partial void LogExcluded(string warning);

    [LoggerMessage(Level = LogLevel.Information, Message = "Building package of {TextureCount} textures to {ZipPath} (staging {Staging})")]
    private partial void LogBuilding(int textureCount, string zipPath, string staging);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wrote archive {ArchiveName}: {FileCount} files, {ArchiveLength} bytes")]
    private partial void LogArchiveWritten(string archiveName, int fileCount, long archiveLength);

    [LoggerMessage(Level = LogLevel.Information, Message = "Package built: {ZipPath} ({ZipLength} bytes) in {Seconds:F1} s")]
    private partial void LogBuilt(string zipPath, long zipLength, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The project's rules could not be read; the readme omits them")]
    private partial void LogRulesUnreadable(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete {Path}")]
    private partial void LogCleanupFailed(string path, Exception exception);

    private sealed record CollectedFiles(IReadOnlyList<ArchiveFile> Files, IReadOnlyList<string> Warnings);

    /// <summary>An <see cref="IProgress{T}"/> that calls its handler on the reporting thread (unlike <see cref="Progress{T}"/>).</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
