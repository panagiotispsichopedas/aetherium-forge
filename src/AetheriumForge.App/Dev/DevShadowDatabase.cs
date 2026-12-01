using System.Security.Cryptography;
using System.Text;
using AetheriumForge.Core.Projects;
using Microsoft.Data.Sqlite;

namespace AetheriumForge.App.Dev;

/// <summary>How the dev window's private copy of a project database was prepared.</summary>
internal enum ShadowState
{
    /// <summary>An existing copy with a mesh index was reused as is.</summary>
    Reused = 0,

    /// <summary>There was no copy: the project database was copied.</summary>
    Copied = 1,

    /// <summary>The copy had no mesh index but the project database has one: the copy was replaced.</summary>
    Refreshed = 2,

    /// <summary>An existing copy without a mesh index was kept (the project has none either; build it).</summary>
    ReusedEmpty = 3,
}

/// <summary>
/// The dev window's private copy of a project's <c>forge.db</c> (<c>%LOCALAPPDATA%\AetheriumForge\dev-3d\shadow-&lt;hash&gt;\forge.db</c>):
/// it holds the mesh index, so the project database is only ever read. An existing copy with an index is always reused; the project is
/// copied (SQLite backup API from a read-only connection) only when there is no copy, or when the copy has no index but the project has.
/// </summary>
internal static class DevShadowDatabase
{
    /// <summary>Gets the default root of the shadow folders.</summary>
    public static string DefaultRoot { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AetheriumForge", "dev-3d");

    /// <summary>Gets the shadow folder of a project.</summary>
    /// <param name="root">The shadow root.</param>
    /// <param name="projectRoot">The project folder (normalised by <see cref="ProjectLayout.For"/>).</param>
    /// <returns>The folder.</returns>
    public static string FolderFor(string root, string projectRoot) =>
        Path.Combine(root, $"shadow-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(projectRoot.ToUpperInvariant())))[..12].ToLowerInvariant()}");

    /// <summary>Makes sure the shadow copy exists and holds the newest available mesh index.</summary>
    /// <param name="projectDatabase">The project's forge.db.</param>
    /// <param name="shadowDatabase">The shadow forge.db.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <returns>What was done and the indexed mesh count of the shadow.</returns>
    public static async Task<(ShadowState State, long Meshes)> PrepareAsync(string projectDatabase, string shadowDatabase, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shadowDatabase)!);
        if (!File.Exists(shadowDatabase))
        {
            await Task.Run(() => Copy(projectDatabase, shadowDatabase), cancellationToken).ConfigureAwait(false);
            return (ShadowState.Copied, await CountMeshesAsync(shadowDatabase, cancellationToken).ConfigureAwait(false));
        }

        var meshes = await CountMeshesAsync(shadowDatabase, cancellationToken).ConfigureAwait(false);
        if (meshes > 0)
        {
            return (ShadowState.Reused, meshes);
        }

        if ((await CountAsync(projectDatabase, readOnly: true, cancellationToken).ConfigureAwait(false)).Meshes > 0)
        {
            await Task.Run(() => Copy(projectDatabase, shadowDatabase), cancellationToken).ConfigureAwait(false);
            return (ShadowState.Refreshed, await CountMeshesAsync(shadowDatabase, cancellationToken).ConfigureAwait(false));
        }

        return (ShadowState.ReusedEmpty, 0);
    }

    /// <summary>Counts the indexed meshes of a database (0 when it has no mesh table).</summary>
    /// <param name="database">The database file.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The count.</returns>
    public static async Task<long> CountMeshesAsync(string database, CancellationToken cancellationToken = default) =>
        (await CountAsync(database, readOnly: false, cancellationToken).ConfigureAwait(false)).Meshes;

    /// <summary>Counts the indexed meshes and the vanilla ones (0 when the database has no mesh table).</summary>
    /// <param name="database">The database file.</param>
    /// <param name="readOnly">
    /// Open read-only (the project's own database). Otherwise a read-write connection is used (no writes are made): it sees and, if
    /// needed, recovers a WAL left by another process, which a read-only connection cannot do.
    /// </param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <returns>The counts.</returns>
    public static async Task<(long Meshes, long Vanilla)> CountAsync(string database, bool readOnly, CancellationToken cancellationToken = default)
    {
        var mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite;
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = mode, Pooling = false }.ToString());
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'mesh_file');";
                if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 0)
                {
                    return (0, 0);
                }

                command.CommandText = "SELECT count(*), coalesce(sum(is_vanilla), 0) FROM mesh_file;";
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
                }
            }
        }
    }

    private static void Copy(string source, string destination)
    {
        using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }
}
