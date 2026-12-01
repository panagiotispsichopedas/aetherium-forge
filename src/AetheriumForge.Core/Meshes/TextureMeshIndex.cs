using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using AetheriumForge.Core.Archives;
using AetheriumForge.Core.Common;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Jobs;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// The texture-to-mesh index of a project (IMPLEMENTATION_GUIDE §M9a): which winning meshes in the load order bind which textures, stored
/// in the project's <c>forge.db</c> (tables <c>mesh_file</c> and <c>mesh_texture</c>).
/// </summary>
/// <remarks>
/// <para>Meshes are resolved like textures (<see cref="ArchiveTiers"/>): base archives, then mod archives in load order, then loose files
/// under <c>Data\meshes</c>; the last one wins. Only the winning copy of each path is indexed.</para>
/// <para><see cref="BuildAsync"/> is explicit and incremental: a mesh whose source (archive or loose file, size and timestamp) did not
/// change keeps its rows; only new or changed meshes are read, in parallel, with <see cref="NifReader.ScanTextures(NifRangeReader, bool)"/>:
/// the header and the texture blocks of loose files, and the prefix up to the last texture block of archive entries.</para>
/// <para>Skyrim LE NIFs (BS version 83) are indexed for their textures and flagged <c>legacy</c>; <see cref="FindMeshesAsync"/> lists them
/// after the Skyrim SE meshes of the same tier because the preview cannot draw them.</para>
/// <para>Queries open their own pooled connections and are safe to call concurrently. Dispose the index to close the archives that
/// <see cref="LoadMeshAsync"/> opened.</para>
/// </remarks>
public sealed partial class TextureMeshIndex : ITextureMeshIndex, IDisposable
{
    /// <summary>The <see cref="MeshUsage.Origin"/> of a mesh that is a loose file in <c>Data</c>.</summary>
    public const string LooseOrigin = "loose";

    /// <summary>Version of the texture pass; part of every stamp, so changing it makes the next build read every mesh again.</summary>
    private const string ScanVersion = "1";

    private const int ProgressInterval = 250;
    private const int PartitionSize = 16;
    private const int MaxParallelism = 8;

    private readonly string _connectionString;
    private readonly string _dataFolder;
    private readonly ILogger<TextureMeshIndex> _logger;
    private readonly ConcurrentDictionary<string, Lazy<ArchiveHandle?>> _archives = new(GamePath.Comparer);
    private bool _disposed;

    private TextureMeshIndex(string connectionString, string dataFolder, ILogger<TextureMeshIndex> logger)
    {
        _connectionString = connectionString;
        _dataFolder = dataFolder;
        _logger = logger;
    }

    /// <summary>
    /// Opens the index of a project, creating or upgrading the schema of <paramref name="databasePath"/> through <see cref="JobStore"/>.
    /// </summary>
    /// <param name="databasePath">The project's <c>forge.db</c>.</param>
    /// <param name="dataFolder">The game's <c>Data</c> folder (to load loose meshes and archives).</param>
    /// <param name="logger">Logger; <see langword="null"/> disables logging.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The index.</returns>
    public static async Task<TextureMeshIndex> OpenAsync(string databasePath, string dataFolder, ILogger<TextureMeshIndex>? logger = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);

