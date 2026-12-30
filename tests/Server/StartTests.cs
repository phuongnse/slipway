using System.Diagnostics;
using Npgsql;
using Slipway.Server;

namespace Slipway.Tests.Server;

public class StartTests
{
    [Fact]
    public async Task An_application_with_a_mistake_does_not_run_and_the_mistake_is_told()
    {
        var folder = Directory.CreateTempSubdirectory("slipway-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "application.json"), """{ "name": "permits", "languages": ["vi"], "colour": "red" }""", TestContext.Current.CancellationToken);

            var (code, errors) = await RunAsync("--application", folder.FullName);

            Assert.Equal(1, code);
            Assert.Contains("application.json /colour", errors, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Without_an_application_nothing_runs() => Assert.Equal(1, (await RunAsync()).Code);

    [Fact]
    public async Task Without_its_database_an_application_does_not_run()
    {
        var application = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");

        Assert.Equal(1, (await RunAsync("--application", application)).Code);
        Assert.Equal(1, (await RunAsync("--application", application, "--database", "Host=127.0.0.1;Port=1;Username=nobody")).Code);
    }

    [Fact(Timeout = 60_000)]
    public async Task The_connections_to_the_database_are_closed_when_the_server_ends()
    {
        var application = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");
        // With a pool, as somebody has who starts it.
        var database = new NpgsqlConnectionStringBuilder(await Postgres.NewDatabaseAsync()) { Pooling = true }.ConnectionString;

        await using (await SlipwayServer.BuildAsync(["--application", application, "--database", database]))
        {
        }

        // PostgreSQL takes a moment to see that a connection is closed.
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(database) { Database = "postgres", Pooling = false }.ConnectionString);
        await using var command = source.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = $1");
        command.Parameters.Add(new NpgsqlParameter { Value = new NpgsqlConnectionStringBuilder(database).Database });
        while (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is not 0L)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Runs the program itself, as somebody does who starts it.</summary>
    private static async Task<(int Code, string Errors)> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [typeof(SlipwayServer).Assembly.Location, "--urls", "http://127.0.0.1:0", .. args]) { RedirectStandardError = true };
        using var server = Process.Start(start)!;
        try
        {
            var errors = await server.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            await server.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (server.ExitCode, errors);
        }
        finally
        {
            server.Kill();
        }
    }
}
