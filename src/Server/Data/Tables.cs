using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// Makes the tables fit an application. It never removes a table, a column or a record: all that it drops is a rule that
/// the application no longer has. When something is there that the application does not have, or a record breaks a new
/// rule, that is a problem, and nothing is changed.
/// </summary>
internal sealed class Tables(Application application, Sql sql, NpgsqlConnection connection)
{
    // Any number will do, as long as nothing else in this database locks it.
    private const long Starting = 0x534C4950;

    private readonly List<Problem> _problems = [];

    /// <returns>The field behind each unique rule, by the name that the rule has in the database, or everything that does not fit.</returns>
    public async Task<(IReadOnlyDictionary<string, string> Unique, IReadOnlyList<Problem> Problems)> FitAsync(CancellationToken cancel)
    {
        // It is committed only when there is no problem. Until then nobody sees what was changed, and otherwise nobody ever does.
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // Of two servers that start at once, the second waits here and then finds everything done.
        await RunAsync($"SELECT pg_advisory_xact_lock({Starting})", cancel);
        await RunAsync($"CREATE SCHEMA IF NOT EXISTS {sql.Schema}", cancel);
        var there = await ReadColumnsAsync(cancel);
        var rules = await ReadRulesAsync(cancel);
        FindWhatIsGone(there);
        foreach (var (name, entity) in application.Entities)
        {
            await AddColumnsAsync(name, entity, there.GetValueOrDefault(name), cancel);
            await FitRulesAsync(name, entity, rules, cancel);
        }

        if (_problems.Count > 0)
        {
            return (new Dictionary<string, string>(), [.. _problems.OrderBy(problem => problem.File, StringComparer.Ordinal)]);
        }

        rules = await ReadRulesAsync(cancel);
        var unique = application.Entities
            .SelectMany(entity => entity.Value.Fields.Where(field => field.Unique).Select(field => (Name: rules[(entity.Key, Rule.Unique(field.Name))], Field: field.Name)))
            .ToDictionary(rule => rule.Name, rule => rule.Field);
        await transaction.CommitAsync(cancel);
        return (unique, []);
    }

    private void FindWhatIsGone(Dictionary<string, HashSet<string>> there)
    {
        foreach (var (table, columns) in there)
        {
            if (!application.Entities.TryGetValue(table, out var entity))
            {
                _problems.Add(new Problem(ProblemCode.Database, FileOf(table), "",
                    $"The database has a table for \"{table}\", and the application no longer has it. Bring it back, or remove the table {sql.Table(table)} yourself."));
                continue;
            }

            foreach (var column in columns.Except(entity.Fields.Select(field => field.Name)).Order(StringComparer.Ordinal))
            {
                _problems.Add(new Problem(ProblemCode.Database, FileOf(table), "/fields",
                    $"The database has a \"{column}\" for each record, and the application no longer has it. Bring it back, or remove the column {Sql.Column(column)} of {sql.Table(table)} yourself."));
            }
        }
    }

    private async Task AddColumnsAsync(string name, Entity entity, HashSet<string>? columns, CancellationToken cancel)
    {
        if (columns is null)
        {
            await RunAsync($"CREATE TABLE {sql.Table(name)} ({Sql.Id} uuid PRIMARY KEY, {Sql.Version} bigint NOT NULL)", cancel);
        }

        foreach (var field in entity.Fields.Where(field => columns?.Contains(field.Name) != true))
        {
            await RunAsync($"ALTER TABLE {sql.Table(name)} ADD COLUMN {Sql.Column(field.Name)} {TypeOf(field.Type)}", cancel);
        }
    }

    private async Task FitRulesAsync(string name, Entity entity, Dictionary<(string Table, string Rule), string> there, CancellationToken cancel)
    {
        var table = sql.Table(name);
        var wanted = entity.Fields.Index().SelectMany(field => Rule.Of(field.Item, table).Select(rule => (Place: $"/fields/{field.Index}", Field: field.Item.Name, Rule: rule))).ToList();
        foreach (var ((_, rule), given) in there.Where(rule => rule.Key.Table == name && wanted.All(own => own.Rule.Name != rule.Key.Rule)))
        {
            await RunAsync($"ALTER TABLE {table} DROP CONSTRAINT \"{given}\"", cancel);
        }

        foreach (var (place, field, rule) in wanted.Where(own => !there.ContainsKey((name, own.Rule.Name))))
        {
            // What is found now is still true when the rule is added.
            await RunAsync($"LOCK TABLE {table} IN ACCESS EXCLUSIVE MODE", cancel);
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE {rule.Broken}", connection);
            if (await command.ExecuteScalarAsync(cancel) is long and > 0 and var count)
            {
                _problems.Add(new Problem(ProblemCode.Database, FileOf(name), place,
                    $"The database has records that break the rules of \"{field}\", {rule.Says}: {count}. Take the rule back, correct those records, then set it again."));
            }
            else if (_problems.Count == 0)
            {
                // After a problem nothing is kept, and adding a rule to records with one can fail: an index takes no very long text.
                await RunAsync($"ALTER TABLE {table} ADD {rule.Constraint}", cancel);
            }
        }
    }

    /// <summary>The rules that the database holds, each with the name that it has there.</summary>
    private async Task<Dictionary<(string Table, string Rule), string>> ReadRulesAsync(CancellationToken cancel)
    {
        var rules = new Dictionary<(string, string), string>();
        await using var command = new NpgsqlCommand(
            $"""
            SELECT own.relname, rule.conname, CASE rule.contype WHEN 'u' THEN field.attname END
            FROM pg_constraint rule
            JOIN pg_class own ON own.oid = rule.conrelid
            JOIN pg_attribute field ON field.attrelid = own.oid AND field.attnum = rule.conkey[1]
            WHERE own.relnamespace = '{sql.Schema}'::regnamespace AND rule.contype IN ('c', 'u')
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            var given = reader.GetString(1);
            rules[(reader.GetString(0), await reader.IsDBNullAsync(2, cancel) ? given : Rule.Unique(reader.GetString(2)))] = given;
        }

        return rules;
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

    private async Task RunAsync(string text, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(text, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
