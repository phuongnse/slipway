using System.Collections.Concurrent;
using System.Security.Cryptography;
using Npgsql;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

public sealed class TablesTests : IAsyncDisposable
{
    private static readonly Person _all = Companies.Person("reader", "writer");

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
    public async Task What_the_application_no_longer_has_is_told_and_stays_when_something_is_in_it()
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Code, Companies.TaxCode), ("code", "A1"), ("taxCode", "7"));
        await Postgres.RunAsync(database, $"CREATE TABLE {Companies.Table("product")} (_id uuid PRIMARY KEY, _version bigint NOT NULL); INSERT INTO {Companies.Table("product")} VALUES (gen_random_uuid(), 1)");

        Assert.Equal(
            [("entities/company.json", "/fields"), ("entities/product.json", "")],
            await ProblemsAsync(database, Companies.With(Companies.Code)));

        await Postgres.RunAsync(database, $"DROP TABLE {Companies.Table("product")}");
        var records = await OpenAsync(database, Companies.With(Companies.Code, Companies.TaxCode));
        Assert.Equal("7", Assert.Single((await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Records).Values["taxCode"]);
    }

    [Fact]
    public async Task What_the_application_no_longer_has_goes_when_nothing_is_in_it()
    {
        // Each way in which something can hold on to what goes: a rule, an index, a reference to it and one back.
        var database = await Postgres.NewDatabaseAsync();
        var full = Companies.WithPermits(
            [Companies.Code, Companies.TaxCode, Companies.Days, Companies.To("permit", "permit")], ["code"], Companies.Code, Companies.To("holder", "company"));
        await AddCompanyAsync(database, full, ("code", "A1"));

        var records = await OpenAsync(database, Companies.With(Companies.Code));

        Assert.Equal("A1", Assert.Single((await records.ListAsync(_all, "company", cancel: TestContext.Current.CancellationToken)).Records).Values["code"]);
        Assert.Equal(
            ["company _id", "company _version", "company code"],
            await Postgres.ReadAsync(database, "SELECT table_name || ' ' || column_name FROM information_schema.columns WHERE table_schema = 'app-companies' ORDER BY 1"));

        // And it can come back.
        await AddCompanyAsync(database, full, ("code", "B2"), ("taxCode", "7"));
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
    public async Task A_field_that_gets_another_type_than_its_records_have_is_told_and_nothing_is_changed()
    {
        var database = await Postgres.NewDatabaseAsync();
        var before = Companies.With(Companies.Code, Companies.Days);
        await AddCompanyAsync(database, before, ("code", "1"), ("days", "7"));

        Assert.Equal(
            [("entities/company.json", "/fields/0/type"), ("entities/company.json", "/fields/1/type")],
            await ProblemsAsync(database, Companies.With(Companies.Days with { Name = "code", Required = true }, Companies.Code with { Name = "days" })));

        await AddCompanyAsync(database, before, ("code", "2"), ("days", "8"));
    }

    [Fact]
    public async Task Limits_and_choices_that_records_break_are_told()
    {
        var database = await Postgres.NewDatabaseAsync();
        var before = Companies.With(Companies.Days, Companies.Direction);
        await AddCompanyAsync(database, before, ("days", "7"), ("direction", "import"));
        await AddCompanyAsync(database, before, ("days", "90"), ("direction", "export"));
        await AddCompanyAsync(database, before, ("days", null), ("direction", null));

        Assert.Equal(
            [("entities/company.json", "/fields/0"), ("entities/company.json", "/fields/0"), ("entities/company.json", "/fields/1")],
            await ProblemsAsync(database, Companies.With(Companies.Days with { Min = 8, Max = 89 }, Companies.Direction with { Choices = [Companies.Direction.Choices[0]] })));

        // What no record breaks can change.
        await AddCompanyAsync(database, Companies.With(
            Companies.Days with { Min = -7, Max = 90 },
            Companies.Direction with { Choices = [.. Companies.Direction.Choices, Companies.Direction.Choices[0] with { Name = "transit" }] }), ("days", "-7"), ("direction", "transit"));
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
    public async Task A_text_with_several_lines_stands_in_the_way_of_having_one()
    {
        var database = await Postgres.NewDatabaseAsync();
        var story = Companies.Name with { Multiline = true };
        await AddCompanyAsync(database, Companies.With(story), ("name", "a\nb"));

        Assert.Equal([("entities/company.json", "/fields/0")], await ProblemsAsync(database, Companies.With(Companies.Name)));

        await AddCompanyAsync(database, Companies.With(story), ("name", "c\nd"));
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

    [Theory]
    [InlineData("0, NULL")]
    [InlineData("3651, NULL")]
    [InlineData("NULL, 'transit'")]
    public async Task The_database_itself_lets_no_other_number_or_choice_in(string values)
    {
        var database = await Postgres.NewDatabaseAsync();
        await AddCompanyAsync(database, Companies.With(Companies.Days, Companies.Direction), ("days", "1"));

        await Assert.ThrowsAsync<PostgresException>(() => Postgres.RunAsync(database, $"INSERT INTO {Companies.Table("company")} VALUES (gen_random_uuid(), 1, {values})"));
    }

    [Fact]
    public async Task A_start_that_changes_nothing_does_not_touch_the_records()
    {
        var database = await Postgres.NewDatabaseAsync();
        // The last has the longest names for its rules that there can be.
        var longest = Companies.Days with { Name = new string('a', 40), Min = -9007199254740991, Max = 9007199254740991 };
        string[] sortedBy = ["code", "name", "taxCode", longest.Name];
        await OpenAsync(database, Companies.SortedBy(Companies.With(Companies.Code, Companies.Name, Companies.TaxCode, Companies.Direction, longest), sortedBy));
        await using var source = NpgsqlDataSource.Create(database);
        await using var other = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var transaction = await other.BeginTransactionAsync(TestContext.Current.CancellationToken);

        // Whoever looked at a record now would wait for good.
        await using (var held = new NpgsqlCommand($"LOCK TABLE {Companies.Table("company")} IN ACCESS EXCLUSIVE MODE", other))
        {
            await held.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        // Another order of the choices is nothing that the records have to know.
        await OpenAsync(database, Companies.SortedBy(Companies.With(
            Companies.Code, Companies.Name, Companies.TaxCode, Companies.Direction with { Choices = [.. Companies.Direction.Choices.Reverse()] }, longest), sortedBy));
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
            await records.CreateAsync(_all, "company", Companies.Record(("name", name)), TestContext.Current.CancellationToken);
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
        await records.CreateAsync(_all, "company", Companies.Record(values), TestContext.Current.CancellationToken);
    }

    private async Task<Records> OpenAsync(string database, Application application)
    {
        var opened = await Database.OpenAsync(database, TestContext.Current.CancellationToken);
        _opened.Add(opened);
        await Companies.MeetAsync(database);
        return await opened.FitAsync(application, TestContext.Current.CancellationToken);
    }

    private async Task<IEnumerable<(string File, string Place)>> ProblemsAsync(string database, Application application)
    {
        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => OpenAsync(database, application));
        Assert.All(refused.Problems, problem => Assert.Equal(ProblemCode.Database, problem.Code));
        return refused.Problems.Select(problem => (problem.File, problem.Place));
    }
}
