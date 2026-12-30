using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The records of an application. This is the one way to them, and all that it does is done for somebody with some
/// roles: it asks what those allow before anything else.
/// </summary>
public sealed class Records : IAsyncDisposable
{
    public const int PageSize = 50;

    private readonly Application _application;
    private readonly NpgsqlDataSource _source;
    private readonly IReadOnlyDictionary<string, string> _unique;

    private Records(Application application, NpgsqlDataSource source, IReadOnlyDictionary<string, string> unique)
    {
        _application = application;
        _source = source;
        _unique = unique;
    }

    /// <summary>Opens a database and makes it fit the application.</summary>
    /// <returns>The records, or everything that stands in the way. Nothing was changed then.</returns>
    public static async Task<(Records? Records, IReadOnlyList<Problem> Problems)> OpenAsync(string database, Application application, CancellationToken cancel = default)
    {
        NpgsqlDataSource? source = null;
        NpgsqlConnection connection;
        try
        {
            source = NpgsqlDataSource.Create(database);
            connection = await source.OpenConnectionAsync(cancel);
        }
        catch (Exception problem) when (problem is NpgsqlException or ArgumentException)
        {
            await (source?.DisposeAsync() ?? default);
            return (null, [new Problem(ProblemCode.Database, "", "", $"The database cannot be opened. {problem.Message}")]);
        }

        IReadOnlyDictionary<string, string> unique;
        IReadOnlyList<Problem> problems;
        try
        {
            await using (connection)
            {
                (unique, problems) = await new Tables(application, connection).FitAsync(cancel);
            }
        }
        catch
        {
            await source.DisposeAsync();
            throw;
        }

        if (problems.Count > 0)
        {
            await source.DisposeAsync();
            return (null, problems);
        }

        return (new Records(application, source, unique), []);
    }

    /// <param name="page">Which page, from 0. The records are in the order of their first field.</param>
    /// <exception cref="RefusedRecordException">No role allows it.</exception>
    public async Task<RecordPage> ListAsync(IReadOnlyCollection<string> roles, string entity, int page = 0, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        var fields = Allowed(roles, RecordAction.Read, entity).Fields;
        var columns = string.Join(", ", fields.Select(field => Sql.Column(field.Name)));
        await using var command = _source.CreateCommand(
            $"""
            SELECT count(*) FROM {Sql.Table(entity)};
            SELECT {Sql.Id}, {Sql.Version}, {columns} FROM {Sql.Table(entity)}
            ORDER BY {Sql.Column(fields[0].Name)}, {Sql.Id} LIMIT {PageSize} OFFSET {(long)page * PageSize}
            """);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var total = reader.GetInt64(0);
        await reader.NextResultAsync(cancel);
        var records = new List<Record>();
        while (await reader.ReadAsync(cancel))
        {
            var values = new Dictionary<string, string?>();
            foreach (var (index, field) in fields.Index())
            {
                values[field.Name] = await reader.IsDBNullAsync(index + 2, cancel) ? null : reader.GetString(index + 2);
            }

            records.Add(new Record(new RecordVersion(reader.GetGuid(0), reader.GetInt64(1)), values));
        }

        return new RecordPage(records, total);
    }

    /// <exception cref="RefusedRecordException">No role allows it, or some values are wrong.</exception>
    public async Task<RecordVersion> CreateAsync(IReadOnlyCollection<string> roles, string entity, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var id = Guid.CreateVersion7();
        var values = await CheckedAsync(entity, id, Allowed(roles, RecordAction.Create, entity).Fields, entered, cancel);
        var columns = string.Concat(values.Keys.Select(field => $", {Sql.Column(field)}"));
        var places = string.Concat(values.Keys.Select((_, index) => $", ${index + 2}"));
        await WriteAsync($"INSERT INTO {Sql.Table(entity)} ({Sql.Id}, {Sql.Version}{columns}) VALUES ($1, 1{places})", [id, .. values.Values], cancel);
        return new RecordVersion(id, 1);
    }

