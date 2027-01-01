using System.Data;
using Npgsql;
using Slipway.Model;
using Slipway.Model.Expressions;

// The rows of one kind that somebody entered: the id of each that is there already, and what the database is to keep.
using CheckedRows = System.Collections.Generic.List<(System.Guid? Id, System.Collections.Generic.Dictionary<string, object?> Values)>;

namespace Slipway.Server.Data;

/// <summary>
/// The records of an application. This is the one way to them, and all that it does is done for a person: it asks what
/// their roles allow before anything else, and keeps who changed what.
/// </summary>
public sealed class Records
{
    public const int PageSize = 50;

    public const int HistoryPageSize = 20;

    /// <summary>How many a search gives at most. Whoever does not find theirs among them types more of it.</summary>
    public const int MostFound = 20;

    /// <summary>How many rows of one kind a record can have.</summary>
    public const int MostRows = 500;

    private const string Own = Orders.Own;

    // The columns of a record that are no fields.
    private static readonly string[] _keys = [Sql.Id, Sql.Version];

    private readonly Application _application;
    private readonly NpgsqlDataSource _source;
    private readonly Sql _sql;
    private readonly Orders _orders;
    private readonly string _language;
    private readonly IReadOnlyDictionary<string, string> _unique;

    /// <param name="language">What PostgreSQL calls the order of texts.</param>
    /// <param name="unique">The field behind each unique rule, by the name that the rule has in the database.</param>
    internal Records(Application application, NpgsqlDataSource source, Sql sql, Orders orders, string language, IReadOnlyDictionary<string, string> unique)
    {
        _application = application;
        _sql = sql;
        _orders = orders;
        _language = language;
        _source = source;
        _unique = unique;
    }

    /// <param name="page">Which page, from 0.</param>
    /// <param name="only">The condition for a record to be in the list, or null when all are.</param>
    /// <exception cref="RefusedRecordException">No role allows it, or the entity does not say that its records can be sorted by this.</exception>
    public async Task<RecordPage> ListAsync(Person person, string entity, RecordOrder order = default, int page = 0, Expression? only = null, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        var (_, fields, _, sortedBy, _, _) = Allowed(person, RecordAction.Read, entity);
        var name = order.By ?? sortedBy[0];
        if (!sortedBy.Contains(name))
        {
            throw new RefusedRecordException(Refusal.Values, [new FieldProblem(name, FieldProblemCode.Unknown)]);
        }

        // First which records are on the page, and then all that is shown of these few.
        var (from, by) = _orders.Of(entity, fields.Single(field => field.Name == name), order.Descending);
        var where = only is null ? "" : $" WHERE {SqlCondition.Of(only, Own)}";
        object?[] asking = only?.NamesPerson == true ? [person.Id] : [];
        await using var batch = _source.CreateBatch();
        batch.BatchCommands.Add(Part($"SELECT count(*) FROM {_sql.Table(entity)} {Own}{where}", asking));
        batch.BatchCommands.Add(Part(
            $"""
            {Select(entity, _keys, fields)}
            WHERE {Own}.{Sql.Id} = ANY (ARRAY(SELECT {Own}.{Sql.Id} FROM {from}{where} ORDER BY {by} LIMIT {PageSize} OFFSET {(long)page * PageSize}))
            ORDER BY {by}
            """, asking));
        await using var reader = await batch.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var total = reader.GetInt64(0);
        await reader.NextResultAsync(cancel);
        var records = new List<Record>();
        while (await reader.ReadAsync(cancel))
        {
            var (values, references) = Read(reader, _keys.Length, fields);
            records.Add(new Record(new RecordVersion(reader.GetGuid(0), reader.GetInt64(1)), Entry.TextsOf(values), references, MayUpdate(person, entity, values)));
        }

        return new RecordPage(records, total);
    }

