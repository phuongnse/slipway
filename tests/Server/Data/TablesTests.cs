using System.Collections.Concurrent;
using System.Security.Cryptography;
using Npgsql;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

public sealed class TablesTests : IAsyncDisposable
{
    private static readonly string[] _all = ["reader", "writer"];

    private readonly ConcurrentBag<Database> _opened = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var database in _opened)
        {
            await database.DisposeAsync();
        }
    }

    [Fact]
    public async Task What_is_there_stays_when_an_application_grows()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));

        var records = await OpenAsync(database, Companies.With(Companies.Code, Companies.TaxCode));

        var record = Assert.Single((await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Records);
        Assert.Equal("A1", record.Values["code"]);
        Assert.Null(record.Values["taxCode"]);
    }

    [Fact]
    public async Task What_the_application_no_longer_has_is_told_and_stays()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code, Companies.TaxCode), ("code", "A1"), ("taxCode", "7"));
        await Postgres.RunAsync(database, $"CREATE TABLE {Companies.Table("product")} (_id uuid PRIMARY KEY, _version bigint NOT NULL)");

        Assert.Equal(
            [("entities/company.json", "/fields"), ("entities/product.json", "")],
            await ProblemsAsync(database, Companies.With(Companies.Code)));

        await Postgres.RunAsync(database, $"DROP TABLE {Companies.Table("product")}");
        var records = await OpenAsync(database, Companies.With(Companies.Code, Companies.TaxCode));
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
    public async Task A_text_too_long_to_become_unique_is_told_like_any_broken_rule()
    {
        var database = await Postgres.NewDatabaseAsync();
        var loose = Companies.Name with { MaxLength = null };
        // Random, or PostgreSQL would press it small enough for an index.
        await AddCompanyAsync(database, Companies.With(loose), ("name", Convert.ToBase64String(RandomNumberGenerator.GetBytes(6000))));

        Assert.Equal([("entities/company.json", "/fields/0")], await ProblemsAsync(database, Companies.With(loose with { Unique = true, MaxLength = 500 })));
    }

    [Fact]
    public async Task A_field_that_is_no_longer_unique_may_repeat()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));

        await AddCompanyAsync(database, Companies.With(Companies.Code with { Unique = false }), ("code", "A1"));
    }

    [Fact]
    public async Task A_new_field_that_is_required_is_told_once_when_there_are_records()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));

        Assert.Equal([("entities/company.json", "/fields/1")], await ProblemsAsync(database, Companies.With(Companies.Code, Companies.Name)));

        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "B2"));
    }

    [Fact]
    public async Task Rules_change_with_the_application()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));
        var loose = Companies.Code with { Required = false, MaxLength = 8 };
        await AddCompanyAsync(database, Companies.With(loose), ("code", "Longer"));
        await AddCompanyAsync(database, Companies.With(loose), ("code", null));

        Assert.Equal(
            [("entities/company.json", "/fields/0"), ("entities/company.json", "/fields/0")],
            await ProblemsAsync(database, Companies.With(Companies.Code)));
    }

    [Theory]
    [InlineData("NULL")]
    [InlineData("'Longer'")]
    [InlineData("'A1'")]
    public async Task The_database_itself_lets_no_wrong_record_in(string code)
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code), ("code", "A1"));

        await Assert.ThrowsAsync<PostgresException>(() => Postgres.RunAsync(database, $"INSERT INTO {Companies.Table("company")} VALUES (gen_random_uuid(), 1, {code})"));
    }

    [Fact]
    public async Task A_start_that_changes_nothing_does_not_touch_the_records()
    {
        var database = await Postgres.NewDatabaseAsync();
        var application = Companies.With(Companies.Code, Companies.Name, Companies.TaxCode);
        await OpenAsync(database, application);
        await using var source = NpgsqlDataSource.Create(database);
        await using var other = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var transaction = await other.BeginTransactionAsync(TestContext.Current.CancellationToken);

        // Whoever looked at a record now would wait for good.
        await using (var held = new NpgsqlCommand($"LOCK TABLE {Companies.Table("company")} IN ACCESS EXCLUSIVE MODE", other))
        {
            await held.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await OpenAsync(database, application);
    }

    [Fact]
    public async Task Applications_in_one_database_do_not_see_each_other()
    {
        var database = await Postgres.NewDatabaseAsync();
        var one = Companies.With(Companies.Code);
        await AddCompanyAsync(database, one, ("code", "A1"));

        var records = await OpenAsync(database, Companies.With(Companies.Name) with { Name = "other" });

        Assert.Equal(0, (await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Total);
        var before = await OpenAsync(database, one);
        Assert.Equal(1, (await before.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Total);
    }

    [Theory]
    [InlineData("vi", "A Â B DB ĐA Z")]
    [InlineData("zz", "A Â B ĐA DB Z")] // No such language, so the order for all others.
    public async Task A_list_is_in_the_order_of_the_first_language(string language, string expected)
    {
        var records = await OpenAsync(await Postgres.NewDatabaseAsync(), Companies.With(Companies.Name) with { Languages = [language, "en"] });
        foreach (var name in expected.Split(' ').Reverse())
        {
            await records.CreateAsync(_all, "company", Companies.Entered(("name", name)), TestContext.Current.CancellationToken);
        }

        var page = await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken);

        Assert.Equal(expected, string.Join(' ', page.Records.Select(record => record.Values["name"])));
    }

    [Fact]
    public async Task Servers_that_start_at_once_do_not_get_in_the_way_of_each_other()
    {
        var database = await Postgres.NewDatabaseAsync();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => await OpenAsync(database, Companies.With(Companies.Code, Companies.Name))));
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=1;Username=nobody")]
    [InlineData("Host=nowhere.invalid;Username=nobody")]
    [InlineData("this is no way to connect")]
    public async Task A_database_that_cannot_be_opened_is_a_problem(string database)
    {
        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => OpenAsync(database, Companies.With(Companies.Code)));

        Assert.Equal(ProblemCode.Database, Assert.Single(refused.Problems).Code);
    }

    [Fact]
    public async Task A_database_that_refuses_to_make_the_tables_is_a_problem()
    {
        var database = await Postgres.NewDatabaseAsync();
        var user = $"u{Guid.NewGuid():n}";
        await Postgres.RunAsync(database, $"CREATE ROLE {user} LOGIN PASSWORD 'only-for-testing'");
        var asUser = new NpgsqlConnectionStringBuilder(database) { Username = user, Password = "only-for-testing" }.ConnectionString;

        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => OpenAsync(asUser, Companies.With(Companies.Code)));

        Assert.Equal(ProblemCode.Database, Assert.Single(refused.Problems).Code);
    }

    private async Task AddCompanyAsync(string database, Application application, params (string Field, string? Value)[] values)
    {
        var records = await OpenAsync(database, application);
        await records.CreateAsync(_all, "company", Companies.Entered(values), TestContext.Current.CancellationToken);
    }

    private async Task<Records> OpenAsync(string database, Application application)
    {
        var opened = await Database.OpenAsync(database, TestContext.Current.CancellationToken);
        _opened.Add(opened);
        return await opened.FitAsync(application, TestContext.Current.CancellationToken);
    }

    private async Task<IEnumerable<(string File, string Place)>> ProblemsAsync(string database, Application application)
    {
        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => OpenAsync(database, application));
        Assert.All(refused.Problems, problem => Assert.Equal(ProblemCode.Database, problem.Code));
        return refused.Problems.Select(problem => (problem.File, problem.Place));
    }
}
