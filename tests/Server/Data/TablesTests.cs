using Npgsql;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

public class TablesTests
{
    private static readonly string[] _all = ["reader", "writer"];

    [Fact]
    public async Task What_is_there_stays_when_an_application_grows()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));

        await using var records = await OpenAsync(database, Companies.With(Companies.Code, Companies.TaxCode));

        var record = Assert.Single((await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Records);
        Assert.Equal("A1", record.Values["code"]);
        Assert.Null(record.Values["taxCode"]);
    }

    [Fact]
    public async Task What_the_application_no_longer_has_is_told_and_stays()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code, Companies.TaxCode), ("code", "A1"), ("taxCode", "7"));
        await Postgres.RunAsync(database, "CREATE TABLE records.product (_id uuid PRIMARY KEY, _version bigint NOT NULL)");

        Assert.Equal(
            [("entities/company.json", "/fields"), ("entities/product.json", "")],
            await ProblemsAsync(database, Companies.With(Companies.Code)));

        await Postgres.RunAsync(database, "DROP TABLE records.product");
        await using var records = await OpenAsync(database, Companies.With(Companies.Code, Companies.TaxCode));
        Assert.Equal("7", Assert.Single((await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Records).Values["taxCode"]);
    }

    [Fact]
    public async Task Records_that_break_new_rules_are_told_and_nothing_is_changed()
    {
        var database = await Postgres.NewDatabaseAsync();
        var loose = Companies.Name with { Required = false, MaxLength = null };
        var before = Companies.With(loose);
        await AddCompanyAsync(database, before, ("name", "Same"));
        await AddCompanyAsync(database, before, ("name", "Same"));
        await AddCompanyAsync(database, before, ("name", "Longer"));
        await AddCompanyAsync(database, before, ("name", null));

        Assert.Equal(
            [("entities/company.json", "/fields/0"), ("entities/company.json", "/fields/0"), ("entities/company.json", "/fields/0"), ("entities/company.json", "/fields/1")],
            await ProblemsAsync(database, Companies.With(loose with { Required = true, Unique = true, MaxLength = 5 }, Companies.Code)));

        // As before: no "code", and the same name may be there again.
        await AddCompanyAsync(database, before, ("name", "Same"));
    }

    [Fact]
    public async Task A_field_that_is_no_longer_unique_may_repeat()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));

        await AddCompanyAsync(database, Companies.With(Companies.Code with { Unique = false }), ("code", "A1"));
    }

    [Fact]
    public async Task Servers_that_start_at_once_do_not_get_in_the_way_of_each_other()
    {
        var database = await Postgres.NewDatabaseAsync();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => await (await OpenAsync(database, Companies.With(Companies.Code, Companies.Name))).DisposeAsync()));
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=1;Username=nobody")]
    [InlineData("Host=nowhere.invalid;Username=nobody")]
    [InlineData("this is no way to connect")]
    public async Task A_database_that_cannot_be_opened_is_a_problem(string database)
    {
        var (_, problems) = await Records.OpenAsync(database, Companies.With(Companies.Code), TestContext.Current.CancellationToken);

        Assert.Equal(ProblemCode.Database, Assert.Single(problems).Code);
    }

    [Fact]
    public async Task A_database_that_refuses_to_make_the_tables_is_a_problem()
    {
        var database = await Postgres.NewDatabaseAsync();
        var user = $"u{Guid.NewGuid():n}";
        await Postgres.RunAsync(database, $"CREATE ROLE {user} LOGIN PASSWORD 'only-for-testing'");
        var asUser = new NpgsqlConnectionStringBuilder(database) { Username = user, Password = "only-for-testing" }.ConnectionString;

        var (records, problems) = await Records.OpenAsync(asUser, Companies.With(Companies.Code), TestContext.Current.CancellationToken);

        Assert.Null(records);
        Assert.Equal(ProblemCode.Database, Assert.Single(problems).Code);
    }

    private static async Task AddCompanyAsync(string database, Application application, params (string Field, string? Value)[] values)
    {
        await using var records = await OpenAsync(database, application);
        await records.CreateAsync(_all, "company", Companies.Entered(values), TestContext.Current.CancellationToken);
    }

    private static async Task<Records> OpenAsync(string database, Application application)
    {
        var (records, problems) = await Records.OpenAsync(database, application, TestContext.Current.CancellationToken);
        Assert.Empty(problems);
        return records!;
    }

    private static async Task<IEnumerable<(string File, string Place)>> ProblemsAsync(string database, Application application)
    {
        var (records, problems) = await Records.OpenAsync(database, application, TestContext.Current.CancellationToken);
        Assert.Null(records);
        Assert.All(problems, problem => Assert.Equal(ProblemCode.Database, problem.Code));
        return problems.Select(problem => (problem.File, problem.Place));
    }
}
