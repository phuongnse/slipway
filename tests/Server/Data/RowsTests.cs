using Npgsql;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>Permits that have rows, each with a company, which stands in one of them only, and days.</summary>
public sealed class RowsTests : IAsyncLifetime
{
    private static readonly Person _all = Companies.Person("reader", "writer");
    private static readonly RowKind _lines = Companies.Rows("lines", Companies.To("company", "company") with { Required = true, Unique = true }, Companies.Days with { Required = true });

    private string _database = "";
    private Database _opened = null!;
    private Records _records = null!;
    private Guid _a;
    private Guid _b;
    private Guid _c;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _records = await _opened.FitAsync(With(_lines), Cancel);
        _a = await AddCompanyAsync("A");
        _b = await AddCompanyAsync("B");
        _c = await AddCompanyAsync("C");
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task A_record_is_added_and_found_with_its_rows_in_their_order()
    {
        var made = await AddAsync(New(_b, "2"), New(_a, "1"));

        var found = await FindAsync(made);
        Assert.Equal((made, "P1"), (found.Version, found.Title));
        Assert.Equal(["B 2", "A 1"], Said(found));
        Assert.Equal(new Dictionary<string, string> { ["company"] = "B" }, found.Rows["lines"][0].References);
        Assert.Equal(Companies.Entered(("company", $"{_b}"), ("days", "2")), found.Rows["lines"][0].Values);
    }

    [Fact]
    public async Task Rows_are_kept_changed_removed_and_added_in_one_change()
    {
        var made = await AddAsync(New(_a, "1"), New(_b, "2"));
        var rows = (await FindAsync(made)).Rows["lines"];

        // In another order than they have, which moves none.
        made = await ChangeAsync(made, New(_c, "3"), Of(rows[1], _b, "20"));
        Assert.Equal(2, made.Version);
        var after = await FindAsync(made);
        Assert.Equal(["B 20", "C 3"], Said(after));
        Assert.Equal(rows[1].Id, after.Rows["lines"][0].Id);

        await ChangeAsync(made, New(_a, "4"), Of(after.Rows["lines"][1], _c, "3"), Of(after.Rows["lines"][0], _b, "20"));
        Assert.Equal(["B 20", "C 3", "A 4"], Said(await FindAsync(made)));
    }

    [Fact]
    public async Task Two_rows_can_swap_what_each_has_only_once()
    {
        var made = await AddAsync(New(_a, "1"), New(_b, "2"));
        var rows = (await FindAsync(made)).Rows["lines"];

        await ChangeAsync(made, Of(rows[0], _b, "1"), Of(rows[1], _a, "2"));

        Assert.Equal(["B 1", "A 2"], Said(await FindAsync(made)));
    }

    [Fact]
    public async Task Rows_that_are_not_named_stay_as_they_are()
    {
        var made = await AddAsync(New(_a, "1"));

        made = await _records.UpdateAsync(_all, "permit", made, Companies.Record(("code", "P2")), Cancel);

        var found = await FindAsync(made);
        Assert.Equal("P2", found.Title);
        Assert.Equal(["A 1"], Said(found));
    }

    [Fact]
    public async Task What_is_wrong_in_a_row_is_told_with_the_row_and_nothing_is_written()
    {
        var made = await AddAsync(New(_a, "1"));
        EnteredRow[] wrong = [New(_a, "1"), New(_a, "0"), New(Guid.Empty, ""), new(Companies.Entered(("company", $"{_b}"), ("days", "2"), ("colour", "red")))];
        FieldProblem[] expected =
        [
            new("code", FieldProblemCode.TooLong),
            new("days", FieldProblemCode.OutOfRange, new("lines", 1)),
            new("company", FieldProblemCode.Repeated, new("lines", 1)),
            new("days", FieldProblemCode.Missing, new("lines", 2)),
            new("colour", FieldProblemCode.Unknown, new("lines", 3)),
            new("company", FieldProblemCode.NotARecord, new("lines", 2)),
        ];

        Assert.Equal(expected, await ProblemsAsync(() => _records.CreateAsync(_all, "permit", Entered("Too long", wrong), Cancel)));
        Assert.Equal(expected, await ProblemsAsync(() => _records.UpdateAsync(_all, "permit", made, Entered("Too long", wrong), Cancel)));

        Assert.Equal(["A 1"], Said(await FindAsync(made)));
        Assert.Equal(1, (await _records.ListAsync(_all, "permit", cancel: Cancel)).Total);
    }

