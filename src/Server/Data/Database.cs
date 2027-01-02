using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>The database of an installation: the people that Slipway knows, the releases of its applications, their records, and what happened to those.</summary>
public sealed class Database : IAsyncDisposable
{
    /// <summary>
    /// Begins a transaction that makes tables. Of two who do that at once, the second waits here and then finds what
    /// the first has done. Any number will do, as long as nothing else in this database locks it.
    /// </summary>
    internal const string OneAtATime = "SELECT pg_advisory_xact_lock(1397508432)";

    private readonly NpgsqlDataSource _source;

    private Database(NpgsqlDataSource source) => _source = source;

    /// <summary>Opens a database and makes the tables of Slipway itself.</summary>
    /// <exception cref="RefusedApplicationException">The database cannot be used.</exception>
    public static async Task<Database> OpenAsync(string database, CancellationToken cancel = default)
    {
        var source = Using(() => NpgsqlDataSource.Create(database));
        try
        {
            await UsingAsync(async () =>
            {
                // The commands of a batch run in one transaction.
                await using var batch = source.CreateBatch();
                batch.BatchCommands.Add(new NpgsqlBatchCommand(OneAtATime));
                foreach (var one in (string[])[.. Accounts.Tables, People.Table, StudioRights.Table, .. History.Tables, .. Releases.Tables, Counter.Table, Counter.MakeOrder])
                {
                    batch.BatchCommands.Add(new NpgsqlBatchCommand(one));
                }

                return await batch.ExecuteNonQueryAsync(cancel);
            });
            return new Database(source);
        }
        catch
        {
            await source.DisposeAsync();
            throw;
        }
    }

    /// <param name="release">The release in which it is so.</param>
    public People PeopleOf(Application application, ReleaseMark release) => new(application, new DataOfRelease(_source, application.Name, release), new Sql(application.Name));

    public Accounts Accounts => new(_source);

    public StudioRights RightsOf(string application) => new(application, _source);

    public Releases ReleasesOf(string application) => new(application, _source);

    /// <returns>The newest release, or the default when nothing is released. Nobody can cancel that, for the reason that <see cref="Accounts.EndSessionAsync"/> gives.</returns>
    public async Task<ReleaseMark> NewestOfAsync(string application)
    {
        await using var command = _source.CreateCommand(Releases.NewestMark);
        command.Parameters.Add(new() { Value = application });
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        return await Releases.MarkAsync(reader, CancellationToken.None);
    }

    /// <summary>Makes the tables of an application fit its newest release. Nobody can release another one meanwhile.</summary>
    /// <param name="read">Gives the application, or refuses it. It gets null when nothing is released.</param>
    /// <exception cref="RefusedApplicationException">Something stands in the way. Nothing was changed.</exception>
    public Task<ReleasedApplication> FitAsync(string name, Func<Release?, Application> read, CancellationToken cancel = default) => InTurnAsync(async connection =>
    {
        var release = await Releases.NewestAsync(connection, name, cancel);
        var application = read(release);
        var mark = release?.Mark ?? default;
        return new ReleasedApplication(mark, application, await FitAsync(application, mark, connection, cancel), PeopleOf(application, mark));
    }, cancel);

    /// <summary>Releases an application and makes its tables fit it, unless the newest release has the very same files.</summary>
    /// <param name="files">Those from which it was read.</param>
    /// <param name="by">Who does it, or null when a command does.</param>
    /// <param name="seen">The newest release when they decided it, or null when that is no matter.</param>
    /// <returns>The newest release now, and the one before it, which is the same when nothing was released.</returns>
    /// <exception cref="RefusedApplicationException">Something stands in the way. Nothing was changed or released.</exception>
    /// <exception cref="OldReleaseException">There is a newer release than the one that was seen. Nothing was changed or released.</exception>
    public Task<(Release Newest, Release? Before)> ReleaseAsync(Application application, IReadOnlyDictionary<string, string> files, Guid? by = null, ReleaseMark? seen = null, CancellationToken cancel = default) => InTurnAsync(async connection =>
    {
        // Whoever writes something has done so by the release before, or finds the new one. This comes before any table is locked,
        // or a writer and this could wait for each other.
        await using (var alone = new NpgsqlCommand(DataOfRelease.Alone, connection) { Parameters = { new() { Value = application.Name } } })
        {
            await alone.ExecuteNonQueryAsync(cancel);
        }

        var before = await Releases.NewestAsync(connection, application.Name, cancel);
        if (seen is { } last && last != (before?.Mark ?? default))
        {
            throw new OldReleaseException();
        }

        if (before is not null && FileChanges.Between(before.Files, files).None)
        {
            return (before, before);
        }

        // Only the tables count here. Nothing is done with the records that come with them, so they need no release.
        await FitAsync(application, default, connection, cancel);
        return (await Releases.AddAsync(connection, application.Name, (before?.Number ?? 0) + 1, files, by, cancel), before);
    }, cancel);

