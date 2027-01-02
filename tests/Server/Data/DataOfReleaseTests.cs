using System.Reflection;
using Npgsql;
using Slipway.Model;
using Slipway.Model.Expressions;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>That only the newest release counts, whoever asks for something and by whichever way they came.</summary>
public sealed class DataOfReleaseTests : IAsyncLifetime
{
    private static readonly Person _all = Companies.Person("reader", "writer");
    private static readonly Application _application = WithWorkflow();

    /// <summary>All that can be done with records, by the name of what does it.</summary>
    private static readonly Dictionary<string, Func<Records, RecordVersion, Task>> _withRecords = new()
    {
        [nameof(Records.ListAsync)] = (records, _) => records.ListAsync(_all, "company", cancel: Cancel),
        [nameof(Records.FindAsync)] = (records, company) => records.FindAsync(_all, "company", company.Id, Cancel),
        [nameof(Records.HistoryAsync)] = (records, company) => records.HistoryAsync(_all, "company", company.Id, cancel: Cancel),
        [nameof(Records.SearchAsync)] = (records, _) => records.SearchAsync(_all, "company", "", Cancel),
        [nameof(Records.FindOwnAsync)] = (records, company) => records.FindOwnAsync(_all with { Belongs = new Belonging("company", "A1", company.Id) }, Cancel),
        [nameof(Records.CreateAsync)] = (records, _) => records.CreateAsync(_all, "company", Companies.Record(("code", "B2")), Cancel),
        [nameof(Records.UpdateAsync)] = (records, company) => records.UpdateAsync(_all, "company", company, Companies.Record(("code", "B2")), Cancel),
        [nameof(Records.RunAsync)] = (records, company) => records.RunAsync(_all, "company", company, "clear", new Dictionary<string, string?>(), Cancel),
    };

    /// <summary>The same with the people and their roles.</summary>
    private static readonly Dictionary<string, Func<People, Guid, Guid, Task>> _withPeople = new()
    {
        ["FindAsync"] = async (people, person, session) => Assert.Equal(person, (await people.FindAsync(session, "staff", Cancel))!.Id),
        ["FindAsync by name"] = async (people, person, _) => Assert.Equal(person, Assert.Single(await people.FindAsync("Another", Cancel)).Id),
        [nameof(People.ListAsync)] = (people, _, _) => people.ListAsync(Cancel),
        [nameof(People.GiveAsync)] = (people, person, _) => people.GiveAsync(person, "other", Cancel),
        [nameof(People.TakeAsync)] = (people, person, _) => people.TakeAsync(person, "reader", Cancel),
    };

    private string _database = "";
    private Database _opened = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string> WithRecords => [.. _withRecords.Keys];

