using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>The numbers that Slipway gives to records.</summary>
public sealed class NumbersTests : IAsyncLifetime
{
    private static readonly Person _all = Companies.Person("reader", "writer");

    private string _database = "";
    private Database _opened = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task Records_are_numbered_in_the_order_in_which_they_are_added()
    {
        var records = await FitAsync("D-{year}-{0000}");
        var made = await AddAsync(records, "A1");
        await AddAsync(records, "B2");

        Assert.Equal([$"D-{DateTime.UtcNow.Year}-0001", $"D-{DateTime.UtcNow.Year}-0002"], await NumbersAsync(records));
        // The history of a record begins with its number too.
        Assert.Equal([$"D-{DateTime.UtcNow.Year}-0001"], await Postgres.ReadAsync(_database, $"SELECT changes #>> '{{number,new}}' FROM slipway.history WHERE record = '{made.Id}'"));
    }

    [Fact]
    public async Task Records_that_are_added_at_once_get_all_numbers_and_none_twice()
    {
        var records = await FitAsync("{00}");

        await Task.WhenAll(Enumerable.Range(0, 20).Select(index => AddAsync(records, $"A{index}")));

        Assert.Equal(Enumerable.Range(1, 20).Select(number => $"{number:00}"), await NumbersAsync(records));
    }

    [Fact]
    public async Task What_is_not_written_uses_up_no_number()
    {
        var records = await FitAsync("{0}");
        await AddAsync(records, "A1");

        await Assert.ThrowsAsync<RefusedRecordException>(() => AddAsync(records, "A1"));
        // The database knows nobody with this id, so this fails only after the number was counted.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => records.CreateAsync(_all with { Id = Guid.NewGuid() }, "company", Companies.Entered(("code", "B2")), Cancel));
        await AddAsync(records, "C3");

        Assert.Equal(["1", "2"], await NumbersAsync(records));
    }

    [Fact]
    public async Task After_the_last_number_with_as_many_digits_come_longer_ones()
    {
        var records = await FitAsync("D-{00}");
        await AddAsync(records, "A1");
        await Postgres.RunAsync(_database, "UPDATE slipway.counter SET last = 98");
        await AddAsync(records, "B2");
        await AddAsync(records, "C3");

        Assert.Equal(["D-01", "D-99", "D-100"], await NumbersAsync(records));
        Assert.Equal(["D-100", "D-99", "D-01"], await NumbersAsync(records, descending: true));
    }

    [Fact]
    public async Task Another_text_around_the_counter_begins_a_new_count()
    {
        await AddAsync(await FitAsync("A-{00}"), "A1");
        await AddAsync(await FitAsync("B-{00}"), "B2");
        var records = await FitAsync("A-{0000}");
        await AddAsync(records, "C3");

        // More zeros count on, and what was given stays as it is.
        Assert.Equal(["A-01", "A-0002", "B-01"], await NumbersAsync(records));
    }

    [Fact]
    public async Task A_number_that_is_there_already_is_passed_over()
    {
        // The first gives D-11 at last, and the second would too.
        var before = await FitAsync("D-1{0}");
        await AddAsync(before, "A1");
        var records = await FitAsync("D-{0}");
        await AddAsync(records, "B2");
        await Postgres.RunAsync(_database, "UPDATE slipway.counter SET last = 10 WHERE around = 'D-{}'");
        await AddAsync(records, "C3");

        Assert.Equal(["D-1", "D-11", "D-12"], await NumbersAsync(records));
    }

    [Fact]
    public async Task Nobody_enters_or_changes_a_number()
    {
        var records = await FitAsync("{0}");
        var made = await AddAsync(records, "A1");

        FieldProblem[] expected = [new("number", FieldProblemCode.Unknown)];
        Assert.Equal(expected, (await Assert.ThrowsAsync<RefusedRecordException>(() => records.CreateAsync(_all, "company", Companies.Entered(("code", "B2"), ("number", "7")), Cancel))).Problems);
        Assert.Equal(expected, (await Assert.ThrowsAsync<RefusedRecordException>(() => records.UpdateAsync(_all, "company", made, Companies.Entered(("number", "7")), Cancel))).Problems);
        await records.UpdateAsync(_all, "company", made, Companies.Entered(("code", "A2")), Cancel);

        Assert.Equal(["1"], await NumbersAsync(records));
    }

    [Fact]
    public async Task Records_that_are_older_than_the_field_have_no_number()
    {
        await AddAsync(await _opened.FitAsync(Companies.With(Companies.Code), Cancel), "A1");
        var records = await FitAsync("{0}");
        await AddAsync(records, "B2");

        Assert.Equal(["1", null], await NumbersAsync(records));
    }

    private Task<Records> FitAsync(string format) => _opened.FitAsync(Companies.With(Companies.Code, Companies.Number(format)), Cancel);

    private static Task<RecordVersion> AddAsync(Records records, string code) => records.CreateAsync(_all, "company", Companies.Entered(("code", code)), Cancel);

    /// <returns>The numbers of all records, as a list sorted by them has them.</returns>
    private static async Task<IEnumerable<string?>> NumbersAsync(Records records, bool descending = false) =>
        (await records.ListAsync(_all, "company", new RecordOrder("number", descending), cancel: Cancel)).Records.Select(record => record.Values["number"]);
}
