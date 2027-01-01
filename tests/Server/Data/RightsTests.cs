using System.Globalization;
using Slipway.Model;
using Slipway.Model.Expressions;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>Rights that are for some records and some fields only. PartialRightsTests has what people get to know of that.</summary>
public sealed class RightsTests : IAsyncLifetime
{
    private static readonly Person _person = Companies.Person("partial");
    private static readonly Field _by = Companies.To("by", "") with { Type = FieldType.Person, To = null, WorkflowOnly = true };
    private static readonly Field[] _fields = [Companies.Code, Companies.Name with { Required = false }, Companies.Days, Companies.To("parent", "company"), _by];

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
    public async Task Each_record_shows_the_fields_of_the_rights_that_are_for_it()
    {
        var records = await FitAsync(Grant([RecordAction.Read], null, "code"), Grant([RecordAction.Read], "days == 7", "code", "days"), Grant([RecordAction.Read], "name == 'Open'"));
        await AddAsync("('A', 'Shut', 7), ('B', 'Shut', 8), ('C', 'Open', 8)");

        var listed = (await records.ListAsync(_person, "company", cancel: Cancel)).Records;

        Assert.Equal(["code days", "code", "code name days parent by"], listed.Select(record => string.Join(' ', record.Values.Keys)));
        foreach (var record in listed)
        {
            Assert.Equal(record.Values, (await records.FindAsync(_person, "company", record.Version.Id, Cancel)).Values);
        }
    }

    [Fact]
    public async Task No_order_and_no_list_tells_what_a_right_hides()
    {
        var records = await FitAsync(Grant([RecordAction.Read], null, "code"), Grant([RecordAction.Read], "days == 7", "code", "days"));

        var order = await Assert.ThrowsAsync<RefusedRecordException>(() => records.ListAsync(_person, "company", new("days", false), cancel: Cancel));
        Assert.Equal(new FieldProblem("days", FieldProblemCode.Unknown), Assert.Single(order.Problems));
        var list = await Assert.ThrowsAsync<RefusedRecordException>(() => records.ListAsync(_person, "company", only: Expression.Condition("days == 7", _fields), cancel: Cancel));
        Assert.Equal(Refusal.NotAllowed, list.Refusal);
    }

    [Fact]
    public async Task A_field_is_changed_only_where_a_right_for_it_is_true_before_and_after()
    {
        var records = await FitAsync(Grant([RecordAction.Read], null), Grant([RecordAction.Update], "days == 7", "name", "days"), Grant([RecordAction.Update], "days == 8", "name"));
        await AddAsync("('A', 'N', 7), ('B', 'N', 8), ('C', 'N', 9)");
        var (a, b, c) = (await VersionAsync("A"), await VersionAsync("B"), await VersionAsync("C"));

        Assert.Equal(Refusal.NotAllowed, await RefusedAsync(c, ("name", "M")));
        Assert.Equal(Refusal.NotAllowed, await RefusedAsync(b, ("days", "7")));
        // Where it has 8 days, nobody may change the days.
        Assert.Equal(Refusal.NotAllowed, await RefusedAsync(a, ("days", "8")));
        // No right is ever for this one.
        Assert.Equal(Refusal.Values, await RefusedAsync(a, ("code", "D")));
        Assert.Equal(["A 7 1", "B 8 1", "C 9 1"], await KeptAsync());

        await records.UpdateAsync(_person, "company", b, Companies.Record(("name", "M")), Cancel);
        await records.UpdateAsync(_person, "company", a, Companies.Record(("name", "M"), ("days", "7")), Cancel);
        Assert.Equal(["A 7 2", "B 8 2", "C 9 1"], await KeptAsync());

        async Task<Refusal> RefusedAsync(RecordVersion seen, params (string, string?)[] values) =>
            (await Assert.ThrowsAsync<RefusedRecordException>(() => records.UpdateAsync(_person, "company", seen, Companies.Record(values), Cancel))).Refusal;

        Task<IReadOnlyList<string>> KeptAsync() => Postgres.ReadAsync(_database, $"SELECT code || ' ' || days || ' ' || _version FROM {Companies.Table("company")} ORDER BY code");
    }