    /// <summary>Finds one record with its rows.</summary>
    /// <exception cref="RefusedRecordException">No role allows it, or the record is gone.</exception>
    public async Task<FullRecord> FindAsync(Person person, string entity, Guid id, CancellationToken cancel = default)
    {
        var (_, fields, shownBy, _, kinds, _) = Allowed(person, RecordAction.Read, entity);
        await using var connection = await _source.OpenConnectionAsync(cancel);

        // All that it reads is as it was at one moment, so the rows are those of this version.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancel);
        await using var command = Command($"{Select(entity, _keys, fields, shownBy.Count > 0 ? TextOf(entity, Own) : "''")} WHERE {Own}.{Sql.Id} = $1", [id], connection);
        FullRecord record;
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            await GoToRecordAsync(reader, cancel);
            var (values, references) = Read(reader, _keys.Length, fields);
            record = new FullRecord(
                new RecordVersion(id, reader.GetInt64(1)),
                Entry.TextsOf(values),
                references,
                MayUpdate(person, entity, values),
                reader.GetString(reader.FieldCount - 1),
                new Dictionary<string, IReadOnlyList<Row>>(),
                [.. _application.Workflows.Where(workflow => workflow.Value.Record == entity
                    && _application.MayRun(person.Roles, workflow.Key) && workflow.Value.Requires.IsTrue(values, person.Id)).Select(workflow => workflow.Key)]);
        }

        var rows = new Dictionary<string, IReadOnlyList<Row>>();
        foreach (var kind in kinds)
        {
            rows.Add(kind.Name, await RowsAsync(connection, entity, kind, id, cancel));
        }

