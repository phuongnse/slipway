using System.Data;
using Npgsql;
using Slipway.Model;
using Slipway.Model.Expressions;

// The rows of one kind that somebody entered: the id of each that is there already, and what the database is to keep.
using CheckedRows = System.Collections.Generic.List<(System.Guid? Id, System.Collections.Generic.Dictionary<string, object?> Values)>;

namespace Slipway.Server.Data;

/// <summary>
/// The records of an application. This is the one way to them, and all that it does is done for a person: it asks what
/// their roles allow before anything else, and keeps who changed what. A record that they may not see is for them as if
/// it were not there. All of it is done by one release, and when there is a newer one, an <see cref="OldReleaseException"/>
/// says so and nothing is done.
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
    private readonly DataOfRelease _data;
    private readonly Sql _sql;
    private readonly Orders _orders;
    private readonly Rights _rights;
    private readonly string _language;
    private readonly IReadOnlyDictionary<string, string> _unique;

    /// <param name="language">What PostgreSQL calls the order of texts.</param>
    /// <param name="unique">The field behind each unique rule, by the name that the rule has in the database.</param>
    internal Records(Application application, DataOfRelease data, Sql sql, Orders orders, string language, IReadOnlyDictionary<string, string> unique)
    {
        _application = application;
        _sql = sql;
        _orders = orders;
        _rights = new Rights(application, sql);
        _language = language;
        _data = data;
        _unique = unique;
    }

    /// <summary>The number of the release by which all of this is done, or 0 when it is none.</summary>
    public int Release => _data.Release.Number;

    /// <param name="page">Which page, from 0.</param>
    /// <param name="only">The condition for a record to be in the list, or null when all are.</param>
    /// <exception cref="RefusedRecordException">No role allows it, or the entity does not say that its records can be sorted by this.</exception>
    public Task<RecordPage> ListAsync(Person person, string entity, RecordOrder order = default, int page = 0, Expression? only = null, CancellationToken cancel = default) =>
        _data.ReadAsync(connection => ListAsync(connection, person, entity, order, page, only, cancel), cancel);

    private async Task<RecordPage> ListAsync(NpgsqlConnection connection, Person person, string entity, RecordOrder order, int page, Expression? only, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        var ((_, fields, _, sortedBy, _, updateWhen), right) = Allowed(person, RecordAction.Read, entity);
        var name = order.By ?? sortedBy[0];
        if (!sortedBy.Contains(name) || !right.IsAlwaysAbout(name))
        {
            throw new RefusedRecordException(Refusal.Values, [new FieldProblem(name, FieldProblemCode.Unknown)]);
        }

        // Which records are in the list would tell what such a field has.
        if (only?.Fields.All(right.IsAlwaysAbout) == false)
        {
            throw new RefusedRecordException(Refusal.NotAllowed, []);
        }

        // First which records are on the page, and then all that is shown of these few.
        var (from, by) = _orders.Of(entity, fields.Single(field => field.Name == name), order.Descending);
        var conditions = new[] { only is null ? null : SqlCondition.Of(only, Own), right.Condition }.OfType<string>().ToList();
        var where = conditions.Count == 0 ? "" : $" WHERE {string.Join(" AND ", conditions)}";
        object?[] asking = [person.Id];
        var questions = new Questions();
        var (reading, updating) = (right.AskIn(questions), _rights.Of(person, RecordAction.Update, entity).AskIn(questions));
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(Part($"SELECT count(*) FROM {_sql.Table(entity)} {Own}{where}", asking));
        batch.BatchCommands.Add(Part(
            $"""
            {Select(person, entity, _keys, fields, questions.Columns)}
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
            var answers = reader.FieldCount - questions.Columns.Count;
            var seen = reading.Read(reader, answers);
            records.Add(new Record(
                new RecordVersion(reader.GetGuid(0), reader.GetInt64(1)),
                Entry.TextsOf(seen.Only(values)),
                seen.Only(references),
                !updating.Read(reader, answers).IsNone && updateWhen?.IsTrue(values, person.Id) != false));
        }

        return new RecordPage(records, total);
    }

    /// <summary>Finds one record with its rows.</summary>
    /// <exception cref="RefusedRecordException">No role allows it, or the record is gone.</exception>
    public Task<FullRecord> FindAsync(Person person, string entity, Guid id, CancellationToken cancel = default) =>
        _data.ReadAsync(connection => FindAsync(connection, person, entity, id, cancel), cancel);

    private async Task<FullRecord> FindAsync(NpgsqlConnection connection, Person person, string entity, Guid id, CancellationToken cancel)
    {
        var ((_, fields, shownBy, _, kinds, updateWhen), right) = Allowed(person, RecordAction.Read, entity);
        var questions = new Questions();
        var (reading, updating) = (right.AskIn(questions), _rights.Of(person, RecordAction.Update, entity).AskIn(questions));
        var workflows = _application.Workflows.Where(workflow => workflow.Value.Record == entity)
            .Select(workflow => (workflow.Key, workflow.Value.Requires, Right: _rights.Of(person, RecordAction.Read, entity, workflow: workflow.Key).AskIn(questions))).ToList();

        // All that it reads is as it was at one moment, so the rows are those of this version.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancel);
        await using var command = Command(
            $"{Select(person, entity, _keys, fields, [shownBy.Count > 0 ? TextOf(entity, Own) : "''", .. questions.Columns])} WHERE {Own}.{Sql.Id} = $2 AND {right.Condition ?? "true"}", [person.Id, id], connection);
        FullRecord record;
        RightOnRecord seen;
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            await GoToRecordAsync(reader, cancel);
            var (values, references) = Read(reader, _keys.Length, fields);
            var answers = reader.FieldCount - questions.Columns.Count;
            seen = reading.Read(reader, answers);
            record = new FullRecord(
                new RecordVersion(id, reader.GetInt64(1)),
                Entry.TextsOf(seen.Only(values)),
                seen.Only(references),
                !updating.Read(reader, answers).IsNone && updateWhen?.IsTrue(values, person.Id) != false,
                reader.GetString(answers - 1),
                new Dictionary<string, IReadOnlyList<Row>>(),
                [.. workflows.Where(workflow => !workflow.Right.Read(reader, answers).IsNone && workflow.Requires.IsTrue(values, person.Id)).Select(workflow => workflow.Key)]);
        }

        var rows = new Dictionary<string, IReadOnlyList<Row>>();
        foreach (var kind in kinds.Where(kind => seen.IsAbout(kind.Name)))
        {
            rows.Add(kind.Name, await RowsAsync(connection, person, entity, kind, id, cancel));
        }

        await transaction.CommitAsync(cancel);
        return record with { Rows = rows };
    }

    /// <summary>
    /// Tells what happened to a record. Whoever may see it may see that too, of the same fields. Whoever does not see all
    /// of these gets to know only which changes they made themselves, and not who made the others.
    /// </summary>
    /// <param name="page">Which page, from 0.</param>
    /// <exception cref="RefusedRecordException">No role allows it, or the record is gone.</exception>
    public Task<HistoryPage> HistoryAsync(Person person, string entity, Guid id, int page = 0, CancellationToken cancel = default) =>
        _data.ReadAsync(connection => HistoryAsync(connection, person, entity, id, page, cancel), cancel);

    private async Task<HistoryPage> HistoryAsync(NpgsqlConnection connection, Person person, string entity, Guid id, int page, CancellationToken cancel)
    {
        var (all, right) = Allowed(person, RecordAction.Read, entity);
        var seen = (await OnRecordAsync(connection, person, entity, id, [right], cancel)).Rights[0];
        if (seen.IsNone)
        {
            throw new RefusedRecordException(Refusal.NotFound, []);
        }

        var allowed = all with { Fields = [.. all.Fields.Where(field => seen.IsAbout(field.Name))], Rows = [.. all.Rows.Where(kind => seen.IsAbout(kind.Name))] };
        var (entries, total) = await History.ReadAsync(connection, _application.Name, entity, allowed, id, person, seen.IsWhole, page, HistoryPageSize, cancel);
        var referred = entries.SelectMany(entry => ReferredTo(allowed.Fields, entry.Fields, null).Concat(
            allowed.Rows.SelectMany(kind => entry.Rows.GetValueOrDefault(kind.Name, []).SelectMany(row => ReferredTo(kind.Fields, row.Changes, row.Unchanged)))));
        var references = new Dictionary<string, string>();
        var there = new HashSet<(string? To, Guid Id)>();
        foreach (var group in referred.Distinct().GroupBy(one => one.To))
        {
            var (table, key, text) = Referred(person, group.Key, Own);
            await using var ask = Command($"SELECT {key}, {text} FROM {table} {Own} WHERE {key} = ANY ($2)", [person.Id, group.Select(one => one.Id).ToArray()], connection);
            await using var reader = await ask.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                there.Add((group.Key, reader.GetGuid(0)));
                if (!await reader.IsDBNullAsync(1, cancel))
                {
                    references[reader.GetGuid(0).ToString()] = reader.GetString(1);
                }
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
    public Task<IReadOnlyList<FoundRecord>> SearchAsync(Person person, string entity, string search, CancellationToken cancel = default) =>
        _data.ReadAsync(connection => SearchAsync(connection, person, entity, search, cancel), cancel);

    private async Task<IReadOnlyList<FoundRecord>> SearchAsync(NpgsqlConnection connection, Person person, string entity, string search, CancellationToken cancel)
    {
        var ((_, _, shownBy, _, _, _), right) = Allowed(person, RecordAction.Read, entity);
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
            SELECT {Own}.{Sql.Id}, {text} FROM {_sql.Table(entity)} {Own} WHERE {text} COLLATE "{_language}" ILIKE ALL ($2) AND {right.Condition ?? "true"}
            ORDER BY {_orders.OfShown(entity)} LIMIT {MostFound}
            """, [person.Id, words], connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var found = new List<FoundRecord>();
        while (await reader.ReadAsync(cancel))
        {
            found.Add(new FoundRecord(reader.GetGuid(0), reader.GetString(1)));
        }

        return found;
    }

    /// <returns>The record to which somebody belongs by the sign-in, or null when there is none that they may see.</returns>
    public Task<FoundRecord?> FindOwnAsync(Person person, CancellationToken cancel = default) =>
        _data.ReadAsync(connection => FindOwnAsync(connection, person, cancel), cancel);

    private async Task<FoundRecord?> FindOwnAsync(NpgsqlConnection connection, Person person, CancellationToken cancel)
    {
        if (person.Belongs is not { Entity: var entity, Record: { } id } || _application.Entities[entity].ShownBy.Count == 0)
        {
            return null;
        }

        await using var command = Command(
            $"SELECT {TextOf(entity, Own)} FROM {_sql.Table(entity)} {Own} WHERE {Own}.{Sql.Id} = $2 AND {_rights.Of(person, RecordAction.Read, entity).Condition ?? "true"}", [person.Id, id], connection);
        return await command.ExecuteScalarAsync(cancel) is string text ? new FoundRecord(id, text) : null;
    }

    /// <exception cref="RefusedRecordException">No role allows it, or some values are wrong.</exception>
    public Task<RecordVersion> CreateAsync(Person person, string entity, EnteredRecord entered, CancellationToken cancel = default) =>
        _data.WriteAsync(connection => CreateAsync(connection, person, entity, entered, cancel), cancel);

    private async Task<RecordVersion> CreateAsync(NpgsqlConnection connection, Person person, string entity, EnteredRecord entered, CancellationToken cancel)
    {
        var made = new RecordVersion(Guid.CreateVersion7(), 1);
        var ((_, fields, _, _, kinds, _), right) = Allowed(person, RecordAction.Create, entity);
        var (values, rows) = await CheckedAsync(
            connection, person, entity, made.Id, [.. fields.Where(field => field.IsEntered && right.IsEverAbout(field.Name))], [.. kinds.Where(kind => right.IsEverAbout(kind.Name))], entered, cancel);
        await using var batch = new NpgsqlBatch(connection);
        await AddRecordAsync(batch, person, entity, made, values, rows, null, cancel);
        await WriteAsync(batch, entity, values.Keys, cancel);
        if (!right.IsWhole)
        {
            // Nobody has to be kept from knowing that it is there, since they have just added it.
            var on = (await OnRecordAsync(connection, person, entity, made.Id, [right], cancel)).Rights[0];
            MustBeAllowed(on, Refusal.NotAllowed, [.. values.Where(value => value.Value is not null).Select(value => value.Key), .. rows.Where(kind => kind.Value.Count > 0).Select(kind => kind.Key)]);
        }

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
    public Task<RecordVersion> UpdateAsync(Person person, string entity, RecordVersion seen, EnteredRecord entered, CancellationToken cancel = default) =>
        _data.WriteAsync(connection => UpdateAsync(connection, person, entity, seen, entered, cancel), cancel);

    private async Task<RecordVersion> UpdateAsync(NpgsqlConnection connection, Person person, string entity, RecordVersion seen, EnteredRecord entered, CancellationToken cancel)
    {
        var (all, right) = Allowed(person, RecordAction.Update, entity);
        var fields = all.Fields.Where(field => field.IsEntered && right.IsEverAbout(field.Name) && entered.Values.ContainsKey(field.Name)).ToList();
        var kinds = all.Rows.Where(kind => right.IsEverAbout(kind.Name) && entered.Rows.ContainsKey(kind.Name)).ToList();

        // Before anything is said about the values, which could tell something of a record that they may not see.
        string[] replaced = [.. kinds.Select(kind => kind.Name)];
        await MustBeAllowedAsync(connection, person, right, entity, seen, [.. fields.Select(field => field.Name), .. replaced], replaced, cancel);
        var (values, rows) = await CheckedAsync(connection, person, entity, seen.Id, fields, kinds, entered, cancel);
        return await ChangeAsync(connection, person, right, entity, seen, values, rows, null, cancel);
    }

    /// <summary>Lets a record take the step that a workflow describes.</summary>
    /// <param name="seen">The record as the person saw it. When it has changed since, nothing is written. So nobody runs it twice by mistake.</param>
    /// <param name="entered">What was entered for the fields that the workflow asks for. One that is not in it is empty.</param>
    /// <exception cref="RefusedRecordException">No role allows it, some values are wrong, or the record is gone, has changed or is not ready for it.</exception>
    public Task<RecordVersion> RunAsync(
        Person person, string entity, RecordVersion seen, string name, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel = default) =>
        _data.WriteAsync(connection => RunAsync(connection, person, entity, seen, name, entered, cancel), cancel);

    private async Task<RecordVersion> RunAsync(
        NpgsqlConnection connection, Person person, string entity, RecordVersion seen, string name, IReadOnlyDictionary<string, string?> entered, CancellationToken cancel)
    {
        var (all, _) = Allowed(person, RecordAction.Read, entity);
        var right = _rights.Of(person, RecordAction.Read, entity, workflow: name);
        if (right.IsNone || _application.Workflows[name] is not { } workflow || workflow.Record != entity)
        {
            throw new RefusedRecordException(Refusal.NotAllowed, []);
        }

        await MustBeAllowedAsync(connection, person, right, entity, seen, [], [], cancel);

        var asked = workflow.Asks.Select(ask => all.Fields.Single(field => field.Name == ask.Field) is var field && ask.Required ? field with { Required = true } : field).ToList();
        var (values, _) = await CheckedAsync(connection, person, entity, seen.Id, asked, [], new EnteredRecord(entered, new Dictionary<string, IReadOnlyList<EnteredRow>>()), cancel);
        return await ChangeAsync(connection, person, right, entity, seen, values, [], name, cancel);
    }

    /// <summary>Changes a record after everything about the change itself was found right.</summary>
    /// <param name="right">What has to allow it.</param>
    /// <param name="values">What was entered for each field that is to change.</param>
    /// <param name="rows">All rows of each kind that is to change.</param>
    /// <param name="name">The workflow that changes it, or null when somebody updates it. That one was run is kept also when every value is as it was.</param>
    private async Task<RecordVersion> ChangeAsync(
        NpgsqlConnection connection,
        Person person,
        Right right,
        string entity,
        RecordVersion seen,
        Dictionary<string, object?> values,
        Dictionary<string, CheckedRows> rows,
        string? name,
        CancellationToken cancel)
    {
        var (_, fields, _, _, kinds, updateWhen) = _application.Entities[entity];
        var workflow = name is null ? null : _application.Workflows[name];

        // Nobody else can change it or its rows from here on, so what is read now is what the change replaces. Others can
        // still refer to it, which FOR UPDATE would not let them, except while a unique value of it is being written.
        var questions = new Questions();
        var (allowing, reading) = (right.AskIn(questions), _rights.Of(person, RecordAction.Read, entity).AskIn(questions));
        var columns = _keys.Concat(fields.Select(field => Sql.Column(field.Name))).Select(column => $"{Own}.{column}");
        await using var command = Command(
            $"SELECT {string.Join(", ", [.. columns, "now()", .. questions.Columns])} FROM {_sql.Table(entity)} {Own} WHERE {Own}.{Sql.Id} = $2 FOR NO KEY UPDATE OF {Own}", [person.Id, seen.Id], connection);
        Situation now;
        bool isKnown;
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            await GoToRecordAsync(reader, cancel);
            var answers = reader.FieldCount - questions.Columns.Count;
            var read = reading.Read(reader, answers);
            isKnown = !read.IsNone;
            var version = reader.GetInt64(1);
            var why = WhyNot(isKnown, version, seen);
            MustBeAllowed(allowing.Read(reader, answers), why, workflow is null ? [.. values.Keys, .. rows.Keys] : []);
            MustBeSeen(read, why, rows.Keys);
            if (version != seen.Version)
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
            AddRows(batch, entity, kind, made.Id, await RowsAsync(connection, person, entity, kind, made.Id, cancel), rows[kind.Name], changes);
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

        // What a workflow writes the application says, and not the person.
        if (workflow is null && !right.IsWhole)
        {
            // Whoever saw it before knows that it is there, also when the change would take it out of their sight.
            MustBeAllowed((await OnRecordAsync(connection, person, entity, made.Id, [right], cancel)).Rights[0], WhyNot(isKnown, made.Version, made), changes.Keys);
        }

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
    private async Task<List<Row>> RowsAsync(NpgsqlConnection connection, Person person, string entity, RowKind kind, Guid record, CancellationToken cancel)
    {
        string[] keys = [Sql.Id, Sql.Position];
        await using var command = Command(
            $"{Select(person, Sql.RowsOf(entity, kind.Name), keys, kind.Fields, [])} WHERE {Own}.{Sql.Record} = $2 ORDER BY {Own}.{Sql.Position}", [person.Id, record], connection);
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
    /// <param name="last">What stands after all else.</param>
    private string Select(Person person, string table, IEnumerable<string> keys, IReadOnlyList<Field> fields, IReadOnlyList<string> last)
    {
        var references = ReferencesAmong(fields).Select(field => (Field: field, Name: Orders.Joined(field), To: Referred(person, field.To, Orders.Joined(field)))).ToList();
        var columns = keys.Concat(fields.Select(field => Sql.Column(field.Name))).Select(column => $"{Own}.{column}").Concat(references.Select(reference => reference.To.Text));
        var joins = references.Select(reference => $" LEFT JOIN {reference.To.Table} {reference.Name} ON {reference.Name}.{reference.To.Id} = {Own}.{Sql.Column(reference.Field.Name)}");
        return $"SELECT {string.Join(", ", columns.Concat(last))} FROM {_sql.Table(table)} {Own}{string.Concat(joins)}";
    }

    private static List<Field> ReferencesAmong(IReadOnlyList<Field> fields) => [.. fields.Where(IsReference)];

    /// <summary>Whether it holds the id of a record or of a person, and people see something else there.</summary>
    private static bool IsReference(Field field) => field.Type is FieldType.Reference or FieldType.Person;

    /// <param name="to">The entity that a field refers to, or null when it is a person.</param>
    /// <param name="table">What the query calls their table.</param>
    /// <returns>Where they are, what the id is called there, and what the person sees of one, which is nothing when they may not see it.</returns>
    private (string Table, string Id, string Text) Referred(Person person, string? to, string table)
    {
        if (to is null)
        {
            return (Accounts.Table, "id", $"{table}.name");
        }

        var text = TextOf(to, table);
        return (_sql.Table(to), Sql.Id, _rights.Of(person, RecordAction.Read, to, table).Condition is { } condition ? $"CASE WHEN {condition} THEN {text} END" : text);
    }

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
    /// <returns>The values, and what the person sees of what they refer to. What they may not see is not there.</returns>
    private static (Dictionary<string, object?> Values, Dictionary<string, string> References) Read(NpgsqlDataReader reader, int first, IReadOnlyList<Field> fields)
    {
        var values = ValuesOf(reader, first, fields);
        return (values, ReferencesAmong(fields).Index().Where(field => values[field.Item.Name] is not null && !reader.IsDBNull(first + fields.Count + field.Index))
            .ToDictionary(field => field.Item.Name, field => reader.GetString(first + fields.Count + field.Index)));
    }

    private static Dictionary<string, object?> ValuesOf(NpgsqlDataReader reader, int first, IReadOnlyList<Field> fields) =>
        fields.Index().ToDictionary(field => field.Item.Name, field => ValueAt(reader, first + field.Index));

    private static object? ValueAt(NpgsqlDataReader reader, int column) => reader.GetValue(column) is var value and not DBNull ? value : null;

    /// <returns>The entity, and for which of its records and fields it is allowed.</returns>
    /// <exception cref="RefusedRecordException">No role allows it for any record.</exception>
    private (Entity Entity, Right Right) Allowed(Person person, RecordAction action, string entity) =>
        _rights.Of(person, action, entity) is { IsNone: false } right ? (_application.Entities[entity], right) : throw new RefusedRecordException(Refusal.NotAllowed, []);

    /// <summary>Asks what some rights allow with one record, and which version it has now.</summary>
    /// <exception cref="RefusedRecordException">The record is gone.</exception>
    private async Task<(long Version, RightOnRecord[] Rights)> OnRecordAsync(NpgsqlConnection connection, Person person, string entity, Guid id, Right[] rights, CancellationToken cancel)
    {
        var questions = new Questions();
        var asked = rights.Select(right => right.AskIn(questions)).ToList();
        await using var command = Command($"SELECT {string.Join(", ", questions.Columns.Prepend($"{Own}.{Sql.Version}"))} FROM {_sql.Table(entity)} {Own} WHERE {Own}.{Sql.Id} = $2", [person.Id, id], connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        await GoToRecordAsync(reader, cancel);
        return (reader.GetInt64(0), [.. asked.Select(right => right.Read(reader, 1))]);
    }

    /// <summary>Makes sure that a right is for a record as it is now, and that the person sees the rows that they replace.</summary>
    /// <param name="seen">The record as the person saw it.</param>
    /// <param name="names">The fields and kinds of rows that it has to be about.</param>
    /// <param name="replaced">The kinds of rows of which all are to be replaced.</param>
    /// <exception cref="RefusedRecordException">It is not, they do not, or the record is gone.</exception>
    private async Task MustBeAllowedAsync(NpgsqlConnection connection, Person person, Right right, string entity, RecordVersion seen, IReadOnlyList<string> names, string[] replaced, CancellationToken cancel)
    {
        var reading = _rights.Of(person, RecordAction.Read, entity);
        if (!right.IsWhole || (replaced.Length > 0 && !reading.IsWhole))
        {
            var (version, on) = await OnRecordAsync(connection, person, entity, seen.Id, [right, reading], cancel);
            var why = WhyNot(!on[1].IsNone, version, seen);
            MustBeAllowed(on[0], why, names);
            MustBeSeen(on[1], why, replaced);
        }
    }

    /// <summary>
    /// Says why something is refused that no right allows with a record as it is now. When it has changed since the person
    /// saw it, that is what they have to know: it may have been allowed until then.
    /// </summary>
    /// <param name="isKnown">Whether the person knows that the record is there. To others, any other reason would tell it.</param>
    /// <param name="version">The one that it has now.</param>
    private static Refusal WhyNot(bool isKnown, long version, RecordVersion seen) =>
        !isKnown ? Refusal.NotFound : version != seen.Version ? Refusal.Changed : Refusal.NotAllowed;

    /// <summary>All rows of a kind are replaced together. Of one that somebody does not see, that would remove what they never saw.</summary>
    /// <param name="read">What they see of the record.</param>
    /// <param name="why">What to say when they do not.</param>
    /// <exception cref="RefusedRecordException">They do not see one of these kinds.</exception>
    private static void MustBeSeen(RightOnRecord read, Refusal why, IEnumerable<string> kinds)
    {
        if (!kinds.All(read.IsAbout))
        {
            throw new RefusedRecordException(why, []);
        }
    }

    /// <param name="why">What to say when it is not.</param>
    private static void MustBeAllowed(RightOnRecord right, Refusal why, IEnumerable<string> names)
    {
        if (right.IsNone || !names.All(right.IsAbout))
        {
            throw new RefusedRecordException(why, []);
        }
    }

    /// <param name="id">The record that it is for.</param>
    /// <returns>What the database is to keep for each field, and for each row of each kind.</returns>
    private async Task<(Dictionary<string, object?> Values, Dictionary<string, CheckedRows> Rows)> CheckedAsync(
        NpgsqlConnection connection, Person person, string entity, Guid id, IReadOnlyList<Field> fields, IReadOnlyList<RowKind> kinds, EnteredRecord entered, CancellationToken cancel)
    {
        var (values, problems) = Entry.Read(fields, entered.Values);

        // Asked here too, so that a value that is taken is told together with all else that is wrong.
        foreach (var field in fields.Where(field => field.Unique && values[field.Name] is not null))
        {
            await using var command = Command($"SELECT 1 FROM {_sql.Table(entity)} WHERE {Sql.Column(field.Name)} = $1 AND {Sql.Id} <> $2", [values[field.Name], id], connection);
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

        // No record ever goes away, so one that is there now still is when this is written. One that the person may not see
        // is told as one that is not there, unless this record refers to it already.
        var unseen = new List<(Field Field, Guid Value, RowPlace? Row)>();
        foreach (var group in referring.Where(reference => reference.Value is not null).GroupBy(reference => reference.Field.To!))
        {
            var there = new HashSet<Guid>();
            var condition = _rights.Of(person, RecordAction.Read, group.Key).Condition ?? "true";
            await using var command = Command($"SELECT {Own}.{Sql.Id} FROM {_sql.Table(group.Key)} {Own} WHERE {Own}.{Sql.Id} = ANY ($2) AND {condition}", [person.Id, group.Select(reference => (Guid)reference.Value!).Distinct().ToArray()], connection);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                there.Add(reader.GetGuid(0));
            }

            unseen.AddRange(group.Select(reference => (reference.Field, Value: (Guid)reference.Value!, reference.Row)).Where(reference => !there.Contains(reference.Value)));
        }

        foreach (var group in unseen.GroupBy(reference => reference.Row?.Of))
        {
            var already = await ReferredAsync(connection, entity, group.Key, id, [.. group.Select(reference => reference.Field).Distinct()], cancel);
            problems.AddRange(group
                .Where(reference => !already.Contains((reference.Row is { } row ? entered.Rows[row.Of][row.Index].Id ?? Guid.Empty : id, reference.Field.Name, reference.Value)))
                .Select(reference => new FieldProblem(reference.Field.Name, FieldProblemCode.NotARecord, reference.Row)));
        }

        return problems.Count == 0 ? (values, rows) : throw new RefusedRecordException(Refusal.Values, problems);
    }

    /// <summary>
    /// What a record refers to already, in itself or in its rows of one kind. Whoever changes something else has entered that
    /// again, also when they may not see what it is.
    /// </summary>
    /// <param name="kind">The rows, or null for the record itself.</param>
    /// <returns>Each time the id of the record or of the row, the field, and what it refers to there.</returns>
    private async Task<HashSet<(Guid At, string Field, Guid Value)>> ReferredAsync(NpgsqlConnection connection, string entity, string? kind, Guid record, List<Field> fields, CancellationToken cancel)
    {
        var (table, key) = kind is null ? (entity, Sql.Id) : (Sql.RowsOf(entity, kind), Sql.Record);
        await using var command = Command($"SELECT {string.Join(", ", fields.Select(field => Sql.Column(field.Name)).Prepend(Sql.Id))} FROM {_sql.Table(table)} WHERE {key} = $1", [record], connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var referred = new HashSet<(Guid, string, Guid)>();
        while (await reader.ReadAsync(cancel))
        {
            foreach (var (index, field) in fields.Index())
            {
                if (ValueAt(reader, index + 1) is Guid value)
                {
                    referred.Add((reader.GetGuid(0), field.Name, value));
                }
            }
        }

        return referred;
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

    private static NpgsqlCommand Command(string sql, IEnumerable<object?> values, NpgsqlConnection connection)
    {
        var command = new NpgsqlCommand(sql, connection);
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

/// <param name="Values">The value of each field, or null when it has none. That of a reference is the id of the other record or of the person. A field that whoever asked may not see is not there.</param>
/// <param name="References">What people see of each record and person that this one refers to, by the field that does. One that whoever asked may not see is not there.</param>
/// <param name="MayUpdate">Whether the person who asked can update it as it is now.</param>
public record Record(RecordVersion Version, IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string> References, bool MayUpdate);

/// <summary>A record with all that belongs to it.</summary>
/// <param name="Title">What people see of it where another refers to it, or nothing when its entity does not say that.</param>
/// <param name="Rows">Those of each kind in their order. A kind that the person who asked may not see is not there.</param>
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
