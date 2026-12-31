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
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "application.json"), """{ "name": "permits", "languages": ["vi"], "timeZone": "Asia/Ho_Chi_Minh", "colour": "red" }""", TestContext.Current.CancellationToken);

            var (code, _, errors) = await Installation.RunAsync("--application", folder.FullName);

            Assert.Equal(1, code);
            Assert.Contains("application.json /colour", errors, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The sample is the application that proves the platform, so it must be read and run. Its content is not compared here, since it may grow.</summary>
    [Fact]
    public async Task The_sample_starts()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");
        var database = await Postgres.NewDatabaseAsync();

        await using var app = await SlipwayServer.BuildAsync(Installation.Settings(database, "http://127.0.0.1:1", sample));
        await app.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Every_setting_that_is_missing_is_told_at_once()
    {
        var (code, _, errors) = await Installation.RunAsync();

        Assert.Equal(1, code);
        Assert.All(["--application", "--database", "--signIn:address", "--signIn:client", "signIn__secret"], setting => Assert.Contains(setting, errors, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_its_database_an_application_does_not_run()
    {
        var (code, _, errors) = await Installation.RunAsync(Installation.Settings("Host=127.0.0.1;Port=1;Username=nobody", "http://127.0.0.1:1"));

        Assert.Equal(1, code);
        Assert.Contains("The database cannot be used.", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://keycloak.example.com/realms/slipway")]
    [InlineData("keycloak.example.com/realms/slipway")]
    public async Task Without_encryption_people_sign_in_on_the_same_machine_only(string address)
    {
        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => SlipwayServer.BuildAsync(Installation.Settings("Host=127.0.0.1;Port=1", address)));

        Assert.Contains(address, Assert.Single(refused.Problems).Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = 60_000)]
    public async Task The_connections_to_the_database_are_closed_when_the_server_ends()
    {
        // With a pool, as somebody has who starts it.
        var database = new NpgsqlConnectionStringBuilder(await Postgres.NewDatabaseAsync()) { Pooling = true }.ConnectionString;

        await using (await SlipwayServer.BuildAsync(Installation.Settings(database, "http://127.0.0.1:1")))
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
}
