using Npgsql;

namespace Slipway.Server.Data;

/// <summary>
/// The one way to the data of an application, as one release of it describes them. Whoever comes with a release that is no
/// longer the newest gets nothing and changes nothing, and has to begin again with the newest. It is asked here and not
/// where somebody comes in, so that it holds for every way in, also for those that are still to come.
/// </summary>
internal sealed class DataOfRelease(NpgsqlDataSource source, string application, int release)
{
    // Any number will do, as long as nothing else in this database locks it together with an application.
    private const int Writing = 1397508433;

    /// <summary>What lets somebody release an application while nobody writes by the release before.</summary>
    public static readonly string Alone = $"SELECT pg_advisory_xact_lock({Writing}, hashtext($1))";

    private static readonly string _withOthers = $"SELECT pg_advisory_xact_lock_shared({Writing}, hashtext($1))";

    /// <summary>The number of the release, or 0 when it is none.</summary>
    public int Release => release;

    /// <summary>Reads something. It goes on while another release is being made, until that changes a table that it needs.</summary>
    /// <param name="read">Changes nothing, since it can be asked twice.</param>
    /// <exception cref="OldReleaseException">There is a newer release.</exception>
    public async Task<T> ReadAsync<T>(Func<NpgsqlConnection, Task<T>> read, CancellationToken cancel)
    {
        await using var connection = await source.OpenConnectionAsync(cancel);
        while (true)
        {
            if (!await IsNewestAsync(connection, cancel))
            {
                throw new OldReleaseException();
            }

            try
            {
                return await read(connection);
            }
            catch (PostgresException problem) when (problem.SqlState == PostgresErrorCodes.DeadlockDetected)
            {
                // This and the making of a release waited for each other, and PostgreSQL has ended this one.
            }
            catch (PostgresException problem) when (problem.SqlState is PostgresErrorCodes.UndefinedColumn or PostgresErrorCodes.UndefinedTable)
            {
                // A newer release, which came just after the question, has removed something. Nothing else may.
                if (await IsNewestAsync(connection, cancel))
                {
                    throw;
                }
            }
        }
    }

    /// <summary>Writes something in a transaction, all of it or nothing. Until it ends, nobody can make another release.</summary>
    /// <exception cref="OldReleaseException">There is a newer release. Nothing was written.</exception>
    public async Task<T> WriteAsync<T>(Func<NpgsqlConnection, Task<T>> write, CancellationToken cancel)
    {
        await using var connection = await source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await using (var batch = new NpgsqlBatch(connection))
        {
            // Two statements, so that the second sees what was released while the first waited.
            foreach (var one in (string[])[_withOthers, Releases.NewestNumber])
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand(one) { Parameters = { new() { Value = application } } });
            }

            await using var reader = await batch.ExecuteReaderAsync(cancel);
            await reader.NextResultAsync(cancel);
            await reader.ReadAsync(cancel);
            if (reader.GetInt32(0) != release)
            {
                throw new OldReleaseException();
            }
        }

        var written = await write(connection);
        await transaction.CommitAsync(cancel);
        return written;
    }

    /// <summary>
    /// For what no release says anything about: who somebody is, and that their session begins or ends. What a session is
    /// worth is asked with each thing that is done in it. And whoever signs out is signed out, whatever else happens.
    /// </summary>
    public async Task<T> OfNoReleaseAsync<T>(Func<NpgsqlConnection, Task<T>> use, CancellationToken cancel)
    {
        await using var connection = await source.OpenConnectionAsync(cancel);
        return await use(connection);
    }

    private async Task<bool> IsNewestAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var ask = new NpgsqlCommand(Releases.NewestNumber, connection) { Parameters = { new() { Value = application } } };
        return await ask.ExecuteScalarAsync(cancel) is int newest && newest == release;
    }
}

/// <summary>Somebody came with a release that is no longer the newest. Nothing was read or written.</summary>
public sealed class OldReleaseException() : Exception("There is a newer release of the application.");
