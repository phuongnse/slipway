using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The records of an application. This is the one way to them, and all that it does is done for a person: it asks what
/// their roles allow before anything else, and keeps who changed what.
/// </summary>
public sealed class Records
{
    public const int PageSize = 50;

    private readonly Application _application;
    private readonly NpgsqlDataSource _source;
    private readonly Sql _sql;
    private readonly string _order;
    private readonly IReadOnlyDictionary<string, string> _unique;

    internal Records(Application application, NpgsqlDataSource source, Sql sql, string order, IReadOnlyDictionary<string, string> unique)
    {
        _application = application;
        _sql = sql;
        _order = order;
        _source = source;
        _unique = unique;
    }

    /// <param name="page">Which page, from 0.</param>
    /// <exception cref="RefusedRecordException">No role allows it, or there is no such field to sort by.</exception>
    public async Task<RecordPage> ListAsync(Person person, string entity, RecordOrder order = default, int page = 0, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        var fields = Allowed(person, RecordAction.Read, entity).Fields;
        var by = order.By is null ? fields[0] : fields.FirstOrDefault(field => field.Name == order.By)
            ?? throw new RefusedRecordException(Refusal.Values, [new FieldProblem(order.By, FieldProblemCode.Unknown)]);
        await using var command = _source.CreateCommand(
            $"""
            SELECT count(*) FROM {_sql.Table(entity)};
            SELECT {ColumnsOf(fields)} FROM {_sql.Table(entity)}
            ORDER BY {OrderOf(by)} {(order.Descending ? "DESC" : "ASC")} NULLS LAST, {Sql.Id} LIMIT {PageSize} OFFSET {(long)page * PageSize}
            """);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var total = reader.GetInt64(0);
        await reader.NextResultAsync(cancel);
        var records = new List<Record>();
        while (await reader.ReadAsync(cancel))
        {
            records.Add(Read(reader, fields));
        }

        return new RecordPage(records, total);
    }

    /// <exception cref="RefusedRecordException">No role allows it, or the record is gone.</exception>
    public async Task<Record> FindAsync(Person person, string entity, Guid id, CancellationToken cancel = default)
    {
        var fields = Allowed(person, RecordAction.Read, entity).Fields;
        await using var command = Command($"SELECT {ColumnsOf(fields)} FROM {_sql.Table(entity)} WHERE {Sql.Id} = $1", [id]);
        return await FoundAsync(command, fields, cancel);
    }

    /// <exception cref="RefusedRecordException">No role allows it, or some values are wrong.</exception>
    public async Task<RecordVersion> CreateAsync(Person person, string entity, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var made = new RecordVersion(Guid.CreateVersion7(), 1);
        var values = await CheckedAsync(entity, made.Id, Allowed(person, RecordAction.Create, entity).Fields, entered, cancel);
        var columns = string.Concat(values.Keys.Select(field => $", {Sql.Column(field)}"));
        var places = string.Concat(values.Keys.Select((_, index) => $", ${index + 3}"));
        var changes = values.Where(value => value.Value is not null).ToDictionary(value => value.Key, value => new Change(null, Entry.TextOf(value.Value)));
        await using var batch = _source.CreateBatch();
        await WriteAsync(
            batch, $"INSERT INTO {_sql.Table(entity)} ({Sql.Id}, {Sql.Version}{columns}) VALUES ($1, $2{places})", [made.Id, made.Version, .. values.Values],
            History.Entry(_application.Name, entity, made, person, changes), cancel);
        return made;
    }

    /// <param name="seen">The record as the person saw it. When it has changed since, nothing is written.</param>
    /// <param name="entered">Only the fields that are to change.</param>
    /// <returns>The version that the record has now, which is the one that was seen when every value is as it was.</returns>
    /// <exception cref="RefusedRecordException">No role allows it, some values are wrong, or the record is gone or has changed.</exception>
    public async Task<RecordVersion> UpdateAsync(
        Person person, string entity, RecordVersion seen, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var fields = Allowed(person, RecordAction.Update, entity).Fields.Where(field => entered.ContainsKey(field.Name)).ToList();
        var values = await CheckedAsync(entity, seen.Id, fields, entered, cancel);
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // Nobody else can change it from here on, so what is read now is what the change replaces.
        await using var command = Command($"SELECT {ColumnsOf(fields)} FROM {_sql.Table(entity)} WHERE {Sql.Id} = $1 FOR UPDATE", [seen.Id], connection);
        var before = await FoundAsync(command, fields, cancel);
        if (before.Version != seen)
        {
            throw new RefusedRecordException(Refusal.Changed, []);
        }

        var changes = values.Select(value => (Field: value.Key, Change: new Change(before.Values[value.Key], Entry.TextOf(value.Value))))
            .Where(value => value.Change.Old != value.Change.New).ToDictionary(value => value.Field, value => value.Change);
        if (changes.Count == 0)
        {
            return seen;
        }

        var made = seen with { Version = seen.Version + 1 };
        var sets = string.Concat(changes.Keys.Select((field, index) => $", {Sql.Column(field)} = ${index + 3}"));
        await using var batch = new NpgsqlBatch(connection);
        await WriteAsync(
            batch, $"UPDATE {_sql.Table(entity)} SET {Sql.Version} = $2{sets} WHERE {Sql.Id} = $1", [made.Id, made.Version, .. changes.Keys.Select(field => values[field])],
            History.Entry(_application.Name, entity, made, person, changes), cancel);
        await transaction.CommitAsync(cancel);
        return made;
    }

