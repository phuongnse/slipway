using Npgsql;
using Testcontainers.PostgreSql;

namespace Slipway.Tests.Server;

/// <summary>One PostgreSQL for a run of the tests. Each test takes a database of its own, so none sees what another does.</summary>
internal static class Postgres
{
    private static readonly Lazy<Task<string>> _started = new(StartAsync);

    /// <returns>How to connect to a new, empty database.</returns>
    public static async Task<string> NewDatabaseAsync()
    {
        var server = await _started.Value;
        var name = $"t{Guid.NewGuid():n}";
        await RunAsync(server, $"CREATE DATABASE {name}");

        // Without a pool, no connection stays open after a test.
        return new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
    }

    public static async Task RunAsync(string database, string sql)
    {
        await using var source = NpgsqlDataSource.Create(database);
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string> StartAsync()
    {
        // It is removed when the tests end, however they end.
        var container = new PostgreSqlBuilder("postgres:18-alpine").Build();
        await container.StartAsync();
        return new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Pooling = false }.ConnectionString;
    }
}
