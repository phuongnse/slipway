using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// What happened to the records of all applications: who added or changed one, when, and what each value was before and
/// after. An entry is written in the transaction of the change itself, so there is never one without the other.
/// </summary>
internal static class History
{
    /// <summary>
    /// What makes its table, after those of <see cref="Accounts"/>. An entry has the version that its record got by the
    /// change. The first is the one that added it, except for a record that is older than this table.
    /// </summary>
    public static readonly IReadOnlyList<string> Tables =
    [
        """
        CREATE TABLE IF NOT EXISTS slipway.history (
            record uuid, version bigint, application text NOT NULL, entity text NOT NULL,
            person uuid NOT NULL REFERENCES slipway.person, at timestamptz NOT NULL DEFAULT now(), changes jsonb NOT NULL,
            PRIMARY KEY (record, version))
        """,

        // The workflow that made the change, or nothing when somebody added or updated the record.
        "ALTER TABLE slipway.history ADD COLUMN IF NOT EXISTS workflow text",
    ];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    /// <param name="application">Whose record it is, by its name.</param>
    /// <param name="changes">
    /// By its name, the <see cref="Change"/> of each field that has another value now, and of each kind of rows a list
    /// with the <see cref="RowChange"/> of each row that is not as it was.
    /// </param>
    /// <param name="workflow">The one that made the change, or null when it was none.</param>
    /// <returns>What writes an entry.</returns>
    public static NpgsqlBatchCommand Entry(
        string application, string entity, RecordVersion record, Person person, IReadOnlyDictionary<string, object> changes, string? workflow = null) =>
        new("INSERT INTO slipway.history (record, version, application, entity, person, changes, workflow) VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7)")
        {
            Parameters =
            {
                new() { Value = record.Id },
                new() { Value = record.Version },
                new() { Value = application },
                new() { Value = entity },
                new() { Value = person.Id },
                new() { Value = JsonSerializer.Serialize(changes, _json) },
                new() { Value = (object?)workflow ?? DBNull.Value },
            },
        };

    /// <param name="application">Whose record it is, by its name.</param>
    /// <param name="person">Who asks.</param>
    /// <param name="tellsPeople">Whether they get to know who made a change that they did not make themselves.</param>
    /// <param name="page">Which page, from 0.</param>
    /// <returns>What happened to a record, the newest first, and how many entries there are on all pages. What the entity does not have any more is left out.</returns>
    public static async Task<(List<HistoryEntry> Entries, long Total)> ReadAsync(
        NpgsqlConnection connection, string application, string name, Entity entity, Guid record, Person person, bool tellsPeople, int page, int pageSize, CancellationToken cancel)
    {
        // By its key it finds them without looking at those of others. The rest only makes sure whose they are.
        const string Whose = "WHERE record = $1 AND application = $2 AND entity = $3";
        await using var count = Command($"SELECT count(*) FROM slipway.history {Whose}");
        var total = (long)(await count.ExecuteScalarAsync(cancel))!;
        await using var command = Command(
            $"""
            SELECT version, person.name, at, changes, workflow, person.id FROM slipway.history JOIN slipway.person ON person.id = history.person {Whose}
            ORDER BY version DESC LIMIT {pageSize} OFFSET {(long)page * pageSize}
            """);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var entries = new List<HistoryEntry>();
        while (await reader.ReadAsync(cancel))
        {
            var changes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(reader.GetString(3), _json)!;
            entries.Add(Only(entity, Fits, new HistoryEntry(
                reader.GetInt64(0),
                tellsPeople || reader.GetGuid(5) == person.Id ? reader.GetString(1) : null,
                await reader.GetFieldValueAsync<DateTimeOffset>(2, cancel),
                reader.GetInt64(0) == 1,
                await reader.IsDBNullAsync(4, cancel) ? null : reader.GetString(4),
                Of<Change>(changes, entity.Fields.Select(field => field.Name), JsonValueKind.Object),
                Of<List<RowChange>>(changes, entity.Rows.Select(kind => kind.Name), JsonValueKind.Array)
                    .ToDictionary(kind => kind.Key, kind => (IReadOnlyList<RowChange>)kind.Value))));
        }

        return (entries, total);

        NpgsqlCommand Command(string sql) =>
            new(sql, connection) { Parameters = { new() { Value = record }, new() { Value = application }, new() { Value = name } } };
    }