    public static TheoryData<string> WithPeople => [.. _withPeople.Keys];

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Theory]
    [MemberData(nameof(WithRecords))]
    public async Task Nothing_is_done_with_records_by_an_old_release(string what)
    {
        var (records, company) = await ReleasedAsync();
        // Each of them does something, or this would prove nothing.
        await _withRecords[what](records, company);
        await Postgres.RunAsync(_database, $"TRUNCATE slipway.history, {Companies.Table("company")}");
        company = await AddAsync(records);
        var before = await AllAsync();
        await ReleaseAsync(2);

        await Assert.ThrowsAsync<OldReleaseException>(() => _withRecords[what](records, company));
        Assert.Equal(before, await AllAsync());

        Task<IReadOnlyList<string>> AllAsync() => Postgres.ReadAsync(_database, $"SELECT one::text FROM {Companies.Table("company")} one UNION ALL SELECT one::text FROM slipway.history one ORDER BY 1");
    }

    [Theory]
    [MemberData(nameof(WithPeople))]
    public async Task Nothing_is_done_with_roles_by_an_old_release(string what)
    {
        await ReleasedAsync();
        var people = _opened.PeopleOf(_application, await NewestAsync());
        var person = await people.MeetAsync("issuer", "2", "Another", Cancel);
        await people.GiveAsync(person, "reader", Cancel);
        var session = await people.StartSessionAsync(person, "staff", null, TimeSpan.FromHours(1), Cancel);
        await _withPeople[what](people, person, session);
        await ReleaseAsync(2);
        var before = await RolesAsync();

        await Assert.ThrowsAsync<OldReleaseException>(() => _withPeople[what](people, person, session));
        Assert.Equal(before, await RolesAsync());

        // Who somebody is has to do with no release, and whoever signs out is signed out.
        Assert.Equal(person, await people.MeetAsync("issuer", "2", "Another", Cancel));
        await people.EndSessionAsync(session);
        Assert.Null(await _opened.PeopleOf(_application, await NewestAsync()).FindAsync(session, "staff", Cancel));

        Task<IReadOnlyList<string>> RolesAsync() => Postgres.ReadAsync(_database, "SELECT role FROM slipway.person_role ORDER BY 1");
    }

    /// <summary>So that what is added later is asked about here as well.</summary>
    [Fact]
    public void All_that_can_be_done_is_tried()
    {
        Assert.Equal(Doing(typeof(Records)), _withRecords.Keys.Order(StringComparer.Ordinal));
        string[] ofNoRelease = [nameof(People.MeetAsync), nameof(People.StartSessionAsync), nameof(People.EndSessionAsync)];
        Assert.Equal(Doing(typeof(People)).Except(ofNoRelease), _withPeople.Keys.Select(name => name.Split(' ')[0]).Distinct().Order(StringComparer.Ordinal));

        static IEnumerable<string> Doing(Type type) => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => typeof(Task).IsAssignableFrom(method.ReturnType)).Select(method => method.Name).Distinct().Order(StringComparer.Ordinal);
    }

    /// <summary>Whoever has the connections could forget to ask for the release. What is added later gets its data through the one way.</summary>
    [Fact]
    public void Nothing_else_has_the_connections_to_the_database()
    {
        var having = typeof(Database).Assembly.GetTypes()
            .Where(type => type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Any(field => typeof(NpgsqlDataSource).IsAssignableFrom(field.FieldType)))
            .Select(type => type.IsNested ? type.DeclaringType!.Name : type.Name).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(["DataOfRelease", nameof(Database), nameof(Releases)], having);
    }

    [Fact]
    public async Task Whoever_writes_waits_for_a_release_that_is_being_made_and_then_writes_nothing()
    {
        var (records, _) = await ReleasedAsync();
        await using var release = await HoldAsync("SELECT pg_advisory_xact_lock(1397508433, hashtext('companies'))");

        var adding = records.CreateAsync(_all, "company", Companies.Record(("code", "B2")), Cancel);
        await WaitingAsync();
        await release.EndAsync("INSERT INTO slipway.release (application, number, files) VALUES ('companies', 2, '{}')");

        await Assert.ThrowsAsync<OldReleaseException>(() => adding);
        Assert.Equal(["A1"], await Postgres.ReadAsync(_database, $"SELECT code FROM {Companies.Table("company")}"));
    }

    [Fact]
    public async Task A_release_waits_for_whoever_is_writing()
    {
        await ReleasedAsync();
        await using var writing = await HoldAsync("SELECT pg_advisory_xact_lock_shared(1397508433, hashtext('companies'))");

        var releasing = _opened.ReleaseAsync(_application, new Dictionary<string, string> { ["2"] = "" }, Cancel);
        await WaitingAsync();
        Assert.False(releasing.IsCompleted);
        await writing.EndAsync("SELECT 1");

        Assert.Equal(2, (await releasing).Newest.Number);
    }

    [Fact]
    public async Task Whoever_reads_what_a_new_release_has_just_removed_is_told_of_the_release()
    {
        var (records, _) = await ReleasedAsync();
        await using var release = await HoldAsync($"LOCK TABLE {Companies.Table("company")} IN ACCESS EXCLUSIVE MODE");

        var reading = records.ListAsync(_all, "company", cancel: Cancel);
        await WaitingAsync();
        await release.EndAsync($"ALTER TABLE {Companies.Table("company")} DROP COLUMN days; INSERT INTO slipway.release (application, number, files) VALUES ('companies', 2, '{{}}')");

        await Assert.ThrowsAsync<OldReleaseException>(() => reading);
    }

    [Fact]
    public async Task Whoever_reads_from_several_tables_while_a_release_locks_them_in_another_order_gets_an_answer()
    {
        var application = Companies.With(Companies.Code);
        application = application with { Entities = new Dictionary<string, Entity> { ["company"] = application.Entities["company"] with { Rows = [Companies.Rows("lines", Companies.Days) with { Required = false }] } } };
        // Long enough for both to hold on to what the other wants before PostgreSQL looks. Then it ends the one who reads.
        await ShortDeadlockTimeoutAsync();
        var records = await _opened.FitAsync(application, Cancel);
        var company = await AddAsync(records);
        await using var release = await HoldAsync($"SET deadlock_timeout = '1min'; LOCK TABLE {Companies.Table("company.lines")} IN ACCESS EXCLUSIVE MODE");

        var reading = records.FindAsync(_all, "company", company.Id, Cancel);
        await WaitingAsync();
        await release.EndAsync($"LOCK TABLE {Companies.Table("company")} IN ACCESS EXCLUSIVE MODE");

        Assert.Equal("A1", (await reading).Values["code"]);
    }

    [Fact]
    public async Task A_release_that_waits_for_a_reader_who_waits_for_it_begins_again_and_is_made()
    {
        var application = WithLines(Companies.Code);
        // Long enough for both to hold on to what the other wants before PostgreSQL looks. Then it ends the release.
        await ShortDeadlockTimeoutAsync();
        await _opened.ReleaseAsync(application, new Dictionary<string, string>(), Cancel);
        await using var reader = await HoldAsync($"SET deadlock_timeout = '1min'; LOCK TABLE {Companies.Table("company.lines")} IN ACCESS SHARE MODE");

        var next = WithLines(Companies.Code, Companies.Days);
        var releasing = _opened.ReleaseAsync(next, new Dictionary<string, string> { ["2"] = "" }, Cancel);
        await WaitingAsync();
        await reader.EndAsync($"LOCK TABLE {Companies.Table("company")} IN ACCESS SHARE MODE");

        Assert.Equal(2, (await releasing).Newest.Number);
        Assert.Equal(
            ["days", "days"],
            await Postgres.ReadAsync(_database, "SELECT column_name::text FROM information_schema.columns WHERE table_schema = 'app-companies' AND column_name = 'days'"));
    }

    /// <summary>Companies with rows, which both have these fields.</summary>
    private static Application WithLines(params Field[] fields)
    {
        var application = Companies.With(fields);
        return application with
        {
            Entities = new Dictionary<string, Entity> { ["company"] = application.Entities["company"] with { Rows = [Companies.Rows("lines", fields) with { Required = false }] } },
        };
    }

    private Task ShortDeadlockTimeoutAsync() =>
        Postgres.RunAsync(_database, "DO $$ BEGIN EXECUTE format($f$ALTER DATABASE %I SET deadlock_timeout = '2s'$f$, current_database()); END $$");

    private async Task<ReleaseMark> NewestAsync() => (await _opened.ReleasesOf(_application.Name).NewestAsync(Cancel))!.Mark;

    /// <summary>Companies with a workflow, and a sign-in through which people can have come.</summary>
    private static Application WithWorkflow()
    {
        Field[] fields = [Companies.Code, Companies.Days];
        var application = Companies.With(fields);
        return application with
        {
            Entities = new Dictionary<string, Entity> { ["company"] = application.Entities["company"] with { ShownBy = ["code"] } },
            SignIns = new Dictionary<string, SignIn> { ["staff"] = new(new Dictionary<string, string> { ["en"] = "Staff" }, null, null) },
            Workflows = new Dictionary<string, Workflow>
            {
                ["clear"] = new(new Dictionary<string, string> { ["en"] = "Clear" }, "company", Expression.Condition("code != 'X'", fields), [new Ask("days", Required: false)], new Dictionary<string, Expression>(), []),
            },
            Roles = application.Roles.ToDictionary(role => role.Key, role => role.Value with { Workflows = ["clear"] }),
        };
    }

    private async Task<(Records Records, RecordVersion Company)> ReleasedAsync()
    {
        await _opened.ReleaseAsync(_application, new Dictionary<string, string>(), Cancel);
        var records = (await _opened.FitAsync(_application.Name, _ => _application, Cancel)).Records;
        Assert.Equal(1, records.Release);
        return (records, await AddAsync(records));
    }

    private Task ReleaseAsync(int number) => Postgres.RunAsync(_database, $"INSERT INTO slipway.release (application, number, files) VALUES ('companies', {number}, '{{}}')");

    private static Task<RecordVersion> AddAsync(Records records) => records.CreateAsync(_all, "company", Companies.Record(("code", "A1")), Cancel);

    /// <summary>Until somebody waits for what another one holds.</summary>
    private async Task WaitingAsync()
    {
        while ((await Postgres.ReadAsync(_database, "SELECT count(*)::text FROM pg_locks WHERE NOT granted AND pid <> pg_backend_pid()")) is ["0"])
        {
            await Task.Delay(10, Cancel);
        }
    }

    private async Task<Held> HoldAsync(string sql)
    {
        var connection = new NpgsqlConnection(_database);
        await connection.OpenAsync(Cancel);
        var held = new Held(connection);
        await held.RunAsync($"BEGIN; {sql}");
        return held;
    }

    /// <summary>A transaction of somebody else, which stays open until a test ends it.</summary>
    private sealed class Held(NpgsqlConnection connection) : IAsyncDisposable
    {
        public async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Cancel);
        }

        public Task EndAsync(string sql) => RunAsync($"{sql}; COMMIT");

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
