using Npgsql;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

public sealed class RecordsTests : IAsyncLifetime
{
    private static readonly Person _reader = Companies.Person("reader");
    private static readonly Person _writer = Companies.Person("writer");

    private string _database = "";
    private Database _opened = null!;
    private Records _records = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _records = await _opened.FitAsync(Companies.With(Companies.Code, Companies.Name, Companies.TaxCode, Companies.Direction, Companies.Days), Cancel);
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task A_record_is_kept_and_changed_in_the_fields_that_are_named()
    {
        var made = await CreateAsync("A1", "First");
        var changed = await _records.UpdateAsync(_writer, "company", made, Companies.Record(("name", "Second")), Cancel);

        var page = await _records.ListAsync(_reader, "company", cancel: Cancel);

        var record = Assert.Single(page.Records);
        Assert.Equal(changed, record.Version);
        Assert.Equal(new RecordVersion(made.Id, 2), changed);
        Assert.Equal(Companies.Entered(("code", "A1"), ("name", "Second"), ("taxCode", null), ("direction", null), ("days", null)), record.Values);
    }

    [Fact]
    public async Task Only_what_a_role_allows_is_done()
    {
        var made = await CreateAsync("A1", "First");

        await RefusedAsync(Refusal.NotAllowed, () => _records.ListAsync(_writer, "company", cancel: Cancel));
        await RefusedAsync(Refusal.NotAllowed, () => _records.ListAsync(Companies.Person(), "company", cancel: Cancel));
        await RefusedAsync(Refusal.NotAllowed, () => _records.FindAsync(_writer, "company", Guid.NewGuid(), Cancel));
        await RefusedAsync(Refusal.NotAllowed, () => _records.ListAsync(Companies.Person("stranger"), "company", cancel: Cancel));
        await RefusedAsync(Refusal.NotAllowed, () => _records.ListAsync(_reader, "product", cancel: Cancel));

        // The right comes first: nobody learns from a refusal that the code is taken or the record is there.
        await RefusedAsync(Refusal.NotAllowed, () => _records.CreateAsync(_reader, "company", Companies.Record(("code", "A1")), Cancel));
        await RefusedAsync(Refusal.NotAllowed, () => _records.UpdateAsync(_reader, "company", made, Companies.Record(("name", "")), Cancel));
        Assert.Equal(1, (await _records.ListAsync(Companies.Person("stranger", "reader"), "company", cancel: Cancel)).Total);
    }

    [Fact]
    public async Task Everything_that_is_wrong_is_told_at_once()
    {
        await CreateAsync("A1", "First");

        var problems = await RefusedAsync(Refusal.Values, () => _records.CreateAsync(
            _writer, "company", Companies.Record(("code", "A1"), ("name", "Eleven char"), ("colour", "red")), Cancel));

        Assert.Equal(
            [new("name", FieldProblemCode.TooLong), new("colour", FieldProblemCode.Unknown), new("code", FieldProblemCode.Taken)],
            problems);
    }

    [Theory]
    [InlineData(null, FieldProblemCode.Missing)]
    [InlineData(" \t", FieldProblemCode.Missing)]
    [InlineData("a\0b", FieldProblemCode.NotText)]
    [InlineData("eleven char", FieldProblemCode.TooLong)]
    [InlineData("a\r\nb", FieldProblemCode.TooManyLines)]
    public async Task A_wrong_value_is_refused_when_adding_and_when_changing(string? name, FieldProblemCode code)
    {
        var made = await CreateAsync("A1", "First");
        FieldProblem[] expected = [new("name", code)];

        Assert.Equal(expected, await RefusedAsync(Refusal.Values, () => _records.CreateAsync(_writer, "company", Companies.Record(("code", "B2"), ("name", name)), Cancel)));
        Assert.Equal(expected, await RefusedAsync(Refusal.Values, () => _records.UpdateAsync(_writer, "company", made, Companies.Record(("name", name)), Cancel)));
        Assert.Equal(1, (await _records.ListAsync(_reader, "company", cancel: Cancel)).Total);
    }

