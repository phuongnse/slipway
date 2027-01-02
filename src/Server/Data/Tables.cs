using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// Makes the tables fit an application. It never removes a record or a value: a table or a column that the application no
/// longer has goes only when nothing is in it. Otherwise, or when a record breaks a new rule, that is a problem.
/// </summary>
/// <param name="connection">With a transaction that waits for its turn with <see cref="Database.OneAtATime"/>. Whoever began it commits it only when there is no problem.</param>
internal sealed class Tables(Application application, Sql sql, Orders orders, NpgsqlConnection connection)
{
    private readonly List<Problem> _problems = [];

    // What is gone from the application and has nothing in it: the change of each table, and the tables that go as a whole.
    private readonly List<string> _emptyColumns = [];
    private readonly List<string> _emptyTables = [];
    private readonly List<KeptTable> _wanted = [.. KeptTable.Of(application)];

    /// <returns>The field behind each unique rule of an entity, by the name that the rule has in the database, or everything that does not fit.</returns>
    public async Task<(IReadOnlyDictionary<string, string> Unique, IReadOnlyList<Problem> Problems)> FitAsync(CancellationToken cancel)
    {
        await RunAsync($"CREATE SCHEMA IF NOT EXISTS {sql.Schema}", cancel);
        var there = await ReadColumnsAsync(cancel);
        var rules = await ReadRulesAsync(cancel);
        await FindWhatIsGoneAsync(there, cancel);
        foreach (var table in _wanted)
        {
            FindOtherTypes(table, there.GetValueOrDefault(table.Name));
            await AddColumnsAsync(table, there.GetValueOrDefault(table.Name), cancel);
        }

        // Only now, since a rule can name the table of another entity.
        foreach (var table in _wanted)
        {
            await FitRulesAsync(table, there.GetValueOrDefault(table.Name), rules, cancel);
        }

        if (_problems.Count > 0)
        {
            return (new Dictionary<string, string>(), [.. _problems.OrderBy(problem => problem.File, StringComparer.Ordinal)]);
        }

        await RemoveEmptyAsync(cancel);
        await FitIndexesAsync(cancel);
        rules = await ReadRulesAsync(cancel);
        var unique = application.Entities
            .SelectMany(entity => entity.Value.Fields.Where(field => field.Unique).Select(field => (Name: rules[(entity.Key, Rule.Unique(field.Name))], Field: field.Name)))
            .ToDictionary(rule => rule.Name, rule => rule.Field);
        return (unique, []);
    }

    private async Task FindWhatIsGoneAsync(Dictionary<string, Dictionary<string, string>> there, CancellationToken cancel)
    {
        foreach (var (name, columns) in there)
        {
            if (_wanted.Find(table => table.Name == name) is not { } table)
            {
                if (await CountAsync(name, "true", cancel) is not (> 0 and var held))
                {
                    _emptyTables.Add(sql.Table(name));
                    continue;
                }

                // Before the dot stands the entity whose rows they are, and that one can still be there.
                var entity = name.Split('.')[0];
                _problems.Add(new Problem(ProblemCode.Database, FileOf(entity), name != entity && application.Entities.ContainsKey(entity) ? "/rows" : "",
                    $"The database has a table for \"{name}\" with something in it, and the application no longer has it: {held}. Bring it back, or remove the table {sql.Table(name)} yourself.")
                { Stuck = StuckAt(name, null, StuckWhy.Gone, held) });
                continue;
            }

            foreach (var column in columns.Keys.Except(table.Fields.Select(field => field.Name)).Order(StringComparer.Ordinal))
            {
                if (await CountAsync(name, $"{Sql.Column(column)} IS NOT NULL", cancel) is not (> 0 and var held))
                {
                    _emptyColumns.Add($"ALTER TABLE {sql.Table(name)} DROP COLUMN {Sql.Column(column)}");
                    continue;
                }

                _problems.Add(new Problem(ProblemCode.Database, FileOf(table.Entity), $"{table.Place}/fields",
                    $"The database has {(table.IsOfRows ? "rows" : "records")} with a value in \"{column}\", and the application no longer has it: {held}. Bring it back, or remove the column {Sql.Column(column)} of {sql.Table(name)} yourself.")
                { Stuck = StuckAt(name, column, StuckWhy.Gone, held) });
            }
        }
    }

