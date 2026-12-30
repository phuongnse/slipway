using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// Makes the tables fit an application. It never removes a table, a column or a record: all that it drops is the unique
/// rule of a field that no longer has it. When something is there that the application does not have, or a record breaks
/// a rule, that is a problem, and nothing is changed.
/// </summary>
internal sealed class Tables(Application application, NpgsqlConnection connection)
{
    // Any number will do, as long as nothing else in this database locks it.
    private const long Starting = 0x534C4950;

    private readonly List<Problem> _problems = [];

    /// <returns>The field behind each rule that the database holds, by the name of the rule, or everything that does not fit.</returns>
    public async Task<(IReadOnlyDictionary<string, string> Unique, IReadOnlyList<Problem> Problems)> FitAsync(CancellationToken cancel)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // Of two servers that start at once, the second waits here and then finds everything done.
        await RunAsync($"SELECT pg_advisory_xact_lock({Starting})", cancel);
        await RunAsync($"CREATE SCHEMA IF NOT EXISTS {Sql.Schema}", cancel);
        var there = await ReadColumnsAsync(cancel);
        foreach (var table in there.Keys)
        {
            // What is checked now is still true when the rules are added.
            await RunAsync($"LOCK TABLE {Sql.Table(table)} IN ACCESS EXCLUSIVE MODE", cancel);
        }

        FindWhatIsGone(there);
        foreach (var (name, entity) in application.Entities.Where(entity => there.ContainsKey(entity.Key)))
        {
            await FindBrokenRulesAsync(name, entity, there[name], cancel);
        }

        if (_problems.Count > 0)
        {
            return (new Dictionary<string, string>(), [.. _problems.OrderBy(problem => problem.File, StringComparer.Ordinal)]);
        }

        foreach (var (name, entity) in application.Entities)
        {
            await AddAsync(name, entity, there.GetValueOrDefault(name), cancel);
        }

        await FitUniqueAsync(cancel);
        var unique = (await ReadUniqueAsync(cancel)).ToDictionary(rule => rule.Name, rule => rule.Field);
        await transaction.CommitAsync(cancel);
        return (unique, []);
    }

    private void FindWhatIsGone(Dictionary<string, HashSet<string>> there)
    {
        foreach (var (table, columns) in there.OrderBy(table => table.Key, StringComparer.Ordinal))
        {
            if (!application.Entities.TryGetValue(table, out var entity))
            {
                _problems.Add(new Problem(ProblemCode.Database, FileOf(table), "",
                    $"The database has a table for \"{table}\", and the application no longer has it. Bring it back, or remove the table {Sql.Table(table)} yourself."));
                continue;
            }

            foreach (var column in columns.Except(entity.Fields.Select(field => field.Name)).Order(StringComparer.Ordinal))
            {
                _problems.Add(new Problem(ProblemCode.Database, FileOf(table), "/fields",
                    $"The database has a \"{column}\" for each record, and the application no longer has it. Bring it back, or remove the column {Sql.Column(column)} of {Sql.Table(table)} yourself."));
            }
        }
    }

    private async Task FindBrokenRulesAsync(string name, Entity entity, HashSet<string> columns, CancellationToken cancel)
    {
        foreach (var (index, field) in entity.Fields.Index())
        {
            var column = Sql.Column(field.Name);
            var isThere = columns.Contains(field.Name);
            if (field.Required)
            {
                await FindAsync(isThere ? $"{column} IS NULL" : "true", "without a value");
            }

            if (isThere && field.MaxLength is { } length)
            {
                await FindAsync($"char_length({column}) > {length}", $"longer than {length} characters");
            }

            if (isThere && field.Unique)
            {
                await FindAsync($"{column} IN (SELECT {column} FROM {Sql.Table(name)} GROUP BY {column} HAVING count(*) > 1)", "the same as another");
            }

            async Task FindAsync(string broken, string says)
            {
                await using var command = new NpgsqlCommand($"SELECT count(*) FROM {Sql.Table(name)} WHERE {broken}", connection);
                if (await command.ExecuteScalarAsync(cancel) is long and > 0 and var count)
                {
                    _problems.Add(new Problem(ProblemCode.Database, FileOf(name), $"/fields/{index}",
                        $"The database has records that break the rules of \"{field.Name}\", {says}: {count}. Take the rule back, correct those records, then set it again."));
                }
            }
        }
    }

    private async Task AddAsync(string name, Entity entity, HashSet<string>? columns, CancellationToken cancel)
    {
        if (columns is null)
        {
            await RunAsync($"CREATE TABLE {Sql.Table(name)} ({Sql.Id} uuid PRIMARY KEY, {Sql.Version} bigint NOT NULL)", cancel);
        }

        foreach (var field in entity.Fields.Where(field => columns?.Contains(field.Name) != true))
        {
            await RunAsync($"ALTER TABLE {Sql.Table(name)} ADD COLUMN {Sql.Column(field.Name)} {TypeOf(field.Type)}", cancel);
        }
    }

    /// <summary>
    /// The database holds only this rule, since two people at once could break it together. The other rules are
    /// checked by <see cref="Entry"/>.
    /// </summary>
    private async Task FitUniqueAsync(CancellationToken cancel)
    {
        var wanted = application.Entities.SelectMany(entity => entity.Value.Fields.Where(field => field.Unique).Select(field => (Table: entity.Key, Field: field.Name))).ToHashSet();
        foreach (var (table, field, name) in await ReadUniqueAsync(cancel))
        {
            if (!wanted.Remove((table, field)))
            {
                await RunAsync($"ALTER TABLE {Sql.Table(table)} DROP CONSTRAINT \"{name}\"", cancel);
            }
        }

        foreach (var (table, field) in wanted)
        {
            await RunAsync($"ALTER TABLE {Sql.Table(table)} ADD UNIQUE ({Sql.Column(field)})", cancel);
        }
    }

    private async Task<List<(string Table, string Field, string Name)>> ReadUniqueAsync(CancellationToken cancel)
    {
        var found = new List<(string, string, string)>();
        await using var command = new NpgsqlCommand(
            $"""
            SELECT own.relname, field.attname, rule.conname
            FROM pg_constraint rule
            JOIN pg_class own ON own.oid = rule.conrelid
            JOIN pg_attribute field ON field.attrelid = own.oid AND field.attnum = rule.conkey[1]
            WHERE own.relnamespace = '{Sql.Schema}'::regnamespace AND rule.contype = 'u'
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            found.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return found;
    }

    /// <summary>The columns of each table, without the two that every table has.</summary>
    private async Task<Dictionary<string, HashSet<string>>> ReadColumnsAsync(CancellationToken cancel)
    {
        var tables = new Dictionary<string, HashSet<string>>();
        await using var command = new NpgsqlCommand(
            $"""
            SELECT own.relname, field.attname
            FROM pg_class own
            JOIN pg_attribute field ON field.attrelid = own.oid AND field.attnum > 0 AND NOT field.attisdropped
            WHERE own.relnamespace = '{Sql.Schema}'::regnamespace AND own.relkind = 'r'
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            var table = reader.GetString(0);
            if (!tables.TryGetValue(table, out var columns))
            {
                tables[table] = columns = [];
            }

            if (reader.GetString(1) is not (Sql.Id or Sql.Version) and var column)
            {
                columns.Add(column);
            }
        }

        return tables;
    }

    private static string FileOf(string entity) => $"entities/{entity}.json";

    private static string TypeOf(FieldType type) => type switch
    {
        FieldType.Text => "text",
        _ => throw new InvalidOperationException($"No column can hold a field of type {type}."),
    };

    private async Task RunAsync(string sql, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
