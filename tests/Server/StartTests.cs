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

        // Some systems write the names of environment variables in capitals.
        string[] settings = [.. Installation.Settings(database, "http://127.0.0.1:1", sample).Concat(Installation.OfCompanies("http://127.0.0.1:1")).Select(setting => setting.Replace("signIns:officers", "SIGNINS:OFFICERS", StringComparison.Ordinal))];
        await using var app = await SlipwayServer.BuildAsync(settings);
        await app.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Every_setting_that_is_missing_is_told_at_once()
    {
        var (code, _, errors) = await Installation.RunAsync();
        Assert.Equal(1, code);
        Assert.All(["--application", "--database"], setting => Assert.Contains(setting, errors, StringComparison.Ordinal));

        // Which sign-ins there are, only an application says.
        var sample = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");
        (code, _, errors) = await Installation.RunAsync("--application", sample);
        Assert.Equal(1, code);
        Assert.All(["--database", "--signIns:officers:address", "--signIns:officers:client", "signIns__officers__secret", "--signIns:companies:address", "--signIns:companies:claims:company"], setting => Assert.Contains(setting, errors, StringComparison.Ordinal));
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

    /// <summary>A setting that is passed over in silence could be the one that keeps others out.</summary>
    [Theory]
    [InlineData("signIns:officers:require:hd", "example.com", "signIns:officers:require")]
    [InlineData("signIns:officers:requires", "example.com", "signIns:officers:requires")]
    [InlineData("signIns:officers:requires:hd", "", "signIns:officers:requires")]
    [InlineData("signIns:officers:claims", "company_code", "signIns:officers:claims")]
    [InlineData("signIns:officers:claims:company", "code", "signIns:officers:claims:company")]
    [InlineData("signIns:guests:address", "https://example.com", "signIns:guests")]
    // The name from before there could be several.
    [InlineData("signIn:officers:requires:hd", "example.com", "signIn")]
    public async Task A_setting_of_a_sign_in_that_says_nothing_is_told(string setting, string value, string told)
    {
        string[] settings = [.. Installation.Settings("Host=127.0.0.1;Port=1", "http://127.0.0.1:1"), $"--{setting}={value}"];

        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => SlipwayServer.BuildAsync(settings));

        Assert.Contains($"setting {told}", Assert.Single(refused.Problems).Message, StringComparison.Ordinal);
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
