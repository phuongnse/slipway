using Npgsql;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The numbers that Slipway gives to records. A number is counted in the transaction that writes its record, so none is
/// lost when that fails. Until it ends, others who want a number of the same kind wait.
/// </summary>
internal static class Counter
{
    /// <summary>What makes the table. "around" is the text that <see cref="NumberFormat.Around"/> gives.</summary>
    public const string Table =
        """
        CREATE TABLE IF NOT EXISTS slipway.counter (
            application text, entity text, field text, around text, last bigint NOT NULL,
            PRIMARY KEY (application, entity, field, around))
        """;

    /// <summary>The order of numbers, by the size of what is counted in them: 10000 comes after 9999.</summary>
    public const string Order = "slipway.number";

    public const string MakeOrder = $"CREATE COLLATION IF NOT EXISTS {Order} (provider = icu, locale = 'und-u-kn-true')";

    /// <param name="connection">With the transaction that writes the record.</param>
    /// <returns>The next number of a field.</returns>
    public static async Task<string> NextAsync(NpgsqlConnection connection, Application application, Sql sql, string entity, Field field, CancellationToken cancel)
    {
        // The moment that the history gets too. The clock of the database is the same for all servers.
        await using var clock = new NpgsqlCommand("SELECT now()", connection);
        var now = new DateTimeOffset((DateTime)(await clock.ExecuteScalarAsync(cancel))!);
        var around = field.Format!.Around(now, application.TimeZone);
        while (true)
        {
            await using var count = new NpgsqlCommand(
                """
                INSERT INTO slipway.counter VALUES ($1, $2, $3, $4, 1)
                ON CONFLICT (application, entity, field, around) DO UPDATE SET last = counter.last + 1
                RETURNING last
                """, connection)
            {
                Parameters = { new() { Value = application.Name }, new() { Value = entity }, new() { Value = field.Name }, new() { Value = around } },
            };
            var number = field.Format.Number(around, (long)(await count.ExecuteScalarAsync(cancel))!);

            // One that is there already comes from before the field had this format or this type.
            await using var taken = new NpgsqlCommand($"SELECT 1 FROM {sql.Table(entity)} WHERE {Sql.Column(field.Name)} = $1", connection) { Parameters = { new() { Value = number } } };
            if (await taken.ExecuteScalarAsync(cancel) is null)
            {
                return number;
            }
        }
    }
}