    [Fact]
    public async Task A_record_that_needs_a_row_is_refused_without_one()
    {
        var made = await AddAsync(New(_a, "1"));
        FieldProblem[] expected = [new("lines", FieldProblemCode.Missing)];

        Assert.Equal(expected, await ProblemsAsync(() => AddAsync()));
        Assert.Equal(expected, await ProblemsAsync(() => _records.CreateAsync(_all, "permit", Companies.Record(("code", "P2")), Cancel)));
        Assert.Equal(expected, await ProblemsAsync(() => ChangeAsync(made)));
    }

    [Fact]
    public async Task A_record_that_needs_no_row_can_lose_its_last_one()
    {
        _records = await _opened.FitAsync(With(_lines with { Required = false }), Cancel);
        var made = await AddAsync(New(_a, "1"));

        await ChangeAsync(made);

        Assert.Empty((await FindAsync(made)).Rows["lines"]);
    }

    [Fact]
    public async Task There_can_be_so_many_rows_and_no_more()
    {
        _records = await _opened.FitAsync(With(Companies.Rows("lines", Companies.To("company", "company"), Companies.Days)), Cancel);
        var rows = Enumerable.Range(1, Records.MostRows).Select(day => new EnteredRow(Companies.Entered(("days", $"{day}")))).ToArray();

        var made = await AddAsync(rows);
        Assert.Equal(Enumerable.Range(1, Records.MostRows).Select(day => $"{day}"), (await FindAsync(made)).Rows["lines"].Select(row => row.Values["days"]));

        Assert.Equal([new("lines", FieldProblemCode.TooMany)], await ProblemsAsync(() => AddAsync([.. rows, rows[0]])));
    }

    [Fact]
    public async Task A_row_that_the_record_does_not_have_is_refused()
    {
        var other = Assert.Single((await FindAsync(await AddAsync(New(_a, "1")))).Rows["lines"]);
        var made = await AddAsync(New(_a, "1"));
        var own = Assert.Single((await FindAsync(made)).Rows["lines"]);

        Assert.Equal([new("id", FieldProblemCode.Unknown, new("lines", 1))], await ProblemsAsync(() => ChangeAsync(made, New(_c, "3"), Of(other, _b, "2"))));
        Assert.Equal([new("id", FieldProblemCode.Unknown, new("lines", 1))], await ProblemsAsync(() => ChangeAsync(made, Of(own, _a, "1"), Of(own, _b, "2"))));
        Assert.Equal([new("id", FieldProblemCode.Unknown, new("lines", 0))], await ProblemsAsync(() => AddAsync(Of(own, _a, "1"))));
        Assert.Equal([new("colours", FieldProblemCode.Unknown)], await ProblemsAsync(() => _records.UpdateAsync(
            _all, "permit", made, new EnteredRecord(Companies.Entered(), new Dictionary<string, IReadOnlyList<EnteredRow>> { ["colours"] = [] }), Cancel)));

        Assert.Equal(["2"], await Postgres.ReadAsync(_database, $"SELECT count(*)::text FROM {Companies.Table("permit.lines")} WHERE days = 1"));
    }

    [Fact]
    public async Task Of_two_people_who_change_two_rows_the_second_is_refused()
    {
        var made = await AddAsync(New(_a, "1"), New(_b, "2"));
        var rows = (await FindAsync(made)).Rows["lines"];
        await ChangeAsync(made, Of(rows[0], _a, "10"), Of(rows[1], _b, "2"));

        var refused = await Assert.ThrowsAsync<RefusedRecordException>(() => ChangeAsync(made, Of(rows[0], _a, "1"), Of(rows[1], _b, "20")));

        Assert.Equal(Refusal.Changed, refused.Refusal);
        Assert.Equal(["A 10", "B 2"], Said(await FindAsync(made)));
    }