    /// <summary>The changes with one of these names. Fields and rows are told apart by their form, since a name can have been that of the other.</summary>
    private static Dictionary<string, T> Of<T>(Dictionary<string, JsonElement> changes, IEnumerable<string> names, JsonValueKind form) => names
        .Where(name => changes.TryGetValue(name, out var change) && change.ValueKind == form)
        .ToDictionary(name => name, name => changes[name].Deserialize<T>(_json)!);

    /// <returns>An entry with only those values of fields that can be told.</returns>
    public static HistoryEntry Only(Entity entity, Func<Field, string?, bool> told, HistoryEntry entry)
    {
        return entry with
        {
            Fields = Of(entity.Fields, entry.Fields),
            Rows = entry.Rows.ToDictionary(kind => kind.Key, kind =>
            {
                var fields = entity.Rows.Single(rows => rows.Name == kind.Key).Fields;
                return (IReadOnlyList<RowChange>)[.. kind.Value.Select(row => row with
                {
                    Changes = Of(fields, row.Changes),
                    Unchanged = fields.Where(field => row.Unchanged?.TryGetValue(field.Name, out var value) == true && told(field, value))
                        .ToDictionary(field => field.Name, field => row.Unchanged![field.Name]),
                })];
            }),
        };

        Dictionary<string, Change> Of(IReadOnlyList<Field> fields, IReadOnlyDictionary<string, Change> changes) => fields
            .Where(field => changes.TryGetValue(field.Name, out var change) && told(field, change.Old) && told(field, change.New))
            .ToDictionary(field => field.Name, field => changes[field.Name]);
    }

    /// <summary>Whether a field can have had this value. Otherwise it is that of another one, which had its name before.</summary>
    private static bool Fits(Field field, string? value) => value is null || field.Type switch
    {
        FieldType.Integer => long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        FieldType.Reference or FieldType.Person => Guid.TryParse(value, out _),
        FieldType.Date => DateOnly.TryParseExact(value, Data.Entry.DateForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        _ => true,
    };
}

/// <summary>One change of a record. Each has the version that the record got by it.</summary>
/// <param name="Person">What people call who made it, as they are called now, or null when whoever asks may not know who it was.</param>
/// <param name="Added">Whether it added the record.</param>
/// <param name="Workflow">The name of the workflow that made it, or null when it was none.</param>
/// <param name="Fields">Each field that got another value.</param>
/// <param name="Rows">Of each kind, the rows that are not as they were.</param>
public sealed record HistoryEntry(
    long Version,
    string? Person,
    DateTimeOffset At,
    bool Added,
    string? Workflow,
    IReadOnlyDictionary<string, Change> Fields,
    IReadOnlyDictionary<string, IReadOnlyList<RowChange>> Rows);

/// <param name="References">What people see now of each record or person that a value refers to, by its id. One that they may not see is not there.</param>
/// <param name="Total">How many entries there are on all pages.</param>
public sealed record HistoryPage(IReadOnlyList<HistoryEntry> Entries, IReadOnlyDictionary<string, string> References, long Total);

/// <summary>The value of a field before and after a change, or null where it had none.</summary>
public sealed record Change(string? Old, string? New)
{
    /// <summary>What makes one set of values the other. A value that is as it was is no change.</summary>
    public static Dictionary<string, Change> Between(IReadOnlyDictionary<string, string?>? old, IReadOnlyDictionary<string, string?>? now) => (now ?? old ?? new Dictionary<string, string?>()).Keys
        .Select(field => (Field: field, Change: new Change(old?.GetValueOrDefault(field), now?.GetValueOrDefault(field))))
        .Where(field => field.Change.Old != field.Change.New).ToDictionary(field => field.Field, field => field.Change);
}

/// <param name="Changes">Each field of the row that has another value now. One that was removed has none now.</param>
/// <param name="Unchanged">
/// The other values of a row that was changed, by which people know it. Null where nothing has kept them, as in entries
/// that are older than this.
/// </param>
public sealed record RowChange(
    Guid Row,
    RowWas Was,
    IReadOnlyDictionary<string, Change> Changes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Unchanged = null);

public enum RowWas
{
    Added,
    Changed,
    Removed,
}