        // JobStore owns the schema and its migrations; opening it creates the mesh tables when they are missing.
        var store = await JobStore.OpenAsync(databasePath, cancellationToken).ConfigureAwait(false);
        await store.DisposeAsync().ConfigureAwait(false);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = true,
        }.ToString();

        return new TextureMeshIndex(connectionString, Path.GetFullPath(dataFolder), logger ?? NullLogger<TextureMeshIndex>.Instance);
    }

    /// <summary>
    /// Builds or refreshes the index from the winning meshes of <paramref name="profile"/>.
    /// </summary>
    /// <param name="profile">The loaded game profile.</param>
    /// <param name="progress">Optional progress sink.</param>
    /// <param name="cancellationToken">Cancels the build; nothing is written when it is cancelled before the write phase.</param>
    /// <returns>Counts and timings.</returns>
    public async Task<MeshIndexBuildResult> BuildAsync(GameProfile profile, IProgress<MeshIndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var stopwatch = Stopwatch.StartNew();
        var missing = new List<string>();
        var readers = new Dictionary<string, BsaReader>(GamePath.Comparer);
        try
        {
            var winners = await Task.Run(() => ResolveWinners(profile, readers, missing, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
            var existing = await ReadExistingAsync(cancellationToken).ConfigureAwait(false);

            // Archive entries in archive and offset order, then loose files by folder: mostly sequential reads, which matters on hard disks.
            var work = winners.Values
                .Where(w => !existing.TryGetValue(w.Path, out var row) || row.Origin != w.Origin || row.Stamp != w.Stamp)
                .OrderBy(w => w.Priority)
                .ThenBy(w => w.Entry?.Offset ?? 0)
                .ThenBy(w => w.Path, StringComparer.Ordinal)
                .ToList();
            var removed = existing.Keys.Where(p => !winners.ContainsKey(p)).ToList();

            var parsed = await Task.Run(() => Parse(work, readers, progress, cancellationToken), cancellationToken).ConfigureAwait(false);

            progress?.Report(new MeshIndexProgress(MeshIndexPhase.Writing, 0, parsed.Length + removed.Count));
            await WriteAsync(parsed, removed, cancellationToken).ConfigureAwait(false);
            var (links, distinct) = await CountLinksAsync(cancellationToken).ConfigureAwait(false);
            progress?.Report(new MeshIndexProgress(MeshIndexPhase.Writing, parsed.Length + removed.Count, parsed.Length + removed.Count));

            var warningTypes = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var failures = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var parsedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var result in parsed)
            {
                parsedPaths.Add(result.Source.Path);
                Tally(result.Scan?.WarningBlockTypes, result.Error, warningTypes, failures);
            }

            foreach (var winner in winners.Values)
            {
                if (!parsedPaths.Contains(winner.Path) && existing.TryGetValue(winner.Path, out var row))
                {
                    Tally(SplitTypes(row.WarningTypes), row.Error, warningTypes, failures);
                }
            }

            var summary = new MeshIndexBuildResult(
                winners.Count,
                winners.Values.Count(w => w.IsVanilla),
                parsed.Length,
                winners.Count - parsed.Length,
                failures.Values.Sum(),
                removed.Count,
                links,
                distinct,
                stopwatch.Elapsed,
                warningTypes,
                failures,
                missing);
            LogBuilt(summary.Meshes, summary.Parsed, summary.Reused, summary.Failed, summary.Removed, summary.Elapsed.TotalSeconds);
            return summary;
        }
        finally
        {
            foreach (var reader in readers.Values)
            {
                reader.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MeshUsage>> FindMeshesAsync(string texturePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texturePath);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var canonical = MeshPaths.CanonicalTexture(texturePath);
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = """
                    SELECT t.mesh, f.origin, f.is_vanilla, t.slot
                    FROM mesh_texture t JOIN mesh_file f ON f.path = t.mesh
                    WHERE t.texture = $texture
                    ORDER BY f.is_vanilla DESC, f.legacy, t.slot, t.mesh;
                    """;
                command.Parameters.AddWithValue("$texture", canonical);
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var usages = new List<MeshUsage>();
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        usages.Add(new MeshUsage(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0, (TextureSlot)reader.GetInt32(3)));
                    }

                    return usages;
                }
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>Only meshes in the index are found: build it first with <see cref="BuildAsync"/>.</remarks>
    public async Task<byte[]?> LoadMeshAsync(string meshPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meshPath);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var canonical = MeshPaths.CanonicalMesh(meshPath);
        var origin = await ReadOriginAsync(canonical, cancellationToken).ConfigureAwait(false);
        if (origin is null)
        {
            return null;
        }

        if (origin == LooseOrigin)
        {
            var file = Path.Combine(_dataFolder, canonical);
            return File.Exists(file) ? await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false) : null;
        }

        var handle = _archives.GetOrAdd(origin, name => new Lazy<ArchiveHandle?>(() => OpenArchive(name))).Value;
        if (handle is null || !handle.Entries.TryGetValue(canonical, out var entry))
        {
            return null;
        }

        return await Task.Run(() => handle.Reader.ReadFile(entry), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds indexed meshes whose path contains <paramref name="text"/> (case-insensitive; <c>/</c> matches <c>\</c>): vanilla first,
    /// Skyrim LE (legacy) meshes last, then by path.
    /// </summary>
    /// <param name="text">The text to look for; leading and trailing spaces are ignored.</param>
    /// <param name="limit">The most meshes to return.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The matching meshes; empty for an empty text.</returns>
    public async Task<IReadOnlyList<MeshEntry>> SearchMeshesAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var needle = text.Trim().Replace('/', '\\').ToLowerInvariant();
        if (needle.Length == 0)
        {
            return [];
        }

        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                // instr() matches literally (no LIKE wildcards); stored paths are canonical lowercase.
                command.CommandText = """
                    SELECT path, origin, is_vanilla, legacy
                    FROM mesh_file
                    WHERE instr(path, $needle) > 0
                    ORDER BY is_vanilla DESC, legacy, path
                    LIMIT $limit;
                    """;
                command.Parameters.AddWithValue("$needle", needle);
                command.Parameters.AddWithValue("$limit", limit);
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var meshes = new List<MeshEntry>();
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        meshes.Add(new MeshEntry(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0, reader.GetInt64(3) != 0));
                    }

                    return meshes;
                }
            }
        }
    }

    /// <summary>Counts the indexed meshes.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>All indexed meshes and the vanilla ones (both 0 before the first build).</returns>
    public async Task<(long Meshes, long Vanilla)> CountMeshesAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT count(*), coalesce(sum(is_vanilla), 0) FROM mesh_file;";
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
                }
            }
        }
    }

    /// <summary>Closes the archives opened by <see cref="LoadMeshAsync"/>.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var lazy in _archives.Values)
        {
            if (lazy.IsValueCreated)
            {
                lazy.Value?.Reader.Dispose();
            }
        }

        _archives.Clear();
    }

    private static void Tally(IEnumerable<string>? types, string? error, SortedDictionary<string, int> warningTypes, SortedDictionary<string, int> failures)
    {
        if (error is not null)
        {
            failures[error] = failures.GetValueOrDefault(error) + 1;
        }

        foreach (var type in types ?? [])
        {
            warningTypes[type] = warningTypes.GetValueOrDefault(type) + 1;
        }
    }

    private static string[] SplitTypes(string? joined) =>
        string.IsNullOrEmpty(joined) ? [] : joined.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static string ArchiveStamp(string archivePath)
    {
        var info = new FileInfo(archivePath);
        return string.Create(CultureInfo.InvariantCulture, $"v{ScanVersion}:{info.Length}:{info.LastWriteTimeUtc.Ticks}");
    }

    private Dictionary<string, MeshSource> ResolveWinners(
        GameProfile profile,
        Dictionary<string, BsaReader> readers,
        List<string> missing,
        IProgress<MeshIndexProgress>? progress,
        CancellationToken cancellationToken)
    {
        var (baseArchives, modArchives) = ArchiveTiers.Split(profile);
        var ordered = baseArchives.Select(a => (Name: a, IsVanilla: true)).Concat(modArchives.Select(a => (Name: a, IsVanilla: false))).ToList();
        var winners = new Dictionary<string, MeshSource>(StringComparer.Ordinal);
        var done = 0;
        for (var priority = 0; priority < ordered.Count; priority++)
        {
            var (name, isVanilla) = ordered[priority];
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(profile.DataFolder, name);
            if (!File.Exists(path))
            {
                missing.Add(name);
            }
            else
            {
                try
                {
                    var reader = BsaReader.Open(path);
                    var archiveStamp = ArchiveStamp(path);
                    var hasMeshes = false;
                    foreach (var entry in reader.Entries)
                    {
                        if (MeshPaths.IsMesh(entry.Path))
                        {
                            winners[entry.Path] = new MeshSource(entry.Path, name, isVanilla, priority, string.Create(CultureInfo.InvariantCulture, $"{archiveStamp}:{entry.Offset}:{entry.Size}"), entry);
                            hasMeshes = true;
                        }
                    }

                    if (hasMeshes)
                    {
                        readers[name] = reader;
                    }
                    else
                    {
                        reader.Dispose();
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    LogUnreadableArchive(ex, name);
                    missing.Add(name);
                }
            }

            progress?.Report(new MeshIndexProgress(MeshIndexPhase.Archives, ++done, ordered.Count));
        }

        var meshesFolder = Path.Combine(profile.DataFolder, "meshes");
        if (Directory.Exists(meshesFolder))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
            var loose = 0;
            foreach (var file in new DirectoryInfo(meshesFolder).EnumerateFiles("*" + MeshPaths.NifExtension, options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var canonical = GamePath.Normalize(Path.GetRelativePath(profile.DataFolder, file.FullName));
                var stamp = string.Create(CultureInfo.InvariantCulture, $"v{ScanVersion}:{file.Length}:{file.LastWriteTimeUtc.Ticks}");
                winners[canonical] = new MeshSource(canonical, LooseOrigin, false, int.MaxValue, stamp, null);
                if (++loose % 1000 == 0)
                {
                    progress?.Report(new MeshIndexProgress(MeshIndexPhase.LooseFiles, loose, 0));
                }
            }

            progress?.Report(new MeshIndexProgress(MeshIndexPhase.LooseFiles, loose, loose));
        }

        return winners;
    }

    private ParseResult[] Parse(List<MeshSource> work, Dictionary<string, BsaReader> readers, IProgress<MeshIndexProgress>? progress, CancellationToken cancellationToken)
    {
        var results = new ParseResult[work.Count];
        var done = 0;
        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, MaxParallelism),
        };

        progress?.Report(new MeshIndexProgress(MeshIndexPhase.Parsing, 0, work.Count));
        if (work.Count == 0)
        {
            return results;
        }

        // Small ranges handed out in order keep the workers close together in each archive instead of seeking across it.
        Parallel.ForEach(Partitioner.Create(0, work.Count, PartitionSize), options, range =>
        {
            for (var i = range.Item1; i < range.Item2; i++)
            {
                var source = work[i];
                try
                {
                    results[i] = new ParseResult(source, ScanSource(source, readers), null);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    results[i] = new ParseResult(source, null, ex.Message);
                }

                var current = Interlocked.Increment(ref done);
                if (current % ProgressInterval == 0 || current == work.Count)
                {
                    progress?.Report(new MeshIndexProgress(MeshIndexPhase.Parsing, current, work.Count));
                }
            }
        });

        return results;
    }

    /// <summary>Runs the texture pass on one mesh, reading only the header and the texture blocks (or the prefix that holds them).</summary>
    private NifTextureScan ScanSource(MeshSource source, Dictionary<string, BsaReader> readers)
    {
        if (source.Entry is { } entry)
        {
            var reader = readers[source.Origin];
            return NifReader.ScanTextures((_, destination) => reader.ReadPrefix(entry, destination), randomAccess: false);
        }

        using var handle = File.OpenHandle(Path.Combine(_dataFolder, source.Path), FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        return NifReader.ScanTextures(
            (offset, destination) =>
            {
                var total = 0;
                while (total < destination.Length)
                {
                    var read = RandomAccess.Read(handle, destination[total..], offset + total);
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                }

                return total;
            },
            randomAccess: true);
    }

    private async Task WriteAsync(ParseResult[] parsed, List<string> removed, CancellationToken cancellationToken)
    {
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var deleteTextures = Prepare(connection, transaction, "DELETE FROM mesh_texture WHERE mesh = $path;", "$path");
                var deleteFile = Prepare(connection, transaction, "DELETE FROM mesh_file WHERE path = $path;", "$path");
                var upsertFile = Prepare(
                    connection,
                    transaction,
                    """
                    INSERT INTO mesh_file (path, origin, is_vanilla, legacy, stamp, warning_types, error) VALUES ($path, $origin, $vanilla, $legacy, $stamp, $types, $error)
                    ON CONFLICT(path) DO UPDATE SET origin = excluded.origin, is_vanilla = excluded.is_vanilla, legacy = excluded.legacy, stamp = excluded.stamp,
                      warning_types = excluded.warning_types, error = excluded.error;
                    """,
                    "$path",
                    "$origin",
                    "$vanilla",
                    "$legacy",
                    "$stamp",
                    "$types",
                    "$error");
                var insertTexture = Prepare(
                    connection,
                    transaction,
                    "INSERT OR IGNORE INTO mesh_texture (texture, mesh, slot) VALUES ($texture, $path, $slot);",
                    "$texture",
                    "$path",
                    "$slot");
                try
                {
                    foreach (var path in removed)
                    {
                        await ExecuteAsync(deleteTextures, cancellationToken, path).ConfigureAwait(false);
                        await ExecuteAsync(deleteFile, cancellationToken, path).ConfigureAwait(false);
                    }

                    foreach (var result in parsed)
                    {
                        var source = result.Source;
                        await ExecuteAsync(deleteTextures, cancellationToken, source.Path).ConfigureAwait(false);
                        var types = result.Scan is { WarningBlockTypes.Count: > 0 } scan ? string.Join(',', scan.WarningBlockTypes) : null;
                        await ExecuteAsync(
                            upsertFile,
                            cancellationToken,
                            source.Path,
                            source.Origin,
                            source.IsVanilla ? 1 : 0,
                            result.Scan?.IsLegacyFormat == true ? 1 : 0,
                            source.Stamp,
                            types,
                            result.Error).ConfigureAwait(false);
                        foreach (var binding in result.Scan?.Textures ?? [])
                        {
                            await ExecuteAsync(insertTexture, cancellationToken, binding.TexturePath, source.Path, (int)binding.Slot).ConfigureAwait(false);
                        }
                    }

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await deleteTextures.DisposeAsync().ConfigureAwait(false);
                    await deleteFile.DisposeAsync().ConfigureAwait(false);
                    await upsertFile.DisposeAsync().ConfigureAwait(false);
                    await insertTexture.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private static SqliteCommand Prepare(SqliteConnection connection, SqliteTransaction transaction, string sql, params string[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new SqliteParameter { ParameterName = parameter });
        }

        return command;
    }

    private static Task<int> ExecuteAsync(SqliteCommand command, CancellationToken cancellationToken, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
        }

        return command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<Dictionary<string, ExistingRow>> ReadExistingAsync(CancellationToken cancellationToken)
    {
        var rows = new Dictionary<string, ExistingRow>(StringComparer.Ordinal);
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT path, origin, stamp, warning_types, error FROM mesh_file;";
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        rows[reader.GetString(0)] = new ExistingRow(
                            reader.GetString(1),
                            reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.IsDBNull(4) ? null : reader.GetString(4));
                    }
                }
            }
        }

        return rows;
    }

    private async Task<(int Links, int Distinct)> CountLinksAsync(CancellationToken cancellationToken)
    {
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT COUNT(*), COUNT(DISTINCT texture) FROM mesh_texture;";
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    return ((int)reader.GetInt64(0), (int)reader.GetInt64(1));
                }
            }
        }
    }

    private async Task<string?> ReadOriginAsync(string meshPath, CancellationToken cancellationToken)
    {
        var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT origin FROM mesh_file WHERE path = $path;";
                command.Parameters.AddWithValue("$path", meshPath);
                return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            }
        }
    }

    private ArchiveHandle? OpenArchive(string name)
    {
        var path = Path.Combine(_dataFolder, name);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var reader = BsaReader.Open(path);
            var entries = new Dictionary<string, BsaEntry>(StringComparer.Ordinal);
            foreach (var entry in reader.Entries)
            {
                entries[entry.Path] = entry;
            }

            return new ArchiveHandle(reader, entries);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            LogUnreadableArchive(ex, name);
            return null;
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var pragma = connection.CreateCommand();
            await using (pragma.ConfigureAwait(false))
            {
                pragma.CommandText = string.Create(CultureInfo.InvariantCulture, $"PRAGMA busy_timeout = {JobStore.BusyTimeoutMilliseconds};");
                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Archive {Archive} could not be read; its meshes are not indexed")]
    private partial void LogUnreadableArchive(Exception exception, string archive);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mesh index: {Meshes} meshes, {Parsed} read, {Reused} unchanged, {Failed} failed, {Removed} removed in {Seconds:F1} s")]
    private partial void LogBuilt(int meshes, int parsed, int reused, int failed, int removed, double seconds);

    private sealed record MeshSource(string Path, string Origin, bool IsVanilla, int Priority, string Stamp, BsaEntry? Entry);

    private sealed record ParseResult(MeshSource Source, NifTextureScan? Scan, string? Error);

    private sealed record ExistingRow(string Origin, string Stamp, string? WarningTypes, string? Error);

    private sealed record ArchiveHandle(BsaReader Reader, Dictionary<string, BsaEntry> Entries);
}