    [Theory]
    [InlineData("days", "1.5", FieldProblemCode.NotInteger)]
    [InlineData("days", "1,000", FieldProblemCode.NotInteger)]
    [InlineData("days", "1 000", FieldProblemCode.NotInteger)]
    [InlineData("days", "-", FieldProblemCode.NotInteger)]
    [InlineData("days", "ten", FieldProblemCode.NotInteger)]
    [InlineData("days", "٣", FieldProblemCode.NotInteger)]
    [InlineData("days", "0", FieldProblemCode.OutOfRange)]
    [InlineData("days", "-5", FieldProblemCode.OutOfRange)]
    [InlineData("days", "3651", FieldProblemCode.OutOfRange)]
    [InlineData("days", "99999999999999999999", FieldProblemCode.OutOfRange)]
    [InlineData("direction", "transit", FieldProblemCode.NotAChoice)]
    [InlineData("direction", "Import", FieldProblemCode.NotAChoice)]
    public async Task What_is_no_such_number_and_no_choice_is_refused(string field, string value, FieldProblemCode code) =>
        Assert.Equal(
            [new(field, code)],
            await RefusedAsync(Refusal.Values, () => _records.CreateAsync(_writer, "company", Companies.Record(("code", "A1"), ("name", "First"), (field, value)), Cancel)));

    [Fact]
    public async Task A_number_and_a_choice_are_kept_changed_and_taken_away()
    {
        // However a number was typed, it is kept in one way.
        var made = await _records.CreateAsync(_writer, "company", Companies.Record(("code", "A1"), ("name", "First"), ("days", " +075 "), ("direction", "import")), Cancel);
        Assert.Equal(("75", "import"), await ValuesAsync());

        made = await _records.UpdateAsync(_writer, "company", made, Companies.Record(("days", "3650"), ("direction", "export")), Cancel);
        Assert.Equal(("3650", "export"), await ValuesAsync());

        await _records.UpdateAsync(_writer, "company", made, Companies.Record(("days", ""), ("direction", null)), Cancel);
        Assert.Equal((null, null), await ValuesAsync());

        async Task<(string?, string?)> ValuesAsync()
        {
            var values = (await _records.FindAsync(_reader, "company", made.Id, Cancel)).Values;
            return (values["days"], values["direction"]);
        }
    }

    // Not a row of a theory, since half a character does not survive the way of a test's data.
    [Fact]
    public async Task Half_a_character_is_refused() =>
        Assert.Equal(
            [new("name", FieldProblemCode.NotText)],
            await RefusedAsync(Refusal.Values, () => _records.CreateAsync(_writer, "company", Companies.Record(("code", "B2"), ("name", "a\ud800")), Cancel)));

    [Fact]
    public async Task The_same_text_is_kept_the_same_however_it_was_typed()
    {
        // "ế" as three characters and with spaces around it. Ten characters are not too long, whatever they take in memory.
        await CreateAsync(" e\u0302\u0301 ", "😀😀😀😀😀😀😀😀😀😀");

        Assert.Equal("\u1ebf", Assert.Single((await _records.ListAsync(_reader, "company", cancel: Cancel)).Records).Values["code"]);
        Assert.Equal([new("code", FieldProblemCode.Taken)], await RefusedAsync(Refusal.Values, () => CreateAsync("\u1ebf", "Second")));
    }

    [Fact]
    public async Task Many_records_may_have_no_value_in_a_field_that_is_unique()
    {
        await CreateAsync("A1", "First");
        await CreateAsync("B2", "Second");

        Assert.Equal(2, (await _records.ListAsync(_reader, "company", cancel: Cancel)).Total);
    }