    private static string ColumnsOf(IReadOnlyList<Field> fields) =>
        string.Join(", ", fields.Select(field => Sql.Column(field.Name)).Prepend(Sql.Version).Prepend(Sql.Id));

    /// <summary>Texts as the language has them, whole numbers by size, and choices as the application lists them.</summary>
    private string OrderOf(Field field) => field.Type switch
    {
        FieldType.Text => $"{Sql.Column(field.Name)} COLLATE \"{_order}\"",
        FieldType.Integer => Sql.Column(field.Name),
        FieldType.Choice => $"array_position(ARRAY[{string.Join(", ", field.Choices.Select(choice => $"'{choice.Name}'"))}], {Sql.Column(field.Name)})",
        _ => throw new InvalidOperationException($"Nothing says the order of a field of type {field.Type}."),
    };

    private static async Task<Record> FoundAsync(NpgsqlCommand command, IReadOnlyList<Field> fields, CancellationToken cancel)
    {
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel) ? Read(reader, fields) : throw new RefusedRecordException(Refusal.NotFound, []);
    }

    /// <summary>Reads the columns that <see cref="ColumnsOf"/> names.</summary>
    private static Record Read(NpgsqlDataReader reader, IReadOnlyList<Field> fields) => new(
        new RecordVersion(reader.GetGuid(0), reader.GetInt64(1)),
        fields.Index().ToDictionary(field => field.Item.Name, field => Entry.TextOf(reader.GetValue(field.Index + 2))));

    private Entity Allowed(Person person, RecordAction action, string entity) =>
        _application.May(person.Roles, action, entity) ? _application.Entities[entity] : throw new RefusedRecordException(Refusal.NotAllowed, []);

    private async Task<Dictionary<string, object?>> CheckedAsync(string entity, Guid id, IEnumerable<Field> fields, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel)
    {
        var (values, problems) = Entry.Read(fields, entered);

        // Asked here too, so that a value that is taken is told together with all else that is wrong.
        foreach (var field in _application.Entities[entity].Fields.Where(field => field.Unique && values.GetValueOrDefault(field.Name) is not null))
        {
            await using var command = Command($"SELECT 1 FROM {_sql.Table(entity)} WHERE {Sql.Column(field.Name)} = $1 AND {Sql.Id} <> $2", [values[field.Name], id]);
            if (await command.ExecuteScalarAsync(cancel) is not null)
            {
                problems.Add(new FieldProblem(field.Name, FieldProblemCode.Taken));
            }
        }

        return problems.Count == 0 ? values : throw new RefusedRecordException(Refusal.Values, problems);
    }

    /// <summary>Writes a record together with its entry in the history: both, or neither.</summary>
    private async Task WriteAsync(NpgsqlBatch batch, string sql, IEnumerable<object?> values, NpgsqlBatchCommand entry, CancellationToken cancel)
    {
        // The commands of a batch run in one transaction, whether or not one has begun already.
        var record = new NpgsqlBatchCommand(sql);
        Add(record.Parameters, values);
        batch.BatchCommands.Add(record);
        batch.BatchCommands.Add(entry);
        try
        {
            await batch.ExecuteNonQueryAsync(cancel);
        }
        catch (PostgresException problem) when (problem.SqlState == PostgresErrorCodes.UniqueViolation && _unique.TryGetValue(problem.ConstraintName ?? "", out var field))
        {
            // Somebody else wrote the same value after it was checked.
            throw new RefusedRecordException(Refusal.Values, [new FieldProblem(field, FieldProblemCode.Taken)]);
        }
    }

    /// <param name="connection">The one whose transaction it belongs to, if there is one.</param>
    private NpgsqlCommand Command(string sql, IEnumerable<object?> values, NpgsqlConnection? connection = null)
    {
        var command = connection is null ? _source.CreateCommand(sql) : new NpgsqlCommand(sql, connection);
        Add(command.Parameters, values);
        return command;
    }

    private static void Add(NpgsqlParameterCollection parameters, IEnumerable<object?> values)
    {
        foreach (var value in values)
        {
            parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }
    }
}

/// <summary>A record as it was at some time. Each change gives it the next version.</summary>
public sealed record RecordVersion(Guid Id, long Version);

/// <param name="Values">The value of each field, or null when it has none.</param>
public sealed record Record(RecordVersion Version, IReadOnlyDictionary<string, string?> Values);

/// <summary>In which order records are listed, as the first language of the application has it. Records without a value come last.</summary>
/// <param name="By">A field, or nothing for the first one.</param>
public readonly record struct RecordOrder(string? By, bool Descending);

/// <param name="Total">How many records there are on all pages.</param>
public sealed record RecordPage(IReadOnlyList<Record> Records, long Total);