    [Fact]
    public async Task Each_change_of_a_row_is_remembered_and_what_changes_none_is_no_change()
    {
        var made = await AddAsync(New(_a, "1"), New(_b, "2"));
        var rows = (await FindAsync(made)).Rows["lines"];
        Assert.Equal(made, await ChangeAsync(made, Of(rows[1], _b, "+2"), Of(rows[0], _a, " 1 ")));

        made = await ChangeAsync(made, New(_c, "3"), Of(rows[1], _b, "20"));

        var added = (await FindAsync(made)).Rows["lines"][1];
        Assert.Equal(
            [
                $$$$"""{"code": {"new": "P1", "old": null}, "lines": [{"row": "{{{{rows[0].Id}}}}", "was": "added", "changes": {"days": {"new": "1", "old": null}, "company": {"new": "{{{{_a}}}}", "old": null}}}, {"row": "{{{{rows[1].Id}}}}", "was": "added", "changes": {"days": {"new": "2", "old": null}, "company": {"new": "{{{{_b}}}}", "old": null}}}]}""",
                $$$$"""{"lines": [{"row": "{{{{added.Id}}}}", "was": "added", "changes": {"days": {"new": "3", "old": null}, "company": {"new": "{{{{_c}}}}", "old": null}}}, {"row": "{{{{rows[1].Id}}}}", "was": "changed", "changes": {"days": {"new": "20", "old": "2"}}, "unchanged": {"company": "{{{{_b}}}}"}}, {"row": "{{{{rows[0].Id}}}}", "was": "removed", "changes": {"days": {"new": null, "old": "1"}, "company": {"new": null, "old": "{{{{_a}}}}"}}}]}""",
            ],
            await Postgres.ReadAsync(_database, "SELECT changes::text FROM slipway.history WHERE entity = 'permit' ORDER BY version"));
    }

    [Fact]
    public async Task The_database_too_holds_the_rules_of_rows()
    {
        var made = await AddAsync(New(_a, "1"), New(_b, "2"));

        foreach (var broken in (string[])["company = (SELECT _id FROM \"app-companies\".company WHERE code = 'A')", "days = 0", "company = gen_random_uuid()", "_record = gen_random_uuid()"])
        {
            await Assert.ThrowsAsync<PostgresException>(() => Postgres.RunAsync(_database, $"UPDATE {Companies.Table("permit.lines")} SET {broken}"));
        }

        // Another record can have the same.
        await AddAsync(New(_a, "1"));
        Assert.Equal(["A 1", "B 2"], Said(await FindAsync(made)));
    }

    [Fact]
    public async Task What_the_application_no_longer_has_of_rows_is_told_and_stays()
    {
        await AddAsync(New(_a, "5"));

        Assert.Equal(["/rows"], await RefusedPlacesAsync());
        Assert.Equal(["/rows/0/fields"], await RefusedPlacesAsync(Companies.Rows("lines", _lines.Fields[0])));
        Assert.Equal(["/rows/0/fields/1/type"], await RefusedPlacesAsync(Companies.Rows("lines", _lines.Fields[0], Companies.Name with { Name = "days" })));
        Assert.Equal(["/rows/1/fields/1"], await RefusedPlacesAsync(Companies.Rows("notes", Companies.Name), Companies.Rows("lines", _lines.Fields[0], Companies.Days with { Max = 4 })));
        Assert.Equal(["", ""], (await Assert.ThrowsAsync<RefusedApplicationException>(() => _opened.FitAsync(Companies.With(Companies.Code), Cancel))).Problems.Select(problem => problem.Place));

        // Nothing was changed by any of that.
        _records = await _opened.FitAsync(With(_lines), Cancel);
        Assert.Equal(["A 5"], Said(await FindAsync(Assert.Single((await _records.ListAsync(_all, "permit", cancel: Cancel)).Records).Version)));
    }

