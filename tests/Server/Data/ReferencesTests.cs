using Npgsql;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>Permits that refer to companies, which are shown by their code and their tax code.</summary>
public sealed class ReferencesTests : IAsyncLifetime
{
    private static readonly Person _all = Companies.Person("reader", "writer");
    private static readonly Field[] _company = [Companies.Code with { MaxLength = 20 }, Companies.TaxCode];

    private string _database = "";
    private Database _opened = null!;
    private Records _records = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _records = await FitAsync(Companies.To("holder", "company"), Companies.To("agent", "company"));
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task A_record_says_what_people_see_of_those_that_it_refers_to()
    {
        var one = await AddCompanyAsync("A1", "77");
        var other = await AddCompanyAsync("B2");
        var made = await AddPermitAsync(("holder", $" {one.ToString().ToUpperInvariant()} "), ("agent", $"{other}"));

        var found = await _records.FindAsync(_all, "permit", made.Id, Cancel);
        Assert.Equal(Companies.Entered(("holder", $"{one}"), ("agent", $"{other}")), found.Values);
        Assert.Equal(new Dictionary<string, string> { ["holder"] = "A1 · 77", ["agent"] = "B2" }, found.References);

        await _records.UpdateAsync(_all, "permit", made, Companies.Record(("holder", $"{other}"), ("agent", "")), Cancel);
        var listed = Assert.Single((await _records.ListAsync(_all, "permit", cancel: Cancel)).Records);
        Assert.Equal(Companies.Entered(("holder", $"{other}"), ("agent", null)), listed.Values);
        Assert.Equal(new Dictionary<string, string> { ["holder"] = "B2" }, listed.References);
    }

