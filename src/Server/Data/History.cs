using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;

namespace Slipway.Server.Data;

/// <summary>
/// What happened to the records of all applications: who added or changed one, when, and what each value was before and
/// after. An entry is written in the transaction of the change itself, so there is never one without the other.
/// </summary>
internal static class History
{
    /// <summary>
    /// What makes the table, after those of <see cref="People"/>. An entry has the version that its record got by the
    /// change. The first is the one that added it, except for a record that is older than this table.
    /// </summary>
    public const string Table =
        """
        CREATE TABLE IF NOT EXISTS slipway.history (
            record uuid, version bigint, application text NOT NULL, entity text NOT NULL,
            person uuid NOT NULL REFERENCES slipway.person, at timestamptz NOT NULL DEFAULT now(), changes jsonb NOT NULL,
            PRIMARY KEY (record, version))
        """;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    /// <param name="application">Whose record it is, by its name.</param>
    /// <param name="changes">
    /// By its name, the <see cref="Change"/> of each field that has another value now, and of each kind of rows a list
    /// with the <see cref="RowChange"/> of each row that is not as it was.
    /// </param>
    /// <returns>What writes an entry.</returns>
    public static NpgsqlBatchCommand Entry(string application, string entity, RecordVersion record, Person person, IReadOnlyDictionary<string, object> changes) =>
        new("INSERT INTO slipway.history (record, version, application, entity, person, changes) VALUES ($1, $2, $3, $4, $5, $6::jsonb)")
        {
            Parameters =
            {
                new() { Value = record.Id },
                new() { Value = record.Version },
                new() { Value = application },
                new() { Value = entity },
                new() { Value = person.Id },
                new() { Value = JsonSerializer.Serialize(changes, _json) },
            },
        };
}

/// <summary>The value of a field before and after a change, or null where it had none.</summary>
internal sealed record Change(string? Old, string? New)
{
    /// <summary>What makes one set of values the other. A value that is as it was is no change.</summary>
    public static Dictionary<string, Change> Between(IReadOnlyDictionary<string, string?>? old, IReadOnlyDictionary<string, string?>? now) => (now ?? old ?? new Dictionary<string, string?>()).Keys
        .Select(field => (Field: field, Change: new Change(old?.GetValueOrDefault(field), now?.GetValueOrDefault(field))))
        .Where(field => field.Change.Old != field.Change.New).ToDictionary(field => field.Field, field => field.Change);
}

/// <param name="Changes">Each field of the row that has another value now. One that was removed has none now.</param>
internal sealed record RowChange(Guid Row, RowWas Was, IReadOnlyDictionary<string, Change> Changes);

internal enum RowWas
{
    Added,
    Changed,
    Removed,
}