    [Fact]
    public async Task Rows_come_to_records_that_are_there_and_their_rules_can_go()
    {
        var older = await AddAsync(New(_a, "1"));

        _records = await _opened.FitAsync(With(_lines with { Fields = [_lines.Fields[0] with { Unique = false }, _lines.Fields[1]] }, Companies.Rows("notes", Companies.Name)), Cancel);

        Assert.Empty((await FindAsync(older)).Rows["notes"]);
        await ChangeAsync(older, New(_a, "1"), New(_a, "2"));
        Assert.Equal(["/rows/0/fields/0"], await RefusedPlacesAsync(_lines, Companies.Rows("notes", Companies.Name)));
    }

    [Fact]
    public async Task The_longest_names_that_there_can_be_make_a_table_that_is_known_again()
    {
        var application = With(_lines);
        var longest = new string('a', 40);
        application = application with
        {
            Entities = application.Entities.Append(new(longest, application.Entities["permit"] with { Rows = [Companies.Rows(new string('b', 20), _lines.Fields[0] with { Name = longest })] })).ToDictionary(),
        };

        await _opened.FitAsync(application, Cancel);
        await _opened.FitAsync(application, Cancel);

        Assert.Equal(["2"], await Postgres.ReadAsync(_database, $"SELECT count(*)::text FROM pg_constraint WHERE contype = 'f' AND conrelid = '{Companies.Table($"{longest}.{new string('b', 20)}")}'::regclass"));
    }

    private static Application With(params RowKind[] rows)
    {
        var application = Companies.WithPermits([Companies.Code], ["code"], Companies.Code with { Unique = false });
        return application with
        {
            Entities = application.Entities.ToDictionary(entity => entity.Key, entity => entity.Key == "permit" ? entity.Value with { ShownBy = ["code"], Rows = rows } : entity.Value),
        };
    }

    private static EnteredRow New(Guid company, string days) => new(Companies.Entered(("company", $"{company}"), ("days", days)));

    private static EnteredRow Of(Row row, Guid company, string days) => New(company, days) with { Id = row.Id };

    private static EnteredRecord Entered(string code, params EnteredRow[] lines) =>
        new(Companies.Entered(("code", code)), new Dictionary<string, IReadOnlyList<EnteredRow>> { ["lines"] = lines });

    /// <summary>The rows as "company days".</summary>
    private static IEnumerable<string> Said(FullRecord record) => record.Rows["lines"].Select(row => $"{row.References["company"]} {row.Values["days"]}");

    private static async Task<IReadOnlyList<FieldProblem>> ProblemsAsync(Func<Task> act)
    {
        var refused = await Assert.ThrowsAsync<RefusedRecordException>(act);
        Assert.Equal(Refusal.Values, refused.Refusal);
        return refused.Problems;
    }

    private async Task<IEnumerable<string>> RefusedPlacesAsync(params RowKind[] rows)
    {
        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => _opened.FitAsync(With(rows), Cancel));
        Assert.All(refused.Problems, problem => Assert.Equal((ProblemCode.Database, "entities/permit.json"), (problem.Code, problem.File)));
        return refused.Problems.Select(problem => problem.Place);
    }

    private Task<RecordVersion> AddAsync(params EnteredRow[] lines) => _records.CreateAsync(_all, "permit", Entered("P1", lines), Cancel);

    private Task<RecordVersion> ChangeAsync(RecordVersion seen, params EnteredRow[] lines) => _records.UpdateAsync(_all, "permit", seen, Entered("P1", lines), Cancel);

    private Task<FullRecord> FindAsync(RecordVersion record) => _records.FindAsync(_all, "permit", record.Id, Cancel);

    private async Task<Guid> AddCompanyAsync(string code) => (await _records.CreateAsync(_all, "company", Companies.Record(("code", code)), Cancel)).Id;
}