    /// <summary>The person saw it before, so to say that it is gone would be untrue.</summary>
    [Fact]
    public async Task A_change_that_would_lead_out_of_what_somebody_sees_is_not_allowed()
    {
        var records = await FitAsync(Grant([RecordAction.Read, RecordAction.Update], "days == 7"));
        await AddAsync("('A', 'N', 7)");
        var a = await VersionAsync("A");

        var refused = await Assert.ThrowsAsync<RefusedRecordException>(() => records.UpdateAsync(_person, "company", a, Companies.Record(("days", "8")), Cancel));

        Assert.Equal(Refusal.NotAllowed, refused.Refusal);
        Assert.Equal(["7"], await Postgres.ReadAsync(_database, $"SELECT days::text FROM {Companies.Table("company")}"));
    }

    /// <summary>Otherwise, with many such requests at once, each could hold a connection that another one waits for.</summary>
    [Fact]
    public async Task A_reference_that_somebody_may_not_see_is_checked_with_one_connection_at_a_time()
    {
        var records = await FitAsync(Grant([RecordAction.Read, RecordAction.Update], "days == 7"));
        await AddAsync("('A', 'N', 7), ('B', 'N', 8)");
        await Postgres.RunAsync(_database, $"UPDATE {Companies.Table("company")} own SET parent = other._id FROM {Companies.Table("company")} other WHERE own.code = 'A' AND other.code = 'B'");
        var (a, b) = (await VersionAsync("A"), await VersionAsync("B"));
        await using var one = await Database.OpenAsync($"{_database};Pooling=true;Maximum Pool Size=1;Timeout=5", Cancel);
        records = await FitAsync(one, Grant([RecordAction.Read, RecordAction.Update], "days == 7"));

        await records.UpdateAsync(_person, "company", a, Companies.Record(("name", "M"), ("parent", b.Id.ToString())), Cancel);

        Assert.Equal(["M"], await Postgres.ReadAsync(_database, $"SELECT name FROM {Companies.Table("company")} WHERE code = 'A'"));
    }

    [Fact]
    public async Task A_record_is_added_only_as_a_right_lets_it_be()
    {
        var records = await FitAsync(Grant([RecordAction.Create], "days == 7", "code", "days"));

        var refused = await Assert.ThrowsAsync<RefusedRecordException>(() => records.CreateAsync(_person, "company", Companies.Record(("code", "A"), ("days", "8")), Cancel));
        Assert.Equal(Refusal.NotAllowed, refused.Refusal);
        refused = await Assert.ThrowsAsync<RefusedRecordException>(() => records.CreateAsync(_person, "company", Companies.Record(("code", "A"), ("days", "7"), ("name", "N")), Cancel));
        Assert.Equal(new FieldProblem("name", FieldProblemCode.Unknown), Assert.Single(refused.Problems));
        await records.CreateAsync(_person, "company", Companies.Record(("code", "B"), ("days", "7")), Cancel);

        Assert.Equal(["B"], await Postgres.ReadAsync(_database, $"SELECT code FROM {Companies.Table("company")}"));
    }

    /// <summary>PostgreSQL has a third answer beside yes and no, which a "not" would keep.</summary>
    [Theory]
    [InlineData("belongsTo(parent)", "C")]
    [InlineData("not belongsTo(parent)", "A B D E")]
    [InlineData("belongsTo(currentRecord())", "A")]
    [InlineData("not belongsTo(currentRecord()) and by != currentUser()", "B C E")]
    [InlineData("not (by == currentUser())", "A B C E")]
    [InlineData("currentRecord() == parent", "E")]
    public async Task Not_to_belong_to_something_is_the_opposite_of_belonging_to_it(string only, string found)
    {
        var records = await FitAsync(Grant([RecordAction.Read], only));
        await AddAsync("('A', 'N', 1), ('B', 'N', 1), ('C', 'N', 1), ('D', 'N', 1), ('E', 'N', 1)");
        await Postgres.RunAsync(_database,
            $"""
            UPDATE {Companies.Table("company")} own SET parent = other._id FROM {Companies.Table("company")} other WHERE (own.code, other.code) IN (('C', 'A'), ('D', 'B'), ('E', 'E'));
            UPDATE {Companies.Table("company")} SET by = '{_person.Id}' WHERE code = 'D';
            INSERT INTO {Companies.Table("member")} (_id, _version, by, parent) SELECT gen_random_uuid(), 1, '{_person.Id}', _id FROM {Companies.Table("company")} WHERE code = 'A';
            INSERT INTO {Companies.Table("member")} (_id, _version, by, parent) VALUES (gen_random_uuid(), 1, '{_person.Id}', NULL);
            INSERT INTO {Companies.Table("member")} (_id, _version, by, parent) SELECT gen_random_uuid(), 1, NULL, _id FROM {Companies.Table("company")} WHERE code = 'B'
            """);

        Assert.Equal(found, string.Join(' ', (await records.ListAsync(_person, "company", cancel: Cancel)).Records.Select(record => record.Values["code"])));
    }