    /// <summary>Does something in a transaction while nobody else makes tables or releases. When it fails, nobody ever sees what it changed.</summary>
    private Task<T> InTurnAsync<T>(Func<NpgsqlConnection, Task<T>> run, CancellationToken cancel) => UsingAsync(async () =>
    {
        await using var connection = await _source.OpenConnectionAsync(cancel);
        while (true)
        {
            await using var transaction = await connection.BeginTransactionAsync(cancel);
            try
            {
                await using (var wait = new NpgsqlCommand(OneAtATime, connection))
                {
                    await wait.ExecuteNonQueryAsync(cancel);
                }

                var done = await run(connection);
                await transaction.CommitAsync(cancel);
                return done;
            }
            catch (PostgresException problem) when (problem.SqlState == PostgresErrorCodes.DeadlockDetected)
            {
                // This and somebody who reads from several tables waited for each other, and PostgreSQL has ended this one.
            }
        }
    });

    private async Task<Records> FitAsync(Application application, ReleaseMark release, NpgsqlConnection connection, CancellationToken cancel)
    {
        var sql = new Sql(application.Name);
        var language = await OrderOfAsync(application.Languages[0], connection, cancel);
        var orders = new Orders(application, sql, language, await VersionOfAsync(language, connection, cancel));
        var (unique, problems) = await new Tables(application, sql, orders, connection).FitAsync(cancel);
        return problems.Count == 0
            ? new Records(application, new DataOfRelease(_source, application.Name, release), sql, orders, language, unique)
            : throw new RefusedApplicationException(problems);
    }

    public ValueTask DisposeAsync() => _source.DisposeAsync();

    /// <summary>What PostgreSQL calls the order of a language, or the order that it has for all others.</summary>
    private static async Task<string> OrderOfAsync(string language, NpgsqlConnection connection, CancellationToken cancel)
    {
        const string Others = "und-x-icu";
        var own = $"{language}-x-icu";
        await using var command = new NpgsqlCommand("SELECT 1 FROM pg_collation WHERE collname = $1", connection) { Parameters = { new() { Value = own } } };
        return await command.ExecuteScalarAsync(cancel) is null ? Others : own;
    }

    /// <summary>The version in which PostgreSQL has the order of a language and that of numbers.</summary>
    private static async Task<string> VersionOfAsync(string language, NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT concat_ws(' ', pg_collation_actual_version('\"{language}\"'::regcollation), pg_collation_actual_version('{Counter.Order}'::regcollation))", connection);
        return (string)(await command.ExecuteScalarAsync(cancel))!;
    }

    private static async Task<T> UsingAsync<T>(Func<Task<T>> use)
    {
        try
        {
            return await use();
        }
        catch (NpgsqlException problem)
        {
            throw CannotBeUsed(problem);
        }
    }

    private static T Using<T>(Func<T> use)
    {
        try
        {
            return use();
        }
        catch (ArgumentException problem)
        {
            throw CannotBeUsed(problem);
        }
    }

    private static RefusedApplicationException CannotBeUsed(Exception problem) =>
        new([new Problem(ProblemCode.Database, "", "", $"The database cannot be used. {problem.Message}")]);
}

/// <summary>An application as one release describes it, with the only ways to its records and to the roles that people have in it.</summary>
/// <param name="Release">The default when it is none.</param>
public sealed record ReleasedApplication(ReleaseMark Release, Application Application, Records Records, People People);
