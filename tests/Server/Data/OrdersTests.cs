using System.Globalization;
using System.Security.Cryptography;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

// xunit has one too.
using Record = Slipway.Server.Data.Record;

namespace Slipway.Tests.Server.Data;

/// <summary>The orders of lists, and that a page of them is found without reading all records.</summary>
public sealed class OrdersTests : IAsyncLifetime
{
    private static readonly Person _all = Companies.Person("reader", "writer");

    // People see the name of a company before its code, and not every company has one.
    private static readonly Field[] _company = [Companies.Code with { MaxLength = 20 }, Companies.Name with { Required = false, MaxLength = 200 }];
    private static readonly Field[] _permit =
    [
        Companies.Number("P-{0}"), Companies.Code with { Unique = false }, Companies.Days, Companies.Direction, Companies.To("holder", "company") with { Required = true }, Companies.To("agent", "company"),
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

    [Theory]
    [InlineData("number")]
    [InlineData("code")]
    [InlineData("days")]
    [InlineData("direction")]
    [InlineData("holder")]
    [InlineData("agent")]
    public async Task The_pages_of_a_list_have_every_record_once_and_in_order(string field)
    {
        var records = await _opened.FitAsync(Companies.WithPermits(_company, ["name", "code"], _permit), Cancel);
        await FillAsync(companies: 7, permits: 120);

        foreach (var descending in (bool[])[false, true])
        {
            var found = new List<Record>();
            for (var page = 0; page < 4; page++)
            {
                found.AddRange((await records.ListAsync(_all, "permit", new RecordOrder(field, descending), page, cancel: Cancel)).Records);
            }

            Assert.Equal(120, found.Select(record => record.Version.Id).Distinct().Count());
            // Many have the same value. Then the id decides, or a page could repeat what was on the one before it.
            var sorted = found.OrderBy(record => record.Values[field] is null).ThenBy(HasNoName);
            sorted = descending ? sorted.ThenByDescending(KeyOf, StringComparer.Ordinal) : sorted.ThenBy(KeyOf, StringComparer.Ordinal);
            Assert.Equal(sorted.Select(KeyOf), found.Select(KeyOf));
        }

        string KeyOf(Record record)
        {
            var value = record.Values[field];
            var key = field switch
            {
                "number" => value?[2..].PadLeft(9, '0'),
                "days" => value?.PadLeft(9, '0'),
                "direction" => value == "import" ? "1" : "2",
                "holder" or "agent" => record.References.GetValueOrDefault(field),
                _ => value,
            };
            return $"{key} {record.Version.Id}";
        }

        // A company without a name comes after all that have one. What people see of it begins with its code then.
        bool HasNoName(Record record) => record.References.TryGetValue(field, out var text) && text.StartsWith('C');
    }

    [Fact]
    public async Task The_first_page_is_found_without_reading_all_records()
    {
        const int Permits = 20_000;
        // By "agent", which need not be there, all are still read.
        string[] sortedBy = ["number", "code", "days", "direction", "holder"];
        var application = Companies.WithPermits(_company, ["name", "code"], _permit);
        var records = await _opened.FitAsync(application, Cancel);
        await FillAsync(companies: 1_000, Permits);
        foreach (var table in (string[])["company", "permit"])
        {
            await Postgres.RunAsync(_database, $"ALTER TABLE {Companies.Table(table)} SET (autovacuum_enabled = false)");
            await Postgres.RunAsync(_database, $"VACUUM ANALYZE {Companies.Table(table)}");
        }

        foreach (var order in sortedBy.SelectMany(field => new[] { new RecordOrder(field, false), new RecordOrder(field, true) }))
        {
            var before = await ReadSoFarAsync();

            var page = await records.ListAsync(_all, "permit", order, cancel: Cancel);
            Assert.Equal((Records.PageSize, Permits), (page.Records.Count, page.Total));

            // Counting them reads each once, and the companies are so few that it may read all of these. PostgreSQL tells what it has read some time after that.
            long read;
            while ((read = await ReadSoFarAsync() - before) < Permits)
            {
                await Task.Delay(10, Cancel);
            }

            Assert.True(read < Permits + 5_000, $"{order}: {read - Permits} were read beside counting them.");
        }
    }

    [Fact]
    public async Task What_only_orders_hold_comes_and_goes_with_them_and_all_else_stays()
    {
        var application = Companies.With(Companies.Code, Companies.Name, Companies.Days);
        await _opened.FitAsync(Companies.SortedBy(application, "code"), Cancel);
        var one = await IndexesAsync();
        // What somebody else made, one of them under a name that is almost ours.
        await Postgres.RunAsync(_database, $"CREATE INDEX mine ON {Companies.Table("company")} (days)");
        await Postgres.RunAsync(_database, $"CREATE INDEX \"order by days\" ON {Companies.Table("company")} (days)");

        await _opened.FitAsync(Companies.SortedBy(application, "code", "name", "days"), Cancel);
        var more = await IndexesAsync();
        await _opened.FitAsync(Companies.SortedBy(application, "code", "name", "days"), Cancel);
        Assert.Equal(more, await IndexesAsync());

        // A name is always there and days are not: these need one for each direction.
        Assert.Equal(one.Count + 2 + 1 + 2, more.Count);
        Assert.Empty(one.Except(more));

        await _opened.FitAsync(Companies.SortedBy(application, "code"), Cancel);
        var less = await IndexesAsync();
        Assert.Equal(["mine", "order by days"], less.Except(one).Select(index => index.Split('|')[1]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_record_can_have_a_text_that_no_index_takes()
    {
        var records = await _opened.FitAsync(Companies.WithPermits([Companies.Code, Companies.Name with { MaxLength = null }], ["code", "name"],
            Companies.Name with { MaxLength = null }, Companies.To("holder", "company") with { Required = true }), Cancel);
        // Random, or PostgreSQL would press it small enough for an index.
        var text = Convert.ToBase64String(RandomNumberGenerator.GetBytes(6000));

        var company = await records.CreateAsync(_all, "company", Companies.Record(("code", "A1"), ("name", text)), Cancel);
        await records.CreateAsync(_all, "permit", Companies.Record(("name", $"B{text}"), ("holder", $"{company.Id}")), Cancel);
        await records.CreateAsync(_all, "permit", Companies.Record(("name", $"A{text}"), ("holder", $"{company.Id}")), Cancel);

        Assert.Equal($"A{text}", (await records.ListAsync(_all, "permit", cancel: Cancel)).Records[0].Values["name"]);
        Assert.Equal(2, (await records.ListAsync(_all, "permit", new RecordOrder("holder", true), cancel: Cancel)).Records.Count);
    }

    [Fact]
    public async Task A_list_is_sorted_only_by_what_the_entity_names()
    {
        var records = await _opened.FitAsync(Companies.SortedBy(Companies.With(Companies.Code, Companies.Name), "name"), Cancel);
        await records.CreateAsync(_all, "company", Companies.Record(("code", "A1"), ("name", "Second")), Cancel);
        await records.CreateAsync(_all, "company", Companies.Record(("code", "B2"), ("name", "First")), Cancel);

        Assert.Equal(["B2", "A1"], (await records.ListAsync(_all, "company", cancel: Cancel)).Records.Select(record => record.Values["code"]));
        var refused = await Assert.ThrowsAsync<RefusedRecordException>(() => records.ListAsync(_all, "company", new RecordOrder("code", false), cancel: Cancel));
        Assert.Equal([new("code", FieldProblemCode.Unknown)], refused.Problems);
    }

    /// <summary>Of ten companies, one has no name. Of ten permits, one has no number, one no days and one no agent.</summary>
    private async Task FillAsync(int companies, int permits)
    {
        await Postgres.RunAsync(_database, string.Create(CultureInfo.InvariantCulture,
            $"INSERT INTO {Companies.Table("company")} (_id, _version, code, name) SELECT gen_random_uuid(), 1, 'C' || lpad(n::text, 5, '0'), CASE WHEN n % 10 <> 3 THEN 'N' || lpad((n / 2)::text, 5, '0') END FROM generate_series(1, {companies}) n"));
        await Postgres.RunAsync(_database, string.Create(CultureInfo.InvariantCulture,
            $"""
            WITH company AS (SELECT _id, row_number() OVER (ORDER BY _id) AS place FROM {Companies.Table("company")})
            INSERT INTO {Companies.Table("permit")} (_id, _version, number, code, days, direction, holder, agent)
            SELECT gen_random_uuid(), 1, CASE WHEN n % 10 <> 1 THEN 'P-' || n END, 'C' || n % 40, CASE WHEN n % 10 <> 2 THEN n % 30 + 1 END, CASE WHEN n % 3 = 0 THEN 'import' ELSE 'export' END, holder._id, agent._id
            FROM generate_series(1, {permits}) n
            JOIN company holder ON holder.place = n % {companies} + 1
            LEFT JOIN company agent ON agent.place = n / 2 % {companies} + 1 AND n % 10 <> 4
            """));
    }

    /// <summary>How many records, or entries of indexes, were read since there are tables.</summary>
    private async Task<long> ReadSoFarAsync() => long.Parse(Assert.Single(await Postgres.ReadAsync(_database,
        "SELECT ((SELECT sum(seq_tup_read) FROM pg_stat_user_tables WHERE schemaname LIKE 'app-%') + (SELECT sum(idx_tup_read) FROM pg_stat_user_indexes WHERE schemaname LIKE 'app-%'))::text")), CultureInfo.InvariantCulture);

    /// <summary>Each with its number in the database, which another one under the same name would not have.</summary>
    private Task<IReadOnlyList<string>> IndexesAsync() => Postgres.ReadAsync(_database,
        "SELECT oid || '|' || relname FROM pg_class WHERE relkind = 'i' AND relnamespace = '\"app-companies\"'::regnamespace ORDER BY oid");
}