        await transaction.CommitAsync(cancel);
        return record with { Rows = rows };
    }

    /// <summary>Tells what happened to a record. Whoever may see it may see that too.</summary>
    /// <param name="page">Which page, from 0.</param>
    /// <exception cref="RefusedRecordException">No role allows it, or the record is gone.</exception>
    public async Task<HistoryPage> HistoryAsync(Person person, string entity, Guid id, int page = 0, CancellationToken cancel = default)
    {
        var allowed = Allowed(person, RecordAction.Read, entity);
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var command = Command($"SELECT 1 FROM {_sql.Table(entity)} WHERE {Sql.Id} = $1", [id], connection);
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            await GoToRecordAsync(reader, cancel);
        }

        var (entries, total) = await History.ReadAsync(connection, _application.Name, entity, allowed, id, page, HistoryPageSize, cancel);
        var referred = entries.SelectMany(entry => ReferredTo(allowed.Fields, entry.Fields, null).Concat(
            allowed.Rows.SelectMany(kind => entry.Rows.GetValueOrDefault(kind.Name, []).SelectMany(row => ReferredTo(kind.Fields, row.Changes, row.Unchanged)))));
        var references = new Dictionary<string, string>();
        var there = new HashSet<(string? To, Guid Id)>();
        foreach (var group in referred.Distinct().GroupBy(one => one.To))
        {
            var (table, key, text) = Referred(group.Key, Own);
            await using var ask = Command($"SELECT {key}, {text} FROM {table} {Own} WHERE {key} = ANY ($1)", [group.Select(one => one.Id).ToArray()], connection);
            await using var reader = await ask.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                there.Add((group.Key, reader.GetGuid(0)));
                references[reader.GetGuid(0).ToString()] = reader.GetString(1);
            }
        }

        // No record and nobody ever goes away. So an id that is not there is from a time when the field referred to something else.
        return new HistoryPage(
            [.. entries.Select(entry => History.Only(allowed, (field, value) => value is null || !IsReference(field) || there.Contains((field.To, Guid.Parse(value))), entry))],
            references,
            total);

        static IEnumerable<(string? To, Guid Id)> ReferredTo(IReadOnlyList<Field> fields, IReadOnlyDictionary<string, Change> changes, IReadOnlyDictionary<string, string>? unchanged) =>
            ReferencesAmong(fields).SelectMany(field => new[] { changes.GetValueOrDefault(field.Name)?.Old, changes.GetValueOrDefault(field.Name)?.New, unchanged?.GetValueOrDefault(field.Name) }
                .OfType<string>().Select(value => (field.To, Guid.Parse(value))));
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
            SELECT {Own}.{Sql.Id}, {text} FROM {_sql.Table(entity)} {Own} WHERE {text} COLLATE "{_language}" ILIKE ALL ($1)
            ORDER BY {_orders.OfShown(entity)} LIMIT {MostFound}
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
    public async Task<RecordVersion> CreateAsync(Person person, string entity, EnteredRecord entered, CancellationToken cancel = default)
    {
        var made = new RecordVersion(Guid.CreateVersion7(), 1);
        var (_, fields, _, _, kinds, _) = Allowed(person, RecordAction.Create, entity);
        var (values, rows) = await CheckedAsync(entity, made.Id, [.. fields.Where(field => field.IsEntered)], kinds, entered, cancel);
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await using var batch = new NpgsqlBatch(connection);
        await AddRecordAsync(batch, person, entity, made, values, rows, null, cancel);
        await WriteAsync(batch, entity, values.Keys, cancel);
        await transaction.CommitAsync(cancel);
        return made;
    }

    /// <summary>Adds to a batch what makes a new record, after everything about it was found right.</summary>
    /// <param name="batch">In a transaction. Others who want a number of the same kind wait until that ends.</param>
    /// <param name="values">What it has in each field. What is not in it is empty, or as a new record begins.</param>
    /// <param name="rows">All rows of each kind that it has.</param>
    /// <param name="workflow">The one that creates it, or null when somebody adds it.</param>
    private async Task AddRecordAsync(
        NpgsqlBatch batch, Person person, string entity, RecordVersion made, Dictionary<string, object?> values, Dictionary<string, CheckedRows> rows, string? workflow, CancellationToken cancel)
    {
        var (_, fields, _, _, kinds, _) = _application.Entities[entity];
        var all = new Dictionary<string, object?>(values);
        foreach (var field in fields.Where(field => field.Default is not null))
        {
            all.TryAdd(field.Name, field.Default);
        }

        foreach (var field in fields.Where(field => field.Type == FieldType.AutoNumber))
        {
            all[field.Name] = await Counter.NextAsync(batch.Connection!, _application, _sql, entity, field, cancel);
        }

        var changes = Change.Between(null, Entry.TextsOf(all)).ToDictionary(change => change.Key, change => (object)change.Value);
        batch.BatchCommands.Add(Insert(entity, [(Sql.Id, made.Id), (Sql.Version, made.Version)], all));
        foreach (var kind in kinds.Where(kind => rows.ContainsKey(kind.Name)))
        {
            AddRows(batch, entity, kind, made.Id, [], rows[kind.Name], changes);
        }

        batch.BatchCommands.Add(History.Entry(_application.Name, entity, made, person, changes, workflow));
    }

    /// <param name="seen">The record as the person saw it. When it has changed since, nothing is written.</param>
    /// <param name="entered">Only the fields that are to change, and only the kinds of rows. Of such a kind it has all rows, and one that it leaves out is removed.</param>
    /// <returns>The version that the record has now, which is the one that was seen when every value is as it was.</returns>
    /// <exception cref="RefusedRecordException">No role allows it, some values are wrong, or the record is gone, has changed or cannot be updated now.</exception>
    public async Task<RecordVersion> UpdateAsync(Person person, string entity, RecordVersion seen, EnteredRecord entered, CancellationToken cancel = default)
    {
        var all = Allowed(person, RecordAction.Update, entity);
        var fields = all.Fields.Where(field => field.IsEntered && entered.Values.ContainsKey(field.Name)).ToList();
        var kinds = all.Rows.Where(kind => entered.Rows.ContainsKey(kind.Name)).ToList();
        var (values, rows) = await CheckedAsync(entity, seen.Id, fields, kinds, entered, cancel);
        return await ChangeAsync(person, entity, seen, values, rows, null, cancel);
    }

    /// <summary>Lets a record take the step that a workflow describes.</summary>
    /// <param name="seen">The record as the person saw it. When it has changed since, nothing is written. So nobody runs it twice by mistake.</param>
    /// <param name="entered">What was entered for the fields that the workflow asks for. One that is not in it is empty.</param>
    /// <exception cref="RefusedRecordException">No role allows it, some values are wrong, or the record is gone, has changed or is not ready for it.</exception>
    public async Task<RecordVersion> RunAsync(
        Person person, string entity, RecordVersion seen, string name, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default)
    {
        var all = Allowed(person, RecordAction.Read, entity);
        if (!_application.MayRun(person.Roles, name) || _application.Workflows[name] is not { } workflow || workflow.Record != entity)
        {
            throw new RefusedRecordException(Refusal.NotAllowed, []);
        }

        var asked = workflow.Asks.Select(ask => all.Fields.Single(field => field.Name == ask.Field) is var field && ask.Required ? field with { Required = true } : field).ToList();
        var (values, _) = await CheckedAsync(entity, seen.Id, asked, [], new EnteredRecord(entered, new Dictionary<string, IReadOnlyList<EnteredRow>>()), cancel);
        return await ChangeAsync(person, entity, seen, values, [], name, cancel);
    }

    /// <summary>Changes a record after everything about the change itself was found right.</summary>
    /// <param name="values">What was entered for each field that is to change.</param>
    /// <param name="rows">All rows of each kind that is to change.</param>
    /// <param name="name">The workflow that changes it, or null when somebody updates it. That one was run is kept also when every value is as it was.</param>
    private async Task<RecordVersion> ChangeAsync(
        Person person,
        string entity,
        RecordVersion seen,
        Dictionary<string, object?> values,
        Dictionary<string, CheckedRows> rows,
        string? name,
        CancellationToken cancel)
    {
        var (_, fields, _, _, kinds, updateWhen) = _application.Entities[entity];
        var workflow = name is null ? null : _application.Workflows[name];
        await using var connection = await _source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // Nobody else can change it or its rows from here on, so what is read now is what the change replaces. Others can
        // still refer to it, which FOR UPDATE would not let them, except while a unique value of it is being written.
        await using var command = Command(
            $"SELECT {string.Join(", ", [.. _keys, .. fields.Select(field => Sql.Column(field.Name)), "now()"])} FROM {_sql.Table(entity)} WHERE {Sql.Id} = $1 FOR NO KEY UPDATE", [seen.Id], connection);
        Situation now;
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            await GoToRecordAsync(reader, cancel);
            if (reader.GetInt64(1) != seen.Version)
            {
                throw new RefusedRecordException(Refusal.Changed, []);
            }

            var before = ValuesOf(reader, _keys.Length, fields);
            if ((workflow is null ? updateWhen : workflow.Requires)?.IsTrue(before, person.Id) == false)
            {
                throw new RefusedRecordException(Refusal.NotNow, []);
            }

            // The moment that the history and the numbers of records get too.
            now = new Situation(before, person.Id) { Record = seen.Id, Today = _application.DayOf(await reader.GetFieldValueAsync<DateTimeOffset>(_keys.Length + fields.Count, cancel)) };
        }

        var entered = values.Keys.ToList();
        if (workflow is not null)
        {
            var named = workflow.Writes.Values.Concat(workflow.Creates.SelectMany(creation => creation.Values.Values)).SelectMany(value => value.Named).Distinct().ToList();
            if (named.Count > 0)
            {
                now = (await SituationsAsync(connection, now, entity, fields, named, Sql.Id, cancel)).Single();
            }

            foreach (var (field, value) in workflow.Writes)
            {
                values[field] = value.ValueOf(now);
            }
        }

        var changed = Change.Between(Entry.TextsOf(now.Values), Entry.TextsOf(values));
        var made = seen with { Version = seen.Version + 1 };
        var changes = changed.ToDictionary(change => change.Key, change => (object)change.Value);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(Update(entity, made.Id, [(Sql.Version, made.Version), .. changed.Keys.Select(field => (Sql.Column(field), values[field]))]));
        foreach (var kind in kinds.Where(kind => rows.ContainsKey(kind.Name)))
        {
            AddRows(batch, entity, kind, made.Id, await RowsAsync(connection, entity, kind, made.Id, cancel), rows[kind.Name], changes);
        }

        if (changes.Count == 0 && name is null)
        {
            return seen;
        }

        batch.BatchCommands.Add(History.Entry(_application.Name, entity, made, person, changes, name));

        // Always in the same order, so that no two who wait for the numbers of several entities wait for each other.
        foreach (var creation in (workflow?.Creates ?? []).OrderBy(creation => creation.Entity, StringComparer.Ordinal))
        {
            await CreateFromAsync(batch, person, now, entity, creation, name!, cancel);
        }

        await WriteAsync(batch, entity, entered, cancel);
        await transaction.CommitAsync(cancel);
        return made;
    }

    /// <summary>Adds to a batch a record that a workflow creates from the one that it runs on.</summary>
    private async Task CreateFromAsync(NpgsqlBatch batch, Person person, Situation now, string entity, Creation creation, string workflow, CancellationToken cancel)
    {
        var rows = new Dictionary<string, CheckedRows>();
        foreach (var (kind, (each, values)) in creation.Rows)
        {
            var fields = _application.Entities[entity].Rows.Single(rows => rows.Name == each).Fields;
            var named = values.Values.SelectMany(value => value.Named).Distinct().ToList();
            rows.Add(kind, [.. (await SituationsAsync(batch.Connection!, now, Sql.RowsOf(entity, each), fields, named, Sql.Record, cancel)).Select(row => ((Guid?)null, ValuesIn(values, row)))]);
        }

        await AddRecordAsync(batch, person, creation.Entity, new RecordVersion(Guid.CreateVersion7(), 1), ValuesIn(creation.Values, now), rows, workflow, cancel);

        static Dictionary<string, object?> ValuesIn(IReadOnlyDictionary<string, Expression> values, Situation at) => values.ToDictionary(value => value.Key, value => value.Value.ValueOf(at));
    }

    /// <summary>Reads records or rows with what expressions name of the records that these refer to.</summary>
    /// <param name="now">What holds for all of them.</param>
    /// <param name="table">The name of an entity, or of the table of rows.</param>
    /// <param name="key">The column with the id of the record that the workflow runs on.</param>
    /// <returns>The situation for each, which are rows in their order or the record alone.</returns>
    private async Task<List<Situation>> SituationsAsync(
        NpgsqlConnection connection, Situation now, string table, IReadOnlyList<Field> fields, List<Through> named, string key, CancellationToken cancel)
    {
        var references = named.Select(through => through.Reference).Distinct().Select(name => fields.Single(field => field.Name == name)).ToDictionary(field => field.Name);
        var columns = fields.Select(field => $"{Own}.{Sql.Column(field.Name)}").Concat(named.Select(through => $"{Orders.Joined(references[through.Reference])}.{Sql.Column(through.Field)}"));
        var joins = references.Values.Select(field => $" LEFT JOIN {_sql.Table(field.To!)} {Orders.Joined(field)} ON {Orders.Joined(field)}.{Sql.Id} = {Own}.{Sql.Column(field.Name)}");
        await using var command = Command(
            $"SELECT {string.Join(", ", columns)} FROM {_sql.Table(table)} {Own}{string.Concat(joins)} WHERE {Own}.{key} = $1{(key == Sql.Record ? $" ORDER BY {Own}.{Sql.Position}" : "")}", [now.Record], connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var found = new List<Situation>();
        while (await reader.ReadAsync(cancel))
        {
            found.Add(now with
            {
                Values = ValuesOf(reader, 0, fields),
                Others = named.Index().ToDictionary(through => through.Item, through => ValueAt(reader, fields.Count + through.Index)),
            });
        }

        return found;
    }

    /// <summary>
    /// Adds to a batch what makes the rows of a record those that were entered, and to the changes what that does. A row
    /// keeps its place, and a new one comes after all that were there.
    /// </summary>
    /// <param name="before">The rows as they are. Nobody else can change them meanwhile.</param>
    /// <exception cref="RefusedRecordException">A row was entered for one that the record does not have, or twice.</exception>
    private void AddRows(NpgsqlBatch batch, string entity, RowKind kind, Guid record, List<Row> before, CheckedRows entered, Dictionary<string, object> changes)
    {
        var table = Sql.RowsOf(entity, kind.Name);
        var left = before.ToDictionary(row => row.Id);
        var next = before.Count == 0 ? 0 : before.Max(row => row.Position) + 1;
        var problems = new List<FieldProblem>();
        var changed = new List<RowChange>();
        var written = new List<NpgsqlBatchCommand>();
        foreach (var (index, (id, values)) in entered.Index())
        {
            if (id is null)
            {
                var made = Guid.CreateVersion7();
                written.Add(Insert(table, [(Sql.Id, made), (Sql.Record, record), (Sql.Position, next++)], values));
                changed.Add(new RowChange(made, RowWas.Added, Change.Between(null, Entry.TextsOf(values))));
            }
            else if (!left.Remove(id.Value, out var old))
            {
                problems.Add(new FieldProblem("id", FieldProblemCode.Unknown, new RowPlace(kind.Name, index)));
            }
            else if (Change.Between(old.Values, Entry.TextsOf(values)) is { Count: > 0 } other)
            {
                written.Add(Update(table, old.Id, [.. other.Keys.Select(field => (Sql.Column(field), values[field]))]));
                changed.Add(new RowChange(old.Id, RowWas.Changed, other,
                    old.Values.Where(value => value.Value is not null && !other.ContainsKey(value.Key)).ToDictionary(value => value.Key, value => value.Value!)));
            }
        }

        if (problems.Count > 0)
        {
            throw new RefusedRecordException(Refusal.Values, problems);
        }

        if (left.Count > 0)
        {
            batch.BatchCommands.Add(Part($"DELETE FROM {_sql.Table(table)} WHERE {Sql.Id} = ANY ($1)", [left.Keys.ToArray()]));
            changed.AddRange(left.Values.Select(row => new RowChange(row.Id, RowWas.Removed, Change.Between(row.Values, null))));
        }

        foreach (var command in written)
        {
            batch.BatchCommands.Add(command);
        }

        if (changed.Count > 0)
        {
            changes.Add(kind.Name, changed);
        }
    }

    /// <returns>The rows of a record in their order.</returns>
    private async Task<List<Row>> RowsAsync(NpgsqlConnection connection, string entity, RowKind kind, Guid record, CancellationToken cancel)
    {
        string[] keys = [Sql.Id, Sql.Position];
        await using var command = Command(
            $"{Select(Sql.RowsOf(entity, kind.Name), keys, kind.Fields)} WHERE {Own}.{Sql.Record} = $1 ORDER BY {Own}.{Sql.Position}", [record], connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var rows = new List<Row>();
        while (await reader.ReadAsync(cancel))
        {
            var (values, references) = Read(reader, keys.Length, kind.Fields);
            rows.Add(new Row(reader.GetGuid(0), reader.GetInt32(1), Entry.TextsOf(values), references));
        }

        return rows;
    }

    /// <summary>Selects records or rows together with what people see of each record and person that they refer to, which stands after their own columns.</summary>
    /// <param name="table">The name of an entity, or of the table of rows.</param>
    /// <param name="keys">The columns that stand before those of the fields.</param>
    /// <param name="last">What stands after all else, if anything does.</param>
    private string Select(string table, IEnumerable<string> keys, IReadOnlyList<Field> fields, string? last = null)
    {
        var references = ReferencesAmong(fields).Select(field => (Field: field, Name: Orders.Joined(field), To: Referred(field.To, Orders.Joined(field)))).ToList();
        var columns = keys.Concat(fields.Select(field => Sql.Column(field.Name))).Select(column => $"{Own}.{column}").Concat(references.Select(reference => reference.To.Text));
        var joins = references.Select(reference => $" LEFT JOIN {reference.To.Table} {reference.Name} ON {reference.Name}.{reference.To.Id} = {Own}.{Sql.Column(reference.Field.Name)}");
        return $"SELECT {string.Join(", ", last is null ? columns : columns.Append(last))} FROM {_sql.Table(table)} {Own}{string.Concat(joins)}";
    }

    private static List<Field> ReferencesAmong(IReadOnlyList<Field> fields) => [.. fields.Where(IsReference)];

    /// <summary>Whether it holds the id of a record or of a person, and people see something else there.</summary>
    private static bool IsReference(Field field) => field.Type is FieldType.Reference or FieldType.Person;

    /// <param name="to">The entity that a field refers to, or null when it is a person.</param>
    /// <param name="table">What the query calls their table.</param>
    /// <returns>Where they are, what the id is called there, and what people see of one.</returns>
    private (string Table, string Id, string Text) Referred(string? to, string table) =>
        to is null ? (People.Table, "id", $"{table}.name") : (_sql.Table(to), Sql.Id, TextOf(to, table));

    /// <summary>What people see of a record where another refers to it.</summary>
    private string TextOf(string entity, string table) =>
        $"concat_ws(' · ', {string.Join(", ", _application.Entities[entity].ShownBy.Select(field => $"{table}.{Sql.Column(field)}"))})";

    private static async Task GoToRecordAsync(NpgsqlDataReader reader, CancellationToken cancel)
    {
        if (!await reader.ReadAsync(cancel))
        {
            throw new RefusedRecordException(Refusal.NotFound, []);
        }
    }

    /// <summary>Reads what <see cref="Select"/> gives of the fields.</summary>
    /// <param name="first">Where their columns begin.</param>
    private static (Dictionary<string, object?> Values, Dictionary<string, string> References) Read(NpgsqlDataReader reader, int first, IReadOnlyList<Field> fields)
    {
        var values = ValuesOf(reader, first, fields);
        return (values, ReferencesAmong(fields).Index().Where(field => values[field.Item.Name] is not null)
            .ToDictionary(field => field.Item.Name, field => reader.GetString(first + fields.Count + field.Index)));
    }

    private static Dictionary<string, object?> ValuesOf(NpgsqlDataReader reader, int first, IReadOnlyList<Field> fields) =>
        fields.Index().ToDictionary(field => field.Item.Name, field => ValueAt(reader, first + field.Index));

    private static object? ValueAt(NpgsqlDataReader reader, int column) => reader.GetValue(column) is var value and not DBNull ? value : null;

    /// <summary>Whether somebody may update a record as it is now.</summary>
    private bool MayUpdate(Person person, string entity, Dictionary<string, object?> values) =>
        _application.May(person.Roles, RecordAction.Update, entity) && _application.Entities[entity].UpdateWhen?.IsTrue(values, person.Id) != false;

    private Entity Allowed(Person person, RecordAction action, string entity) =>
        _application.May(person.Roles, action, entity) ? _application.Entities[entity] : throw new RefusedRecordException(Refusal.NotAllowed, []);

    /// <param name="id">The record that it is for.</param>
    /// <returns>What the database is to keep for each field, and for each row of each kind.</returns>
    private async Task<(Dictionary<string, object?> Values, Dictionary<string, CheckedRows> Rows)> CheckedAsync(
        string entity, Guid id, IReadOnlyList<Field> fields, IReadOnlyList<RowKind> kinds, EnteredRecord entered, CancellationToken cancel)
    {
        var (values, problems) = Entry.Read(fields, entered.Values);

        // Asked here too, so that a value that is taken is told together with all else that is wrong.
        foreach (var field in fields.Where(field => field.Unique && values[field.Name] is not null))
        {
            await using var command = Command($"SELECT 1 FROM {_sql.Table(entity)} WHERE {Sql.Column(field.Name)} = $1 AND {Sql.Id} <> $2", [values[field.Name], id]);
            if (await command.ExecuteScalarAsync(cancel) is not null)
            {
                problems.Add(new FieldProblem(field.Name, FieldProblemCode.Taken));
            }
        }

        var referring = ReferencesAmong(fields).Select(field => (Field: field, Value: values[field.Name], Row: (RowPlace?)null)).ToList();
        problems.AddRange(entered.Rows.Keys.Except(kinds.Select(kind => kind.Name)).Select(name => new FieldProblem(name, FieldProblemCode.Unknown)));
        var rows = new Dictionary<string, CheckedRows>();
        foreach (var kind in kinds)
        {
            var own = entered.Rows.GetValueOrDefault(kind.Name, []);
            var (read, wrong) = Entry.Read(kind, own);
            problems.AddRange(wrong);
            rows.Add(kind.Name, [.. read.Select((row, index) => (own[index].Id, row))]);
            referring.AddRange(read.SelectMany((row, index) => ReferencesAmong(kind.Fields).Select(field => (field, row[field.Name], (RowPlace?)new RowPlace(kind.Name, index)))));
        }

        // No record ever goes away, so one that is there now still is when this is written.
        foreach (var group in referring.Where(reference => reference.Value is not null).GroupBy(reference => reference.Field.To!))
        {
            var there = new HashSet<Guid>();
            await using var command = Command($"SELECT {Sql.Id} FROM {_sql.Table(group.Key)} WHERE {Sql.Id} = ANY ($1)", [group.Select(reference => (Guid)reference.Value!).Distinct().ToArray()]);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                there.Add(reader.GetGuid(0));
            }

            problems.AddRange(group.Where(reference => !there.Contains((Guid)reference.Value!))
                .Select(reference => new FieldProblem(reference.Field.Name, FieldProblemCode.NotARecord, reference.Row)));
        }

        return problems.Count == 0 ? (values, rows) : throw new RefusedRecordException(Refusal.Values, problems);
    }

    /// <summary>Writes a record together with its rows and its entry in the history.</summary>
    /// <param name="batch">In a transaction, so that all of it is written or nothing.</param>
    /// <param name="entered">The fields that somebody entered something for.</param>
    private async Task WriteAsync(NpgsqlBatch batch, string entity, IReadOnlyCollection<string> entered, CancellationToken cancel)
    {
        try
        {
            await batch.ExecuteNonQueryAsync(cancel);
        }
        catch (PostgresException problem) when (problem.SqlState == PostgresErrorCodes.UniqueViolation && _unique.TryGetValue(problem.ConstraintName ?? "", out var field))
        {
            // Somebody else wrote the same value after it was checked. Or a workflow has created its record already, and
            // then nobody can enter another value.
            throw problem.TableName == entity && entered.Contains(field)
                ? new RefusedRecordException(Refusal.Values, [new FieldProblem(field, FieldProblemCode.Taken)])
                : new RefusedRecordException(Refusal.NotNow, []);
        }
    }

    /// <param name="keys">The columns that are no fields, and what they get.</param>
    private NpgsqlBatchCommand Insert(string table, (string Column, object Value)[] keys, Dictionary<string, object?> values) => Part(
        $"INSERT INTO {_sql.Table(table)} ({string.Join(", ", keys.Select(key => key.Column).Concat(values.Keys.Select(Sql.Column)))}) VALUES ({string.Join(", ", Enumerable.Range(1, keys.Length + values.Count).Select(place => $"${place}"))})",
        [.. keys.Select(key => key.Value), .. values.Values]);

    private NpgsqlBatchCommand Update(string table, Guid id, IReadOnlyList<(string Column, object? Value)> values) => Part(
        $"UPDATE {_sql.Table(table)} SET {string.Join(", ", values.Select((value, index) => $"{value.Column} = ${index + 2}"))} WHERE {Sql.Id} = $1",
        [id, .. values.Select(value => value.Value)]);

    private static NpgsqlBatchCommand Part(string sql, IEnumerable<object?> values)
    {
        var command = new NpgsqlBatchCommand(sql);
        Add(command.Parameters, values);
        return command;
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

/// <param name="Values">The value of each field, or null when it has none. That of a reference is the id of the other record or of the person.</param>
/// <param name="References">What people see of each record and person that this one refers to, by the field that does.</param>
/// <param name="MayUpdate">Whether the person who asked can update it as it is now.</param>
public record Record(RecordVersion Version, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string> References, bool MayUpdate);

/// <summary>A record with all that belongs to it.</summary>
/// <param name="Title">What people see of it where another refers to it, or nothing when its entity does not say that.</param>
/// <param name="Rows">Those of each kind in their order.</param>
/// <param name="Workflows">Those that the person who asked can run on it as it is now.</param>
public sealed record FullRecord(
    RecordVersion Version,
    IReadOnlyDictionary<string, string?> Values,
    IReadOnlyDictionary<string, string> References,
    bool MayUpdate,
    string Title,
    IReadOnlyDictionary<string, IReadOnlyList<Row>> Rows,
    IReadOnlyList<string> Workflows)
    : Record(Version, Values, References, MayUpdate);

/// <param name="Position">Its place among the others of its record. Between two there can be a gap.</param>
/// <param name="Values">As those of a record.</param>
/// <param name="References">As those of a record.</param>
public sealed record Row(Guid Id, int Position, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string> References);

/// <param name="Values">What was entered for each field, by its name.</param>
/// <param name="Rows">All rows of each kind, by its name.</param>
public sealed record EnteredRecord(IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, IReadOnlyList<EnteredRow>> Rows);

/// <param name="Values">What was entered for each field. One that is not in it is empty.</param>
/// <param name="Id">The row that it is, or null when it is a new one.</param>
public sealed record EnteredRow(IReadOnlyDictionary<string, string?> Values, Guid? Id = null);

/// <param name="Text">What people see of it.</param>
public sealed record FoundRecord(Guid Id, string Text);

/// <summary>In which order records are listed, as the first language of the application has it. Records without a value come last.</summary>
/// <param name="By">One of the fields in SortedBy of the entity, or nothing for the first of those.</param>
public readonly record struct RecordOrder(string? By, bool Descending);

/// <param name="Total">How many records there are on all pages.</param>
public sealed record RecordPage(IReadOnlyList<Record> Records, long Total);
