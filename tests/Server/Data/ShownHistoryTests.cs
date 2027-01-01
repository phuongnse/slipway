using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>The history of a permit as Slipway tells it: with days, the company that holds it, and rows with a company and days.</summary>
public sealed class ShownHistoryTests : IAsyncLifetime
{
    private static readonly Person _all = Companies.Person("reader", "writer");
    private static readonly Field _holder = Companies.To("holder", "company");
    private static readonly RowKind _lines = Companies.Rows("lines", Companies.To("company", "company") with { Required = true }, Companies.Days);

    private string _database = "";
    private Database _opened = null!;
    private Records _records = null!;
    private Guid _a;
    private Guid _b;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _records = await _opened.FitAsync(With([Companies.Days, _holder], _lines), Cancel);
        _a = (await _records.CreateAsync(_all, "company", Companies.Record(("code", "A")), Cancel)).Id;
        _b = (await _records.CreateAsync(_all, "company", Companies.Record(("code", "B")), Cancel)).Id;
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task It_tells_what_each_change_did_to_the_fields_and_rows_the_newest_first()
    {
        var made = await AddAsync([("days", "7"), ("holder", $"{_a}")], New(_a, "1"), New(_b, "2"), New(_b, null));
        var rows = (await _records.FindAsync(_all, "permit", made.Id, Cancel)).Rows["lines"];
        await ChangeAsync(made, [("days", ""), ("holder", $"{_b}")], New(_a, "10") with { Id = rows[0].Id }, New(_b, null) with { Id = rows[2].Id }, New(_a, "4"));

        Assert.Equal(
            [
                "2 Somebody: days 7>- holder A>B; lines Changed days 1>10 (company A), Added company ->A days ->4, Removed company B>- days 2>-",
                "1 Somebody added: days ->7 holder ->A; lines Added company ->A days ->1, Added company ->B days ->2, Added company ->B",
            ],
            await SaidAsync(made.Id));
        Assert.All((await _records.HistoryAsync(_all, "permit", made.Id, cancel: Cancel)).Entries, entry => Assert.InRange(entry.At, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public async Task People_and_other_records_are_called_as_they_are_now()
    {
        var made = await AddAsync([("holder", $"{_a}")], New(_b, "1"));

        await Postgres.RunAsync(_database, $"UPDATE slipway.person SET name = 'Somebody else'; UPDATE {Companies.Table("company")} SET code = code || '2'");

        Assert.Equal(["1 Somebody else added: holder ->A2; lines Added company ->B2 days ->1"], await SaidAsync(made.Id));
    }

    [Fact]
    public async Task An_entry_that_does_not_say_what_stayed_in_a_row_is_told_without_it()
    {
        var made = await AddAsync([], New(_a, "1"));
        var row = Assert.Single((await _records.FindAsync(_all, "permit", made.Id, Cancel)).Rows["lines"]);
        await ChangeAsync(made, [], New(_a, "2") with { Id = row.Id });

        // As they were written before.
        await Postgres.RunAsync(_database, "UPDATE slipway.history SET changes = changes #- '{lines,0,unchanged}'");

        Assert.Equal("2 Somebody: lines Changed days 1>2", (await SaidAsync(made.Id))[0]);
    }

    [Fact]
    public async Task It_comes_in_pages()
    {
        var made = await AddAsync([], New(_a, "1"));
        foreach (var day in Enumerable.Range(1, Records.HistoryPageSize + 1))
        {
            made = await _records.UpdateAsync(_all, "permit", made, Companies.Record(("days", $"{day}")), Cancel);
        }

        var pages = new List<HistoryPage>();
        foreach (var page in (int[])[0, 1, 2])
        {
            pages.Add(await _records.HistoryAsync(_all, "permit", made.Id, page, Cancel));
        }

        Assert.All(pages, page => Assert.Equal(Records.HistoryPageSize + 2, page.Total));
        Assert.Equal(Enumerable.Range(3, Records.HistoryPageSize).Select(version => (long)version).Reverse(), pages[0].Entries.Select(entry => entry.Version));
        Assert.Equal([(2, false), (1, true)], pages[1].Entries.Select(entry => (entry.Version, entry.Added)));
        Assert.Empty(pages[2].Entries);
    }

    [Fact]
    public async Task What_the_application_no_longer_has_is_left_out()
    {
        var made = await AddAsync([("days", "7"), ("holder", $"{_a}")], New(_a, "1"));
        await Postgres.RunAsync(_database, $"ALTER TABLE {Companies.Table("permit")} DROP COLUMN days, DROP COLUMN holder; ALTER TABLE {Companies.Table("permit.lines")} DROP COLUMN days");

        // Now "holder" is a number, which the id that was there is not, and the rows have no days any more.
        _records = await _opened.FitAsync(With([Companies.Days with { Name = "holder" }], _lines with { Fields = [_lines.Fields[0]] }), Cancel);
        Assert.Equal(["1 Somebody added: lines Added company ->A"], await SaidAsync(made.Id));

        // And now rows have the name of a field, and a field that of rows.
        await Postgres.RunAsync(_database, $"ALTER TABLE {Companies.Table("permit")} DROP COLUMN holder; DROP TABLE {Companies.Table("permit.lines")}");
        _records = await _opened.FitAsync(With([Companies.Days with { Name = "lines" }], _lines with { Name = "days", Required = false }), Cancel);
        Assert.Equal(["1 Somebody added:"], await SaidAsync(made.Id));
    }

    [Fact]
    public async Task What_referred_to_another_kind_of_record_is_left_out()
    {
        var made = await AddAsync([("days", "7"), ("holder", $"{_a}")], New(_a, "1"));
        await _records.UpdateAsync(_all, "permit", made, Companies.Record(("holder", "")), Cancel);

        // Now "holder" is another permit, which the company that was there is not.
        var application = With([Companies.Days, Companies.To("holder", "permit")], _lines);
        _records = await _opened.FitAsync(application with
        {
            Entities = application.Entities.ToDictionary(entity => entity.Key, entity => entity.Key == "permit" ? entity.Value with { ShownBy = ["days"] } : entity.Value),
        }, Cancel);

        Assert.Equal(["2 Somebody:", "1 Somebody added: days ->7; lines Added company ->A days ->1"], await SaidAsync(made.Id));
    }

    [Fact]
    public async Task Only_whoever_may_read_a_record_learns_what_happened_to_it()
    {
        var made = await AddAsync([], New(_a, "1"));

        Assert.Equal(1, (await _records.HistoryAsync(Companies.Person("reader"), "permit", made.Id, cancel: Cancel)).Total);
        Assert.Equal(Refusal.NotAllowed, await RefusalAsync(Companies.Person("writer"), "permit", made.Id));
        // Not under the name of another entity either, which somebody may be allowed to read.
        Assert.Equal(Refusal.NotFound, await RefusalAsync(_all, "company", made.Id));
        Assert.Equal(Refusal.NotFound, await RefusalAsync(_all, "permit", Guid.NewGuid()));
    }

    [Fact]
    public async Task A_record_that_is_older_than_the_history_has_an_empty_one()
    {
        var older = Guid.NewGuid();
        await Postgres.RunAsync(_database, $"INSERT INTO {Companies.Table("permit")} (_id, _version) VALUES ('{older}', 4)");

        var history = await _records.HistoryAsync(_all, "permit", older, cancel: Cancel);

        Assert.Equal((0, 0), (history.Entries.Count, history.Total));
    }

    private static Application With(Field[] fields, RowKind rows)
    {
        var application = Companies.WithPermits([Companies.Code], ["code"], fields);
        return application with
        {
            Entities = application.Entities.ToDictionary(entity => entity.Key, entity => entity.Key == "permit" ? entity.Value with { Rows = [rows] } : entity.Value),
        };
    }

    /// <summary>The first page, each entry as one text, with "-" for no value.</summary>
    private async Task<IReadOnlyList<string>> SaidAsync(Guid permit)
    {
        var page = await _records.HistoryAsync(_all, "permit", permit, cancel: Cancel);
        return
        [
            .. page.Entries.Select(entry =>
            {
                string[] parts = [.. entry.Fields.Count > 0 ? [Changes(entry.Fields)] : Array.Empty<string>(), .. entry.Rows.Select(kind => $"{kind.Key} {string.Join(", ", kind.Value.Select(Row))}")];
                return $"{entry.Version} {entry.Person}{(entry.Added ? " added" : "")}: {string.Join("; ", parts)}".Trim();
            }),
        ];

        string Changes(IReadOnlyDictionary<string, Change> changes) => string.Join(' ', changes.Select(change => $"{change.Key} {Text(change.Value.Old)}>{Text(change.Value.New)}"));
        string Row(RowChange row) => $"{row.Was} {Changes(row.Changes)}{(row.Unchanged is { Count: > 0 } same ? $" ({string.Join(' ', same.Select(value => $"{value.Key} {Text(value.Value)}"))})" : "")}";
        string Text(string? value) => value is null ? "-" : page.References.GetValueOrDefault(value, value);
    }

    private static EnteredRow New(Guid company, string? days) => new(Companies.Entered(("company", $"{company}"), ("days", days)));

    private static EnteredRecord Entered((string, string?)[] values, EnteredRow[] lines) =>
        new(Companies.Entered(values), new Dictionary<string, IReadOnlyList<EnteredRow>> { ["lines"] = lines });

    private Task<RecordVersion> AddAsync((string, string?)[] values, params EnteredRow[] lines) => _records.CreateAsync(_all, "permit", Entered(values, lines), Cancel);

    private Task<RecordVersion> ChangeAsync(RecordVersion seen, (string, string?)[] values, params EnteredRow[] lines) =>
        _records.UpdateAsync(_all, "permit", seen, Entered(values, lines), Cancel);

    private async Task<Refusal> RefusalAsync(Person person, string entity, Guid record) =>
        (await Assert.ThrowsAsync<RefusedRecordException>(() => _records.HistoryAsync(person, entity, record, cancel: Cancel))).Refusal;
}