    /// <param name="seen">The record as the person saw it. When it has changed since, nothing is written.</param>
    /// <param name="entered">Only the fields that are to change.</param>
    /// <exception cref="RefusedRecordException">No role allows it, some values are wrong, or the record is gone or has changed.</exception>
    public async Task<RecordVersion> UpdateAsync(
        IReadOnlyCollection<string> roles, string entity, RecordVersion seen, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var fields = Allowed(roles, RecordAction.Update, entity).Fields.Where(field => entered.ContainsKey(field.Name));
        var values = await CheckedAsync(entity, seen.Id, fields, entered, cancel);
        var changes = string.Concat(values.Keys.Select((field, index) => $", {Sql.Column(field)} = ${index + 3}"));
        if (await WriteAsync(
            $"UPDATE {Sql.Table(entity)} SET {Sql.Version} = {Sql.Version} + 1{changes} WHERE {Sql.Id} = $1 AND {Sql.Version} = $2", [seen.Id, seen.Version, .. values.Values], cancel) == 0)
        {
            await using var command = Command($"SELECT 1 FROM {Sql.Table(entity)} WHERE {Sql.Id} = $1", [seen.Id]);
            throw new RefusedRecordException(await command.ExecuteScalarAsync(cancel) is null ? Refusal.NotFound : Refusal.Changed, []);
        }

        return seen with { Version = seen.Version + 1 };
    }

    public ValueTask DisposeAsync() => _source.DisposeAsync();

    private Entity Allowed(IReadOnlyCollection<string> roles, RecordAction action, string entity) =>
        _application.May(roles, action, entity) ? _application.Entities[entity] : throw new RefusedRecordException(Refusal.NotAllowed, []);

    private async Task<Dictionary<string, string?>> CheckedAsync(string entity, Guid id, IEnumerable<Field> fields, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel)
    {
        var (values, problems) = Entry.Read(fields, entered);

        // Asked here too, so that a value that is taken is told together with all else that is wrong.
        foreach (var field in _application.Entities[entity].Fields.Where(field => field.Unique && values.GetValueOrDefault(field.Name) is not null))
        {
            await using var command = Command($"SELECT 1 FROM {Sql.Table(entity)} WHERE {Sql.Column(field.Name)} = $1 AND {Sql.Id} <> $2", [values[field.Name], id]);
            if (await command.ExecuteScalarAsync(cancel) is not null)
            {
                problems.Add(new FieldProblem(field.Name, FieldProblemCode.Taken));
            }
        }

        return problems.Count == 0 ? values : throw new RefusedRecordException(Refusal.Values, problems);
    }

    private async Task<int> WriteAsync(string sql, IEnumerable<object?> values, CancellationToken cancel)
    {
        await using var command = Command(sql, values);
        try
        {
            return await command.ExecuteNonQueryAsync(cancel);
        }
        catch (PostgresException problem) when (problem.SqlState == PostgresErrorCodes.UniqueViolation && _unique.TryGetValue(problem.ConstraintName ?? "", out var field))
        {
            // Somebody else wrote the same value after it was checked.
            throw new RefusedRecordException(Refusal.Values, [new FieldProblem(field, FieldProblemCode.Taken)]);
        }
    }

    private NpgsqlCommand Command(string sql, IEnumerable<object?> values)
    {
        var command = _source.CreateCommand(sql);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        return command;
    }
}

/// <summary>A record as it was at some time. Each change gives it the next version.</summary>
public sealed record RecordVersion(Guid Id, long Version);

/// <param name="Values">The value of each field, or null when it has none.</param>
public sealed record Record(RecordVersion Version, IReadOnlyDictionary<string, string?> Values);

/// <param name="Total">How many records there are on all pages.</param>
public sealed record RecordPage(IReadOnlyList<Record> Records, long Total);
