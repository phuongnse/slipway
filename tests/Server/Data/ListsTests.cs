using System.Globalization;
using Slipway.Model;
using Slipway.Model.Expressions;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>Lists that show only the records for which a condition is true.</summary>
public sealed class ListsTests : IAsyncLifetime
{
    private static readonly Person _reader = Companies.Person("reader");

    private static readonly Field[] _fields =
    [
        Companies.Number("P-{0}"),
        Companies.Name,
        Companies.Name with { Name = "note", Required = false },
        Companies.Days with { Name = "weeks", Required = true },
        Companies.Days,
        Companies.Direction,
        Companies.To("by", "") with { Type = FieldType.Person, To = null, WorkflowOnly = true },
    ];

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

    /// <summary>A record says which steps it is ready for, and a list which records are. Both have to mean the same.</summary>
    [Fact]
    public async Task PostgreSQL_answers_a_condition_as_Slipway_does()
    {
        var records = await _opened.FitAsync(With(), Cancel);
        var there = new Dictionary<Guid, Dictionary<string, object?>>();
        var random = new Random(2027);
        for (var index = 0; index < Records.PageSize; index++)
        {
            var values = new Dictionary<string, object?>
            {
                ["number"] = $"P-{index}",
                ["name"] = Pick("import", "B'1", "b\\"),
                ["note"] = Pick(null, "B'1", "$1"),
                ["weeks"] = Pick(1L, 2L, 7L),
                ["days"] = Pick<object?>(null, 1L, 7L),
                ["direction"] = Pick(null, "import", "export"),
                ["by"] = Pick<object?>(null, _reader.Id),
            };
            var id = Guid.NewGuid();
            there.Add(id, values);
            var written = values.Values.Select(value => value switch { null => "NULL", long number => number.ToString(CultureInfo.InvariantCulture), _ => $"'{$"{value}".Replace("'", "''", StringComparison.Ordinal)}'" });
            await Postgres.RunAsync(_database, $"INSERT INTO {Companies.Table("company")} (_id, _version, {string.Join(", ", values.Keys)}) VALUES ('{id}', 1, {string.Join(", ", written)})");
        }

        var (answered, some) = (0, 0);
        while (answered < 400)
        {
            var text = Condition(4);
            Expression only;
            try
            {
                only = Expression.Condition(text, _fields);
            }
            catch (ExpressionException)
            {
                // Such as two texts that are never the same.
                continue;
            }

            var page = await records.ListAsync(_reader, "company", only: only, cancel: Cancel);

            var expected = there.Where(record => only.IsTrue(record.Value, _reader.Id)).Select(record => record.Key).ToHashSet();
            Assert.True(expected.SetEquals(page.Records.Select(record => record.Version.Id)) && expected.Count == page.Total, text);
            answered++;
            some += expected.Count is > 0 and < Records.PageSize ? 1 : 0;
        }

        Assert.InRange(some, 100, answered);

        T Pick<T>(params T[] from) => from[random.Next(from.Length)];

        string Condition(int depth) => random.Next(depth == 0 ? 1 : 5) switch
        {
            0 => Compared(),
            1 => $"({Condition(depth - 1)} and {Condition(depth - 1)})",
            2 => $"({Condition(depth - 1)} or {Condition(depth - 1)})",
            3 => $"not ({Condition(depth - 1)})",
            _ => $"({Condition(depth - 1)}) {Pick("==", "!=")} ({Condition(depth - 1)})",
        };

        string Compared()
        {
            var of = Pick<string[]>(
                ["name", "note", "number", "'B''1'", "'b\\'", "'$1'", "null"],
                ["weeks", "days", "7", "weeks - 1", "weeks + weeks - 7", "2147483647 + weeks", "-1 + 2", "null"],
                ["direction", "'import'", "'export'", "null"],
                ["by", "currentUser()", "null"]);
            return $"{Pick(of)} {Pick("==", "!=")} {Pick(of)}";
        }
    }

    [Fact]
    public async Task The_pages_of_a_list_have_what_the_condition_lets_in_and_nothing_else()
    {
        var records = await _opened.FitAsync(With("days == 7 and by != currentUser()"), Cancel);
        await FillAsync(900);
        var only = Condition("days == 7 and by != currentUser()");

        foreach (var order in (RecordOrder[])[default, new("number", true), new("weeks", false), new("direction", true)])
        {
            var (all, some) = (await ReadAsync(null, order), await ReadAsync(only, order));
            Assert.Equal(900, all.Count);
            Assert.Equal(60, some.Count);
            Assert.Equal(all.Where(record => record.Values["days"] == "7" && record.Values["by"] != $"{_reader.Id}").Select(record => record.Version), some.Select(record => record.Version));
        }

        async Task<List<Slipway.Server.Data.Record>> ReadAsync(Expression? only, RecordOrder order)
        {
            var found = new List<Slipway.Server.Data.Record>();
            long total;
            do
            {
                (var page, total) = await records.ListAsync(_reader, "company", order, found.Count / Records.PageSize, only, Cancel);
                found.AddRange(page);
            }
            while (found.Count < total);
            return found;
        }
    }

    [Fact]
    public async Task What_waits_is_found_without_reading_what_does_not()
    {
        const string Waiting = "days == 7 and by != currentUser()";
        var records = await _opened.FitAsync(With(Waiting), Cancel);
        await FillAsync(20_000);
        await Postgres.RunAsync(_database, $"ALTER TABLE {Companies.Table("company")} SET (autovacuum_enabled = false)");
        await Postgres.RunAsync(_database, $"VACUUM ANALYZE {Companies.Table("company")}");

        foreach (var order in (RecordOrder[])[default, new("weeks", true)])
        {
            var before = await ReadSoFarAsync();
            var page = await records.ListAsync(_reader, "company", order, only: Condition(Waiting), cancel: Cancel);
            Assert.Equal((Records.PageSize, 1_334), (page.Records.Count, page.Total));

            // The 2,000 with 7 days are read to count them. PostgreSQL tells what it has read some time after that.
            long read;
            while ((read = await ReadSoFarAsync() - before) < 2_000)
            {
                await Task.Delay(10, Cancel);
            }

            Assert.True(read < 6_000, $"{order}: {read} were read.");
        }
    }

    [Fact]
    public async Task An_index_comes_and_goes_with_the_condition_that_needs_it()
    {
        await _opened.FitAsync(With(), Cancel);
        var without = await IndexesAsync();

        await _opened.FitAsync(With("days == 7"), Cancel);
        var one = Assert.Single((await IndexesAsync()).Except(without));
        Assert.Contains("WHERE", one, StringComparison.Ordinal);

        // The same condition needs no other one. What belongs to the person is found by the field that says so.
        await _opened.FitAsync(With("days == 7", "days == 7 and by == currentUser()", "by == currentUser()", "by != currentUser()"), Cancel);
        var two = (await IndexesAsync()).Except(without).ToList();
        Assert.Equal((2, true), (two.Count, two.Contains(one)));
        Assert.EndsWith("(by, _id)", two.Single(index => index != one), StringComparison.Ordinal);

        await _opened.FitAsync(With("days == 8"), Cancel);
        Assert.NotEqual(one, Assert.Single((await IndexesAsync()).Except(without)));

        await _opened.FitAsync(With(), Cancel);
        Assert.Equal(without, await IndexesAsync());
    }

    private static Expression Condition(string text) => Expression.Condition(text, _fields);

    /// <summary>Companies that can be sorted by some of their fields, with a table for each of these conditions.</summary>
    private static Application With(params string[] conditions) => Companies.SortedBy(Companies.With(_fields), "number", "weeks", "direction") with
    {
        Pages = new Dictionary<string, Page> { ["waiting"] = new(new Dictionary<string, string>(), [.. conditions.Select(text => new Table("company", [], null, ["name"], Condition(text)))]) },
    };

    /// <summary>A tenth has 7 days, and a third of these is by the person who reads.</summary>
    private Task FillAsync(int companies) => Postgres.RunAsync(_database, string.Create(CultureInfo.InvariantCulture,
        $"""
        INSERT INTO {Companies.Table("company")} (_id, _version, number, name, weeks, days, direction, by)
        SELECT gen_random_uuid(), 1, 'P-' || n, 'A', n % 50 + 1, CASE WHEN n % 10 = 0 THEN 7 WHEN n % 10 < 5 THEN 8 END, CASE WHEN n % 20 = 0 THEN 'import' END,
          CASE WHEN n % 30 = 0 THEN '{_reader.Id}'::uuid END FROM generate_series(1, {companies}) n
        """));

    /// <summary>How many records, or entries of indexes, were read since there are tables.</summary>
    private async Task<long> ReadSoFarAsync() => long.Parse(Assert.Single(await Postgres.ReadAsync(_database,
        "SELECT ((SELECT sum(seq_tup_read) FROM pg_stat_user_tables WHERE schemaname LIKE 'app-%') + (SELECT sum(idx_tup_read) FROM pg_stat_user_indexes WHERE schemaname LIKE 'app-%'))::text")), CultureInfo.InvariantCulture);

    private Task<IReadOnlyList<string>> IndexesAsync() => Postgres.ReadAsync(_database, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'app-companies' ORDER BY indexname");
}