    /// <summary>Somebody belongs to one of 1,000 that have 20 each, and has 20 others themselves.</summary>
    [Theory]
    [InlineData("belongsTo(parent)", 20)]
    [InlineData("by == currentUser()", 20)]
    [InlineData("belongsTo(parent) or by == currentUser()", 40)]
    // Their own record is found by its id, and needs no other index.
    [InlineData("belongsTo(currentRecord()) or by == currentUser() and code != 'none'", 21)]
    // The same as two rights.
    [InlineData("belongsTo(parent); by == currentUser()", 40)]
    public async Task What_somebody_may_see_is_found_without_reading_all_else(string rights, int expected)
    {
        var records = await FitAsync([.. rights.Split("; ").Select(only => Grant([RecordAction.Read], only))]);
        await Postgres.RunAsync(_database, string.Create(CultureInfo.InvariantCulture,
            $"""
            INSERT INTO {Companies.Table("company")} (_id, _version, code) SELECT md5('c' || n)::uuid, 1, 'x' || n FROM generate_series(0, 999) n;
            INSERT INTO {Companies.Table("company")} (_id, _version, code, parent, by)
              SELECT gen_random_uuid(), 1, to_hex(n), md5('c' || n % 1000)::uuid, CASE WHEN n % 1000 = 2 THEN '{_person.Id}'::uuid END FROM generate_series(1, 20000) n;
            INSERT INTO {Companies.Table("member")} (_id, _version, by, parent) VALUES (gen_random_uuid(), 1, '{_person.Id}', md5('c1')::uuid);
            ALTER TABLE {Companies.Table("company")} SET (autovacuum_enabled = false)
            """));
        await Postgres.RunAsync(_database, $"VACUUM ANALYZE {Companies.Table("company")}");
        var before = await ReadSoFarAsync();

        var page = await records.ListAsync(_person, "company", cancel: Cancel);

        Assert.Equal((expected, expected), (page.Records.Count, (int)page.Total));
        // PostgreSQL tells what it has read some time after that.
        long read;
        while ((read = await ReadSoFarAsync() - before) < expected)
        {
            await Task.Delay(10, Cancel);
        }

        Assert.True(read < 2_000, $"{read} were read.");
    }

    private static Grant Grant(RecordAction[] may, string? only, params string[] fields) =>
        new("company", may, only is null ? null : Expression.Right(only, _fields, "company"), fields.Length == 0 ? null : fields);

    /// <summary>Companies that can belong to another one, and members who say who belongs to one. Somebody has these rights.</summary>
    private Task<Records> FitAsync(params Grant[] grants) => FitAsync(_opened, grants);

    private static Task<Records> FitAsync(Database database, params Grant[] grants)
    {
        var application = Companies.With(_fields);
        var company = application.Entities["company"] with { ShownBy = ["code"], SortedBy = ["code", "days"] };
        return database.FitAsync(
            application with
            {
                Entities = new Dictionary<string, Entity>
                {
                    ["company"] = company,
                    ["member"] = company with { Fields = [_by, Companies.To("parent", "company"), Companies.Days], ShownBy = [], SortedBy = ["days"], Members = new Members("by", "parent", null) },
                },
                Roles = new Dictionary<string, Role> { ["partial"] = new(grants, []) },
            }, Cancel);
    }

    private Task AddAsync(string companies) =>
        Postgres.RunAsync(_database, $"INSERT INTO {Companies.Table("company")} (_id, _version, code, name, days) SELECT gen_random_uuid(), 1, code, name, days FROM (VALUES {companies}) AS company (code, name, days)");

    private async Task<RecordVersion> VersionAsync(string code) =>
        new(Guid.Parse(Assert.Single(await Postgres.ReadAsync(_database, $"SELECT _id::text FROM {Companies.Table("company")} WHERE code = '{code}'"))), 1);

    /// <summary>How many records, or entries of indexes, were read since there are tables.</summary>
    private async Task<long> ReadSoFarAsync() => long.Parse(Assert.Single(await Postgres.ReadAsync(_database,
        "SELECT ((SELECT sum(seq_tup_read) FROM pg_stat_user_tables WHERE schemaname LIKE 'app-%') + (SELECT sum(idx_tup_read) FROM pg_stat_user_indexes WHERE schemaname LIKE 'app-%'))::text")), CultureInfo.InvariantCulture);
}
