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

    /// <summary>How many a search gives at most. Whoever does not find theirs among them types more of it.</summary>
    public const int MostFound = 20;

    // What a query calls the table that it is about.
    private const string Own = "own";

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
            {Select(entity, fields)}
            ORDER BY {string.Concat(OrderOf(by).Select(part => $"{part} {(order.Descending ? "DESC" : "ASC")} NULLS LAST, "))}{Own}.{Sql.Id} LIMIT {PageSize} OFFSET {(long)page * PageSize}
            """);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var total = reader.GetInt64(0);
        await reader.NextResultAsync(cancel);
        var records = new List<Record>();
        while (await reader.ReadAsync(cancel))
        {
            records.Add(Read(reader, fields, ReferencesAmong(fields)));
        }

        return new RecordPage(records, total);
    }

    /// <exception cref="RefusedRecordException">No role allows it, or the record is gone.</exception>
    public async Task<Record> FindAsync(Person person, string entity, Guid id, CancellationToken cancel = default)
    {
        var fields = Allowed(person, RecordAction.Read, entity).Fields;
        await using var command = Command($"{Select(entity, fields)} WHERE {Own}.{Sql.Id} = $1", [id]);
        return await FoundAsync(command, fields, ReferencesAmong(fields), cancel);
    }

    /// <summary>Finds the records that another one could refer to, by what people see of them.</summary>
    /// <param name="search">Words, or parts of them, that all have to be there. None finds every record.</param>
    /// <returns>The first ones, in the order of what people see.</returns>
    /// <exception cref="RefusedRecordException">No role allows it, or no record refers to one of these.</exception>
    public async Task<IReadOnlyList<FoundRecord>> SearchAsync(Person person, string entity, string search, CancellationToken cancel = default)
    {
        var shownBy = Allowed(person, RecordAction.Read, entity).ShownBy;
        if (shownBy.Count == 0)
        {
            throw new RefusedRecordException(Refusal.NotFound, []);
        }

        if (Entry.Kept(search) is not { } kept)
        {
            return [];
        }

        // Without a meaning of their own, these three are what somebody typed.
        var words = kept.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => $"%{word.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal)}%").ToArray();
        var text = TextOf(entity, Own);
        await using var command = Command(
            $"""
            SELECT {Own}.{Sql.Id}, {text} FROM {_sql.Table(entity)} {Own} WHERE {text} COLLATE "{_order}" ILIKE ALL ($1)
            ORDER BY {string.Join(", ", ShownIn(entity, Own))}, {Own}.{Sql.Id} LIMIT {MostFound}
            """, [words]);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var found = new List<FoundRecord>();
        while (await reader.ReadAsync(cancel))
        {
            found.Add(new FoundRecord(reader.GetGuid(0), reader.GetString(1)));
        }

        return found;
    }

    /// <exception cref="RefusedRecordException">No role allows it, or some values are wrong.</exception>
    public async Task<RecordVersion> CreateAsync(Person person, string entity, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var made = new RecordVersion(Guid.CreateVersion7(), 1);
        var fields = Allowed(person, RecordAction.Create, entity).Fields;
        var values = await CheckedAsync(entity, made.Id, fields.Where(field => field.IsEntered), entered, cancel);
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // As late as can be, since others wait for theirs from here on.
        foreach (var field in fields.Where(field => field.Type == FieldType.AutoNumber))
        {
            values[field.Name] = await Counter.NextAsync(connection, _application, _sql, entity, field, cancel);
        }

        var columns = string.Concat(values.Keys.Select(field => $", {Sql.Column(field)}"));
        var places = string.Concat(values.Keys.Select((_, index) => $", ${index + 3}"));
        var changes = values.Where(value => value.Value is not null).ToDictionary(value => value.Key, value => new Change(null, Entry.TextOf(value.Value)));
        await using var batch = new NpgsqlBatch(connection);
        await WriteAsync(
            batch, $"INSERT INTO {_sql.Table(entity)} ({Sql.Id}, {Sql.Version}{columns}) VALUES ($1, $2{places})", [made.Id, made.Version, .. values.Values],
            History.Entry(_application.Name, entity, made, person, changes), cancel);
        await transaction.CommitAsync(cancel);
        return made;
    }

    /// <param name="seen">The record as the person saw it. When it has changed since, nothing is written.</param>
    /// <param name="entered">Only the fields that are to change.</param>
    /// <returns>The version that the record has now, which is the one that was seen when every value is as it was.</returns>
    /// <exception cref="RefusedRecordException">No role allows it, some values are wrong, or the record is gone or has changed.</exception>
    public async Task<RecordVersion> UpdateAsync(
        Person person, string entity, RecordVersion seen, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var fields = Allowed(person, RecordAction.Update, entity).Fields.Where(field => field.IsEntered && entered.ContainsKey(field.Name)).ToList();
        var values = await CheckedAsync(entity, seen.Id, fields, entered, cancel);
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // Nobody else can change it from here on, so what is read now is what the change replaces. Others can still refer to
        // it, which FOR UPDATE would not let them.
        await using var command = Command($"SELECT {ColumnsOf(fields)} FROM {_sql.Table(entity)} WHERE {Sql.Id} = $1 FOR NO KEY UPDATE", [seen.Id], connection);
        var before = await FoundAsync(command, fields, [], cancel);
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

    /// <summary>Selects records together with the text of each one that they refer to, which stands after their own columns.</summary>
    private string Select(string entity, IReadOnlyList<Field> fields)
    {
        var references = ReferencesAmong(fields);
        var columns = fields.Select(field => Sql.Column(field.Name)).Prepend(Sql.Version).Prepend(Sql.Id).Select(column => $"{Own}.{column}")
            .Concat(references.Select(field => TextOf(field.To!, Joined(field))));
        var joins = references.Select(field => $" LEFT JOIN {_sql.Table(field.To!)} {Joined(field)} ON {Joined(field)}.{Sql.Id} = {Own}.{Sql.Column(field.Name)}");
        return $"SELECT {string.Join(", ", columns)} FROM {_sql.Table(entity)} {Own}{string.Concat(joins)}";
    }

    private static List<Field> ReferencesAmong(IReadOnlyList<Field> fields) => [.. fields.Where(field => field.Type == FieldType.Reference)];

    /// <summary>What a query calls the table that a field refers to. Two fields can refer to the same one.</summary>
    private static string Joined(Field field) => $"\"to {field.Name}\"";

    /// <summary>What people see of a record where another refers to it.</summary>
    private string TextOf(string entity, string table) =>
        $"concat_ws(' · ', {string.Join(", ", _application.Entities[entity].ShownBy.Select(field => $"{table}.{Sql.Column(field)}"))})";

    /// <summary>The order of what people see of a record where another refers to it.</summary>
    private IEnumerable<string> ShownIn(string entity, string table) =>
        _application.Entities[entity].ShownBy.SelectMany(name => OrderOf(_application.Entities[entity].Fields.Single(field => field.Name == name), table));

    /// <summary>Texts as the language has them, whole numbers and the numbers of records by size, choices as the application lists them, and references by what is seen of them.</summary>
    private IEnumerable<string> OrderOf(Field field, string table = Own)
    {
        var column = $"{table}.{Sql.Column(field.Name)}";
        return field.Type switch
        {
            FieldType.Text => [$"{column} COLLATE \"{_order}\""],
            FieldType.Integer => [column],
            FieldType.Choice => [$"array_position(ARRAY[{string.Join(", ", field.Choices.Select(choice => $"'{choice.Name}'"))}], {column})"],
            FieldType.AutoNumber => [$"{column} COLLATE {Counter.Order}"],
            FieldType.Reference => ShownIn(field.To!, Joined(field)),
            _ => throw new InvalidOperationException($"Nothing says the order of a field of type {field.Type}."),
        };
    }

    private static async Task<Record> FoundAsync(NpgsqlCommand command, IReadOnlyList<Field> fields, IReadOnlyList<Field> references, CancellationToken cancel)
    {
        await using var reader = await command.ExecuteReaderAsync(cancel);
        return await reader.ReadAsync(cancel) ? Read(reader, fields, references) : throw new RefusedRecordException(Refusal.NotFound, []);
    }

    /// <summary>Reads the columns that <see cref="ColumnsOf"/> names, or those of <see cref="Select"/> when there are references.</summary>
    private static Record Read(NpgsqlDataReader reader, IReadOnlyList<Field> fields, IReadOnlyList<Field> references)
    {
        var values = fields.Index().ToDictionary(field => field.Item.Name, field => Entry.TextOf(reader.GetValue(field.Index + 2)));
        return new Record(
            new RecordVersion(reader.GetGuid(0), reader.GetInt64(1)),
            values,
            references.Index().Where(field => values[field.Item.Name] is not null).ToDictionary(field => field.Item.Name, field => reader.GetString(field.Index + 2 + fields.Count)));
    }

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

        // No record ever goes away, so one that is there now still is when this is written.
        foreach (var field in ReferencesAmong(_application.Entities[entity].Fields).Where(field => values.GetValueOrDefault(field.Name) is not null))
        {
            await using var command = Command($"SELECT 1 FROM {_sql.Table(field.To!)} WHERE {Sql.Id} = $1", [values[field.Name]]);
            if (await command.ExecuteScalarAsync(cancel) is null)
            {
                problems.Add(new FieldProblem(field.Name, FieldProblemCode.NotARecord));
            }
        }

        return problems.Count == 0 ? values : throw new RefusedRecordException(Refusal.Values, problems);
    }

    /// <summary>Writes a record together with its entry in the history.</summary>
    /// <param name="batch">In a transaction, so that both are written or neither.</param>
    private async Task WriteAsync(NpgsqlBatch batch, string sql, IEnumerable<object?> values, NpgsqlBatchCommand entry, CancellationToken cancel)
    {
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

/// <param name="Values">The value of each field, or null when it has none. That of a reference is the id of the other record.</param>
/// <param name="References">What people see of each record that this one refers to, by the field that does.</param>
public sealed record Record(RecordVersion Version, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string> References);

/// <param name="Text">What people see of it.</param>
public sealed record FoundRecord(Guid Id, string Text);

/// <summary>In which order records are listed, as the first language of the application has it. Records without a value come last.</summary>
/// <param name="By">A field, or nothing for the first one.</param>
public readonly record struct RecordOrder(string? By, bool Descending);

/// <param name="Total">How many records there are on all pages.</param>
public sealed record RecordPage(IReadOnlyList<Record> Records, long Total);
