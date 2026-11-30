using Microsoft.Data.Sqlite;

namespace AetheriumForge.Core.Jobs;

public sealed partial class JobStore
{
    /// <summary>
    /// Saves one batch of a prototype import (IMPLEMENTATION_GUIDE §12) in one transaction: marks <paramref name="donePaths"/>
    /// <see cref="JobState.Done"/> and <paramref name="failedPaths"/> <see cref="JobState.Failed"/>.
    /// </summary>
    /// <remarks>
    /// A path becomes Done only when its job is <see cref="JobState.Queued"/> or <see cref="JobState.Failed"/> (or
    /// <see cref="JobState.Done"/> when <paramref name="replaceDone"/> is set); its time and look hash are cleared because the prototype
    /// recorded neither. A path becomes Failed only when its job is <see cref="JobState.Queued"/>; one attempt is added. Running jobs are
    /// never changed. The state is re-checked inside the transaction, so a job that changed since it was read is left alone.
    /// </remarks>
    /// <param name="donePaths">Canonical paths of the imported textures.</param>
    /// <param name="failedPaths">Canonical paths from the prototype's <c>failed.txt</c>.</param>
    /// <param name="failedError">The error recorded on the failed jobs.</param>
    /// <param name="replaceDone">Allow Done jobs to be marked Done again (forced import).</param>
    /// <param name="placeDone">
    /// Called inside the transaction, before the commit, with the paths that became Done: it puts their files in place and returns an undo
    /// action. When it throws, the transaction rolls back; when the commit fails, the undo action runs. <see langword="null"/> places nothing.
    /// </param>
    /// <param name="ct">Cancels the operation; nothing is written when cancelled.</param>
    /// <returns>The paths actually changed, per kind.</returns>
    public async Task<(IReadOnlySet<string> Done, IReadOnlySet<string> Failed)> ApplyPrototypeImportAsync(
        IReadOnlyCollection<string> donePaths,
        IReadOnlyCollection<string> failedPaths,
        string failedError,
        bool replaceDone,
        Func<IReadOnlySet<string>, Action>? placeDone = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(donePaths);
        ArgumentNullException.ThrowIfNull(failedPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(failedError);

        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (donePaths.Count == 0 && failedPaths.Count == 0)
        {
            return (done, failed);
        }

        var now = FormatTimestamp(_timeProvider.GetUtcNow());
        var doneStates = replaceDone ? "'Queued', 'Failed', 'Done'" : "'Queued', 'Failed'";
        var connection = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                await UpdatePathsAsync(
                    connection,
                    transaction,
                    $"UPDATE job SET state = 'Done', error = NULL, seconds = NULL, finished_at = $now, look_hash = NULL WHERE path = $path AND state IN ({doneStates});",
                    donePaths,
                    [("$now", now)],
                    done,
                    ct).ConfigureAwait(false);
                await UpdatePathsAsync(
                    connection,
                    transaction,
                    "UPDATE job SET state = 'Failed', error = $error, attempts = COALESCE(attempts, 0) + 1, finished_at = $now WHERE path = $path AND state = 'Queued';",
                    failedPaths,
                    [("$now", now), ("$error", failedError)],
                    failed,
                    ct).ConfigureAwait(false);

                var undo = done.Count > 0 && placeDone is not null ? placeDone(done) : null;
                try
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    undo?.Invoke();
                    throw;
                }
            }
        }

        return (done, failed);
    }

    private static async Task UpdatePathsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        IReadOnlyCollection<string> paths,
        (string Name, object Value)[] parameters,
        HashSet<string> changed,
        CancellationToken ct)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            var path = command.Parameters.Add("$path", SqliteType.Text);
            foreach (var item in paths)
            {
                path.Value = item;
                if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0)
                {
                    changed.Add(item);
                }
            }
        }
    }
}
