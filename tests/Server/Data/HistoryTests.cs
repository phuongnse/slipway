using Npgsql;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>What is remembered of a change. Nothing shows it yet, so the tests ask the database.</summary>
public sealed class HistoryTests : IAsyncLifetime
{
    private static readonly Person _writer = Companies.Person("writer");
    private static readonly Person _stranger = _writer with { Id = Guid.NewGuid() };

    private string _database = "";
    private Database _opened = null!;
    private Records _records = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _records = await _opened.FitAsync(Companies.With(Companies.Code, Companies.Name, Companies.Direction, Companies.Days), Cancel);
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task Each_change_says_who_made_it_when_and_what_was_before_and_after()
    {
        var made = await CreateAsync(("code", "A1"), ("name", "First"), ("days", "7"));
        made = await UpdateAsync(made, ("name", "Second"), ("days", "007"), ("direction", "import"));
        await UpdateAsync(made, ("days", ""));

        Assert.Equal(
            [
                """1 {"code": {"new": "A1", "old": null}, "days": {"new": "7", "old": null}, "name": {"new": "First", "old": null}}""",
                """2 {"name": {"new": "Second", "old": "First"}, "direction": {"new": "import", "old": null}}""",
                """3 {"days": {"new": null, "old": "7"}}""",
            ],
            await EntriesAsync());
        Assert.Equal(
            [$"{made.Id} companies company {_writer.Id} true"],
            await Postgres.ReadAsync(_database, "SELECT DISTINCT concat_ws(' ', record, application, entity, person, CASE WHEN at BETWEEN now() - interval '1 minute' AND now() THEN 'true' END) FROM slipway.history"));
    }

    [Fact]
    public async Task What_changes_nothing_is_no_change()
    {
        var made = await CreateAsync(("code", "A1"), ("name", "First"), ("days", "7"));

        Assert.Equal(made, await UpdateAsync(made, ("name", " First "), ("days", "+7"), ("direction", "")));
        Assert.Equal(made, await UpdateAsync(made));

        Assert.Equal(made, (await _records.FindAsync(Companies.Person("reader"), "company", made.Id, Cancel)).Version);
        Assert.Single(await EntriesAsync());
    }

    [Fact]
    public async Task What_is_refused_is_not_remembered()
    {
        var made = await CreateAsync(("code", "A1"), ("name", "First"));

        await Assert.ThrowsAsync<RefusedRecordException>(() => CreateAsync(("code", "A1"), ("name", "Second")));
        await Assert.ThrowsAsync<RefusedRecordException>(() => UpdateAsync(made, ("name", "")));
        await Assert.ThrowsAsync<RefusedRecordException>(() => UpdateAsync(made with { Version = 2 }, ("name", "Second")));

        Assert.Single(await EntriesAsync());
    }

    [Fact]
    public async Task A_record_is_not_written_when_its_history_cannot_be()
    {
        var made = await CreateAsync(("code", "A1"), ("name", "First"));

        // The database knows nobody with this id, and refuses an entry that names them.
        await Assert.ThrowsAsync<PostgresException>(() => _records.CreateAsync(_stranger, "company", Companies.Entered(("code", "B2"), ("name", "Second")), Cancel));
        await Assert.ThrowsAsync<PostgresException>(() => _records.UpdateAsync(_stranger, "company", made, Companies.Entered(("name", "Second")), Cancel));

        var record = Assert.Single((await _records.ListAsync(Companies.Person("reader"), "company", cancel: Cancel)).Records);
        Assert.Equal((made, "First"), (record.Version, record.Values["name"]));
    }

    [Fact]
    public async Task Of_many_changes_at_once_only_the_one_that_was_made_is_remembered()
    {
        var made = await CreateAsync(("code", "A1"), ("name", "First"));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async index =>
        {
            try
            {
                await UpdateAsync(made, ("name", $"Name {index}"));
            }
            catch (RefusedRecordException)
            {
                // Somebody else was first.
            }
        }));

        var name = (await _records.FindAsync(Companies.Person("reader"), "company", made.Id, Cancel)).Values["name"];
        Assert.Equal([$$$"""2 {"name": {"new": "{{{name}}}", "old": "First"}}"""], (await EntriesAsync()).Skip(1));
    }

    [Fact]
    public async Task The_history_of_a_record_that_is_older_begins_with_its_next_change()
    {
        var older = new RecordVersion(Guid.NewGuid(), 4);
        await Postgres.RunAsync(_database, $"INSERT INTO {Companies.Table("company")} (_id, _version, code, name) VALUES ('{older.Id}', 4, 'A1', 'First')");

        await UpdateAsync(older, ("name", "Second"));

        Assert.Equal(["""5 {"name": {"new": "Second", "old": "First"}}"""], await EntriesAsync());
    }

    private Task<RecordVersion> CreateAsync(params (string Field, string? Value)[] values) => _records.CreateAsync(_writer, "company", Companies.Entered(values), Cancel);

    private Task<RecordVersion> UpdateAsync(RecordVersion seen, params (string Field, string? Value)[] values) =>
        _records.UpdateAsync(_writer, "company", seen, Companies.Entered(values), Cancel);

    private Task<IReadOnlyList<string>> EntriesAsync() => Postgres.ReadAsync(_database, "SELECT version || ' ' || changes FROM slipway.history ORDER BY version");
}