    [Fact]
    public async Task The_second_of_two_changes_does_not_overwrite_the_first()
    {
        var seen = await CreateAsync("A1", "First");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            OutcomeAsync(() => _records.UpdateAsync(_writer, "company", seen, Companies.Record(("name", $"Name {index}")), Cancel))));

        Assert.Single(outcomes, outcome => outcome is null);
        Assert.Equal(7, outcomes.Count(outcome => outcome?.Refusal == Refusal.Changed));
        await RefusedAsync(Refusal.NotFound, () => _records.UpdateAsync(_writer, "company", new(Guid.NewGuid(), 1), Companies.Record(("name", "Other")), Cancel));
    }

    [Fact]
    public async Task A_code_that_somebody_else_adds_in_the_same_moment_is_taken()
    {
        // Another one has written the code and not finished: it is not to be seen yet, and only the database can know.
        await using var source = NpgsqlDataSource.Create(_database);
        await using var other = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await other.BeginTransactionAsync(Cancel);
        await using (var insert = new NpgsqlCommand($"INSERT INTO {Companies.Table("company")} (_id, _version, code, name) VALUES (gen_random_uuid(), 1, 'A1', 'Other')", other))
        {
            await insert.ExecuteNonQueryAsync(Cancel);
        }

        var adding = CreateAsync("A1", "First");
        await WaitUntilOneWaitsAsync(source);
        await transaction.CommitAsync(Cancel);

        Assert.Equal([new("code", FieldProblemCode.Taken)], await RefusedAsync(Refusal.Values, () => adding));
    }

    [Fact]
    public async Task A_list_comes_in_pages_in_the_order_of_the_first_field()
    {
        await Postgres.RunAsync(_database, $"INSERT INTO {Companies.Table("company")} (_id, _version, code, name) SELECT gen_random_uuid(), 1, 'C' || lpad(n::text, 3, '0'), 'Name' FROM generate_series(60, 1, -1) n");

        var first = await _records.ListAsync(_reader, "company", page: 0, cancel: Cancel);
        var second = await _records.ListAsync(_reader, "company", page: 1, cancel: Cancel);

        Assert.Equal((60, 60), (first.Total, second.Total));
        Assert.Equal(Enumerable.Range(1, 60).Select(number => $"C{number:000}"), first.Records.Concat(second.Records).Select(record => record.Values["code"]));
        Assert.Equal(Records.PageSize, first.Records.Count);
    }

    [Theory]
    [InlineData(false, "B2 C3 A1")]
    [InlineData(true, "C3 B2 A1")]
    public async Task Records_without_a_value_come_last_in_both_directions(bool descending, string expected)
    {
        await CreateAsync("A1", "Zero");
        await _records.CreateAsync(_writer, "company", Companies.Record(("code", "B2"), ("name", "First"), ("taxCode", "1")), Cancel);
        await _records.CreateAsync(_writer, "company", Companies.Record(("code", "C3"), ("name", "Second"), ("taxCode", "2")), Cancel);

        var page = await _records.ListAsync(_reader, "company", new RecordOrder("taxCode", descending), cancel: Cancel);

        Assert.Equal(expected, string.Join(' ', page.Records.Select(record => record.Values["code"])));
    }

    [Theory]
    [InlineData("days", false, "9 10 100 -")]
    [InlineData("days", true, "100 10 9 -")]
    [InlineData("direction", false, "import export -")]
    [InlineData("direction", true, "export import -")]
    public async Task Numbers_are_sorted_by_size_and_choices_as_they_are_listed(string field, bool descending, string expected)
    {
        foreach (var (index, value) in expected.Split(' ').Order(StringComparer.Ordinal).Index())
        {
            await _records.CreateAsync(_writer, "company", Companies.Record(("code", $"A{index}"), ("name", "Name"), (field, value == "-" ? null : value)), Cancel);
        }

        var page = await _records.ListAsync(_reader, "company", new RecordOrder(field, descending), cancel: Cancel);

        Assert.Equal(expected, string.Join(' ', page.Records.Select(record => record.Values[field] ?? "-")));
    }

    private Task<RecordVersion> CreateAsync(string code, string name) => _records.CreateAsync(_writer, "company", Companies.Record(("code", code), ("name", name)), Cancel);

    /// <summary>Waits for the moment itself, which PostgreSQL knows, and not for some time.</summary>
    private static async Task WaitUntilOneWaitsAsync(NpgsqlDataSource source)
    {
        await using var command = source.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");
        while (await command.ExecuteScalarAsync(Cancel) is 0L)
        {
            await Task.Delay(10, Cancel);
        }
    }

    private static async Task<IReadOnlyList<FieldProblem>> RefusedAsync(Refusal refusal, Func<Task> act)
    {
        var refused = await Assert.ThrowsAsync<RefusedRecordException>(act);
        Assert.Equal(refusal, refused.Refusal);
        return refused.Problems;
    }

    private static async Task<RefusedRecordException?> OutcomeAsync(Func<Task> act)
    {
        try
        {
            await act();
            return null;
        }
        catch (RefusedRecordException refused)
        {
            return refused;
        }
    }
}