    /// <param name="table">The entity, or before and after a dot the entity and the rows.</param>
    private static Stuck StuckAt(string table, string? field, StuckWhy why, long? count, string? limit = null) =>
        table.Split('.') is [var entity, var rows] ? new(why, entity, rows, field, count, limit) : new(why, table, null, field, count, limit);

    /// <returns>How many there are in a table. Nobody can add another one before this is over.</returns>
    private async Task<long> CountAsync(string table, string which, CancellationToken cancel)
    {
        await RunAsync($"LOCK TABLE {sql.Table(table)} IN ACCESS EXCLUSIVE MODE", cancel);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {sql.Table(table)} WHERE {which}", connection);
        return (long)(await command.ExecuteScalarAsync(cancel))!;
    }

    /// <summary>After the rules that the application no longer has, since these can refer to a table. All tables go at once, since they can refer to each other.</summary>
    private async Task RemoveEmptyAsync(CancellationToken cancel)
    {
        foreach (var change in _emptyColumns)
        {
            await RunAsync(change, cancel);
        }

        if (_emptyTables.Count > 0)
        {
            await RunAsync($"DROP TABLE {string.Join(", ", _emptyTables)}", cancel);
        }
    }

    private void FindOtherTypes(KeptTable table, Dictionary<string, string>? columns)
    {
        foreach (var (index, field) in table.Fields.Index().Where(field => !Fits(field.Item, columns)))
        {
            _problems.Add(new Problem(ProblemCode.Database, FileOf(table.Entity), $"{table.Place}/fields/{index}/type",
                $"The database keeps \"{field.Name}\" as {columns![field.Name]}, and this type needs {TypeOf(field.Type)}. Take the change back, or remove the column {Sql.Column(field.Name)} of {sql.Table(table.Name)} yourself.")
            { Stuck = StuckAt(table.Name, field.Name, StuckWhy.OtherType, null) });
        }
    }

    /// <summary>Whether the column of a field can hold it. One that is not there yet will.</summary>
    private static bool Fits(Field field, Dictionary<string, string>? columns) =>
        columns?.GetValueOrDefault(field.Name) is not { } type || type == TypeOf(field.Type);

    private async Task AddColumnsAsync(KeptTable table, Dictionary<string, string>? columns, CancellationToken cancel)
    {
        if (columns is null)
        {
            // The last of it for rows is also what finds those of a record, in their order.
            var own = table.IsOfRows
                ? $"{Sql.Record} uuid NOT NULL REFERENCES {sql.Table(table.Entity)}, {Sql.Position} integer NOT NULL, UNIQUE ({Sql.Record}, {Sql.Position})"
                : $"{Sql.Version} bigint NOT NULL";
            await RunAsync($"CREATE TABLE {sql.Table(table.Name)} ({Sql.Id} uuid PRIMARY KEY, {own})", cancel);
        }

        foreach (var field in table.Fields.Where(field => columns?.ContainsKey(field.Name) != true))
        {
            var (change, column) = ($"ALTER TABLE {sql.Table(table.Name)}", Sql.Column(field.Name));
            if (field.Default is { } begins)
            {
                // The records that are there get it at once, without writing each of them. New ones are given it with all else.
                // It is the name of a choice, letters and digits, so it cannot end the quotes.
                await RunAsync($"{change} ADD COLUMN {column} {TypeOf(field.Type)} DEFAULT '{begins}'", cancel);
                await RunAsync($"{change} ALTER COLUMN {column} DROP DEFAULT", cancel);
            }
            else
            {
                await RunAsync($"{change} ADD COLUMN {column} {TypeOf(field.Type)}", cancel);
            }
        }
    }

    private async Task FitRulesAsync(
        KeptTable kept, Dictionary<string, string>? columns, Dictionary<(string Table, string Rule), string> there, CancellationToken cancel)
    {
        var table = sql.Table(kept.Name);
        // A rule cannot even be asked about when the column has another type.
        var wanted = kept.Fields.Index().Where(field => Fits(field.Item, columns))
            .SelectMany(field => Rule.Of(field.Item, sql, kept).Select(rule => (Place: $"{kept.Place}/fields/{field.Index}", Field: field.Item.Name, Rule: rule))).ToList();
        foreach (var ((_, rule), given) in there.Where(rule => rule.Key.Table == kept.Name && wanted.All(own => own.Rule.Name != rule.Key.Rule)))
        {
            await RunAsync($"ALTER TABLE {table} DROP CONSTRAINT \"{given}\"", cancel);
        }

        foreach (var (place, field, rule) in wanted.Where(own => !there.ContainsKey((kept.Name, own.Rule.Name))))
        {
            // What is found now is still true when the rule is added.
            if (await CountAsync(kept.Name, rule.Broken, cancel) is > 0 and var count)
            {
                _problems.Add(new Problem(ProblemCode.Database, FileOf(kept.Entity), place,
                    $"The database has {(kept.IsOfRows ? "rows" : "records")} that break the rules of \"{field}\", {rule.Says}: {count}. Take the rule back, correct them, then set it again.")
                { Stuck = StuckAt(kept.Name, field, rule.Why, count, rule.Limit) });
            }
            else if (_problems.Count == 0)
            {
                // After a problem nothing is kept, and adding a rule to records with one can fail: an index takes no very long text.
                await RunAsync($"ALTER TABLE {table} ADD {rule.Constraint}", cancel);
            }
        }
    }