    [Theory]
    [InlineData("A1")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task What_is_no_record_cannot_be_referred_to(string value)
    {
        var company = await AddCompanyAsync("A1");
        var made = await AddPermitAsync(("holder", $"{company}"));

        FieldProblem[] expected = [new("holder", FieldProblemCode.NotARecord)];
        Assert.Equal(expected, (await Assert.ThrowsAsync<RefusedRecordException>(() => AddPermitAsync(("holder", value)))).Problems);
        Assert.Equal(expected, (await Assert.ThrowsAsync<RefusedRecordException>(() => _records.UpdateAsync(_all, "permit", made, Companies.Record(("holder", value)), Cancel))).Problems);
        await Assert.ThrowsAsync<PostgresException>(() => Postgres.RunAsync(_database, $"UPDATE {Companies.Table("permit")} SET holder = gen_random_uuid()"));
        // Nor does a record go away that another one refers to.
        await Assert.ThrowsAsync<PostgresException>(() => Postgres.RunAsync(_database, $"DELETE FROM {Companies.Table("company")}"));
    }

    [Fact]
    public async Task A_record_can_be_referred_to_while_it_is_being_changed()
    {
        // Were it not so, two records that refer to each other could not be changed at once: each would wait for the other.
        _records = await _opened.FitAsync(Companies.WithPermits([.. _company, Companies.Name with { Required = false }], ["code"], Companies.To("holder", "company"), Companies.To("agent", "company")), Cancel);
        var company = await _records.CreateAsync(_all, "company", Companies.Record(("code", "A1")), Cancel);

        // The change stops where it writes its history, and so goes on holding the record.
        await using var stop = NpgsqlDataSource.Create(_database);
        await using var holding = await stop.OpenConnectionAsync(Cancel);
        await using var hold = new NpgsqlCommand(
            """
            SELECT pg_advisory_lock(1);
            CREATE FUNCTION slipway.wait() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN PERFORM pg_advisory_xact_lock(1); RETURN NEW; END';
            CREATE TRIGGER wait BEFORE INSERT ON slipway.history FOR EACH ROW WHEN (NEW.entity = 'company') EXECUTE FUNCTION slipway.wait();
            """, holding);
        await hold.ExecuteNonQueryAsync(Cancel);
        var change = _records.UpdateAsync(_all, "company", company, Companies.Record(("name", "New")), Cancel);
        while ((await Postgres.ReadAsync(_database, "SELECT pid::text FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")).Count == 0)
        {
            await Task.Delay(10, Cancel);
        }

        await AddPermitAsync(("holder", $"{company.Id}")).WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock(1)", holding);
        await release.ExecuteNonQueryAsync(Cancel);
        await change;
    }

    [Theory]
    [InlineData(false, "A1 · 1|A1b|B2|-")]
    [InlineData(true, "B2|A1b|A1 · 1|-")]
    public async Task Records_are_sorted_by_what_people_see_of_those_that_they_refer_to(bool descending, string expected)
    {
        await AddPermitAsync();
        await AddPermitAsync(("agent", $"{await AddCompanyAsync("B2")}"));
        await AddPermitAsync(("agent", $"{await AddCompanyAsync("A1", "1")}"));
        await AddPermitAsync(("agent", $"{await AddCompanyAsync("A1b")}"));

        var page = await _records.ListAsync(_all, "permit", new RecordOrder("agent", descending), cancel: Cancel);

        Assert.Equal(expected, string.Join('|', page.Records.Select(record => record.References.GetValueOrDefault("agent", "-"))));
    }

    [Theory]
    [InlineData("", "50% off|C_1|C\\2|CX1|Đường 1 · 0301")]
    [InlineData("đƯỜNG", "Đường 1 · 0301")]
    [InlineData(" 03  đường ", "Đường 1 · 0301")]
    [InlineData("du\u031bo\u031b\u0300ng", "")] // Without the stroke of its first letter.
    [InlineData("đu\u031bo\u031b\u0300ng", "Đường 1 · 0301")] // The same letters, written as more characters.
    [InlineData("đường 0302", "")]
    [InlineData("%", "50% off")]
    [InlineData("C_1", "C_1")]
    [InlineData("c\\2", "C\\2")]
    [InlineData("a\0b", "")]
    public async Task A_search_finds_what_has_all_of_its_words(string search, string expected)
    {
        foreach (var code in (string[])["C_1", "CX1", "C\\2", "50% off"])
        {
            await AddCompanyAsync(code);
        }

        await AddCompanyAsync("Đường 1", "0301");

        Assert.Equal(expected, string.Join('|', (await _records.SearchAsync(_all, "company", search, Cancel)).Select(found => found.Text)));
    }

    [Fact]
    public async Task A_search_gives_the_first_ones_only()
    {
        var last = await AddCompanyAsync("Z");
        await Postgres.RunAsync(_database, $"INSERT INTO {Companies.Table("company")} (_id, _version, code) SELECT gen_random_uuid(), 1, 'C' || lpad(n::text, 3, '0') FROM generate_series(60, 1, -1) n");

        var found = await _records.SearchAsync(_all, "company", "", Cancel);

        Assert.Equal(Enumerable.Range(1, Records.MostFound).Select(number => $"C{number:000}"), found.Select(one => one.Text));
        Assert.Equal(last, Assert.Single(await _records.SearchAsync(_all, "company", "z", Cancel)).Id);
    }

    [Theory]
    [InlineData("writer", "company", Refusal.NotAllowed)]
    [InlineData("stranger", "company", Refusal.NotAllowed)]
    [InlineData("reader", "person", Refusal.NotAllowed)]
    [InlineData("reader", "permit", Refusal.NotFound)] // Nothing refers to permits.
    public async Task Only_who_may_read_records_finds_them(string role, string entity, Refusal refusal) =>
        Assert.Equal(refusal, (await Assert.ThrowsAsync<RefusedRecordException>(() => _records.SearchAsync(Companies.Person(role), entity, "", Cancel))).Refusal);

    [Fact]
    public async Task A_reference_to_another_entity_is_told_while_records_have_the_old_one()
    {
        var company = await AddCompanyAsync("A1");
        await AddPermitAsync(("holder", $"{company}"));
        var changed = Companies.WithPermits(_company, ["code"], Companies.To("holder", "permit"), Companies.To("agent", "permit"));

        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => _opened.FitAsync(changed, Cancel));
        Assert.Equal((ProblemCode.Database, "entities/permit.json", "/fields/0"), refused.Problems.Select(problem => (problem.Code, problem.File, problem.Place)).Single());

        // Nothing was changed by that. Once no record stands in the way, it is done.
        await AddPermitAsync(("holder", $"{company}"));
        await Postgres.RunAsync(_database, $"UPDATE {Companies.Table("permit")} SET holder = NULL");
        await _opened.FitAsync(changed, Cancel);
        await Postgres.RunAsync(_database, $"UPDATE {Companies.Table("permit")} SET holder = _id");
    }

    [Fact]
    public async Task A_new_reference_to_an_entity_without_records_stands_in_nobodys_way()
    {
        await AddCompanyAsync("A1");

        await _opened.FitAsync(Companies.WithPermits([.. _company, Companies.To("permit", "permit")], ["code"], Companies.To("holder", "company")), Cancel);
    }

    [Fact]
    public async Task The_longest_names_that_there_can_be_make_a_rule_that_is_known_again()
    {
        // Were it not, the second start would refuse to add it twice.
        var longest = Companies.To(new string('a', 40), "company");
        var application = Companies.WithPermits(_company, ["code"], longest, Companies.To("holder", "company"), Companies.To("agent", "company"));

        await _opened.FitAsync(application, Cancel);
        await _opened.FitAsync(application, Cancel);

        Assert.Equal(["3"], await Postgres.ReadAsync(_database, "SELECT count(*)::text FROM pg_constraint WHERE contype = 'f' AND connamespace = '\"app-companies\"'::regnamespace"));
    }

    private Task<Records> FitAsync(params Field[] permit) => _opened.FitAsync(Companies.WithPermits(_company, ["code", "taxCode"], permit), Cancel);

    private async Task<Guid> AddCompanyAsync(string code, string? taxCode = null) =>
        (await _records.CreateAsync(_all, "company", Companies.Record(("code", code), ("taxCode", taxCode)), Cancel)).Id;

    private Task<RecordVersion> AddPermitAsync(params (string Field, string? Value)[] values) => _records.CreateAsync(_all, "permit", Companies.Record(values), Cancel);
}