    /// <summary>Only its own indexes count here. Whatever else somebody has made in the database stays.</summary>
    private async Task FitIndexesAsync(CancellationToken cancel)
    {
        var there = new HashSet<string>();
        await using (var command = new NpgsqlCommand(
            $"SELECT relname FROM pg_class WHERE relnamespace = '{sql.Schema}'::regnamespace AND relkind = 'i' AND relname ~ '^{OrderIndex.Begin}[0-9a-f]{{{OrderIndex.Digits}}}$'", connection))
        {
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                there.Add(reader.GetString(0));
            }
        }

        var wanted = orders.Indexes().ToList();
        foreach (var name in there.Except(wanted.Select(index => index.Name)))
        {
            await RunAsync($"DROP INDEX {sql.Schema}.\"{name}\"", cancel);
        }

        foreach (var index in wanted.Where(index => !there.Contains(index.Name)))
        {
            await RunAsync($"CREATE INDEX \"{index.Name}\" ON {index.What}", cancel);
        }
    }

    /// <summary>The rules of fields that the database holds, each with the name that it has there.</summary>
    private async Task<Dictionary<(string Table, string Rule), string>> ReadRulesAsync(CancellationToken cancel)
    {
        var rules = new Dictionary<(string, string), string>();
        // The field stands last in a rule of more than one column. What a table has beside its fields begins with "_".
        await using var command = new NpgsqlCommand(
            $"""
            SELECT own.relname, rule.conname, CASE rule.contype WHEN 'u' THEN field.attname END
            FROM pg_constraint rule
            JOIN pg_class own ON own.oid = rule.conrelid
            JOIN pg_attribute field ON field.attrelid = own.oid AND field.attnum = rule.conkey[cardinality(rule.conkey)]
            WHERE own.relnamespace = '{sql.Schema}'::regnamespace AND rule.contype IN ('c', 'u', 'f') AND left(field.attname, 1) <> '_'
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            var given = reader.GetString(1);
            rules[(reader.GetString(0), await reader.IsDBNullAsync(2, cancel) ? given : Rule.Unique(reader.GetString(2)))] = given;
        }

        return rules;
    }

    /// <summary>The columns of the fields of each table and their types.</summary>
    private async Task<Dictionary<string, Dictionary<string, string>>> ReadColumnsAsync(CancellationToken cancel)
    {
        var tables = new Dictionary<string, Dictionary<string, string>>();
        await using var command = new NpgsqlCommand(
            $"""
            SELECT own.relname, field.attname, format_type(field.atttypid, field.atttypmod)
            FROM pg_class own
            JOIN pg_attribute field ON field.attrelid = own.oid AND field.attnum > 0 AND NOT field.attisdropped
            WHERE own.relnamespace = '{sql.Schema}'::regnamespace AND own.relkind = 'r'
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            var table = reader.GetString(0);
            if (!tables.TryGetValue(table, out var columns))
            {
                tables[table] = columns = [];
            }

            if (reader.GetString(1) is var column && !column.StartsWith('_'))
            {
                columns.Add(column, reader.GetString(2));
            }
        }

        return tables;
    }

    private static string FileOf(string entity) => $"entities/{entity}.json";

    private static string TypeOf(FieldType type) => type switch
    {
        FieldType.Text or FieldType.Choice or FieldType.AutoNumber => "text",
        FieldType.Integer => "bigint",
        FieldType.Date => "date",
        FieldType.Reference or FieldType.Person => "uuid",
        _ => throw new InvalidOperationException($"No column can hold a field of type {type}."),
    };

    private async Task RunAsync(string text, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(text, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
