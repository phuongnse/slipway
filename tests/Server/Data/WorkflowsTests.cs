using Slipway.Model;
using Slipway.Model.Expressions;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>
/// The steps that a record takes. A company is new, then proposed by one person, and approved by another one or refused.
/// Only while it is new can it be updated.
/// </summary>
public sealed class WorkflowsTests : IAsyncLifetime
{
    private static readonly Field _status = Companies.Direction with { Name = "status", Required = true, WorkflowOnly = true, Default = "new", Choices = [.. new[] { "new", "proposed", "approved", "refused" }.Select(name => Companies.Direction.Choices[0] with { Name = name })] };
    private static readonly Field _reason = Companies.Name with { Name = "reason", Required = false, MaxLength = 20, Multiline = true, WorkflowOnly = true };
    private static readonly Field _by = Companies.Days with { Name = "by", Type = FieldType.Person, Min = null, Max = null, WorkflowOnly = true };
    private static readonly Application _application = WithSteps(Companies.Code, _status, _reason, _by);

    private static readonly Person _all = Companies.Person("reader", "writer", "decider");

    private string _database = "";
    private Database _opened = null!;
    private Records _records = null!;
    private Person _other = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _other = new Person(await _opened.PeopleOf(_application).MeetAsync("issuer", "2", "Somebody else", Cancel), "Somebody else", _all.Roles);
        _records = await _opened.FitAsync(_application, Cancel);
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task A_step_writes_what_was_entered_and_what_it_says_and_the_history_names_it()
    {
        var made = await AddAsync("A");
        Assert.Equal(("new", null, null, true, "propose refuse"), await StateAsync(made));

        var refused = await RunAsync(made, "refuse", "Not\r\nenough ");

        Assert.Equal(made with { Version = 2 }, refused);
        Assert.Equal(("refused", "Not\nenough", "Somebody", false, ""), await StateAsync(made));
        var history = await _records.HistoryAsync(_all, "company", made.Id, cancel: Cancel);
        Assert.Equal(["refuse", null], history.Entries.Select(entry => entry.Workflow));
        Assert.Equal(new Change("new", "refused"), history.Entries[0].Fields["status"]);
        Assert.Equal("Somebody", history.References[history.Entries[0].Fields["by"].New!]);
        Assert.Equal(new Change(null, "new"), history.Entries[1].Fields["status"]);
    }

    [Fact]
    public async Task A_step_is_for_those_whose_role_has_it_and_for_records_of_its_entity()
    {
        var made = await AddAsync("A");

        foreach (var person in new[] { Companies.Person(), Companies.Person("reader", "writer"), Companies.Person("writer") })
        {
            await RefusedAsync(Refusal.NotAllowed, () => _records.RunAsync(person, "company", made, "refuse", Companies.Entered(("reason", "No")), Cancel));
        }

        await RefusedAsync(Refusal.NotAllowed, () => RunAsync(made, "close", "No"));
        await RefusedAsync(Refusal.NotAllowed, () => _records.RunAsync(_all, "person", made, "refuse", Companies.Entered(("reason", "No")), Cancel));
        await RefusedAsync(Refusal.NotFound, () => RunAsync(made with { Id = Guid.NewGuid() }, "refuse", "No"));
        // Whoever may only read is offered nothing, and whoever may run a step need not be able to update.
        var seen = await _records.FindAsync(Companies.Person("reader"), "company", made.Id, Cancel);
        Assert.Equal((false, 0), (seen.MayUpdate, seen.Workflows.Count));
        await _records.RunAsync(Companies.Person("decider"), "company", made, "refuse", Companies.Entered(("reason", "No")), Cancel);
    }

    [Fact]
    public async Task A_step_is_refused_when_the_record_is_not_ready_for_it_and_nothing_is_written()
    {
        var made = await AddAsync("A");

        await RefusedAsync(Refusal.NotNow, () => RunAsync(made, "approve"));

        Assert.Equal(("new", null, null, true, "propose refuse"), await StateAsync(made));
        Assert.Single((await _records.HistoryAsync(_all, "company", made.Id, cancel: Cancel)).Entries);
    }

    [Fact]
    public async Task A_step_can_be_for_somebody_else_than_who_took_the_last_one()
    {
        var proposed = await RunAsync(await AddAsync("A"), "propose");

        Assert.Equal("refuse", (await StateAsync(proposed)).Steps);
        await RefusedAsync(Refusal.NotNow, () => RunAsync(proposed, "approve"));
        await _records.RunAsync(_other, "company", proposed, "approve", Companies.Entered(), Cancel);

        Assert.Equal(("approved", null, "Somebody else", false, ""), await StateAsync(proposed));
    }

    [Fact]
    public async Task Of_two_who_run_a_step_at_once_one_does()
    {
        var made = await AddAsync("A");

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(number =>
            OutcomeAsync(() => number % 2 == 0 ? RunAsync(made, "refuse", $"{number}") : _records.RunAsync(_other, "company", made, "propose", Companies.Entered(), Cancel))));

        Assert.Single(outcomes, outcome => outcome is null);
        Assert.All(outcomes.OfType<RefusedRecordException>(), refused => Assert.Equal(Refusal.Changed, refused.Refusal));
        Assert.Equal(2, (await _records.HistoryAsync(_all, "company", made.Id, cancel: Cancel)).Total);
    }

    [Fact]
    public async Task What_a_step_asks_for_is_checked_as_everywhere_and_also_has_to_be_there()
    {
        var made = await AddAsync("A");

        Assert.Equal([new FieldProblem("reason", FieldProblemCode.Missing)], await RefusedAsync(Refusal.Values, () => RunAsync(made, "refuse", " ")));
        Assert.Equal([new FieldProblem("reason", FieldProblemCode.TooLong)], await RefusedAsync(Refusal.Values, () => RunAsync(made, "refuse", new string('a', 21))));
        Assert.Equal(
            [new FieldProblem("reason", FieldProblemCode.Missing), new FieldProblem("status", FieldProblemCode.Unknown)],
            await RefusedAsync(Refusal.Values, () => _records.RunAsync(_all, "company", made, "refuse", Companies.Entered(("status", "approved")), Cancel)));
    }

    [Fact]
    public async Task Nobody_enters_what_only_steps_write()
    {
        FieldProblem[] unknown = [new("status", FieldProblemCode.Unknown), new("by", FieldProblemCode.Unknown)];

        Assert.Equal(unknown, await RefusedAsync(Refusal.Values, () => _records.CreateAsync(_all, "company", Companies.Record(("code", "A"), ("status", "approved"), ("by", $"{_all.Id}")), Cancel)));
        var made = await AddAsync("A");
        Assert.Equal(unknown, await RefusedAsync(Refusal.Values, () => _records.UpdateAsync(_all, "company", made, Companies.Record(("status", "approved"), ("by", $"{_all.Id}")), Cancel)));
    }

    [Fact]
    public async Task A_record_is_updated_only_while_its_entity_lets_it_be()
    {
        var made = await _records.UpdateAsync(_all, "company", await AddAsync("A"), Companies.Record(("code", "B")), Cancel);
        await AddAsync("C");
        made = await RunAsync(made, "propose");

        await RefusedAsync(Refusal.NotNow, () => _records.UpdateAsync(_all, "company", made, Companies.Record(("code", "D")), Cancel));

        var listed = (await _records.ListAsync(_all, "company", cancel: Cancel)).Records;
        Assert.Equal([("B", false), ("C", true)], listed.Select(record => (record.Values["code"], record.MayUpdate)));
        Assert.All((await _records.ListAsync(Companies.Person("reader"), "company", cancel: Cancel)).Records, record => Assert.False(record.MayUpdate));
    }

    [Fact]
    public async Task Records_from_before_begin_with_the_default_and_keep_their_history()
    {
        var database = await Postgres.NewDatabaseAsync();
        RecordVersion made;
        await using (var before = await Database.OpenAsync(database, Cancel))
        {
            await Companies.MeetAsync(database);
            made = await (await before.FitAsync(Companies.With(Companies.Code), Cancel)).CreateAsync(_all, "company", Companies.Record(("code", "A")), Cancel);
            // As it was before there were workflows.
            await Postgres.RunAsync(database, "ALTER TABLE slipway.history DROP COLUMN workflow");
        }

        await using var opened = await Database.OpenAsync(database, Cancel);
        var records = await opened.FitAsync(_application, Cancel);
        await records.RunAsync(_all, "company", made, "refuse", Companies.Entered(("reason", "No")), Cancel);

        var history = await records.HistoryAsync(_all, "company", made.Id, cancel: Cancel);
        Assert.Equal(["refuse", null], history.Entries.Select(entry => entry.Workflow));
        Assert.Equal(new Change("new", "refused"), history.Entries[0].Fields["status"]);
        // Nothing but Slipway gives a new record its default, or one that is forgotten would not be noticed.
        Assert.Equal(["0"], await Postgres.ReadAsync(database, "SELECT count(*)::text FROM information_schema.columns WHERE table_schema = 'app-companies' AND column_default IS NOT NULL"));
    }

    /// <summary>Companies with these steps, for whoever is a decider.</summary>
    private static Application WithSteps(params Field[] fields)
    {
        var application = Companies.With(fields);
        var company = application.Entities["company"];
        var names = new Names(fields, "company", _ => null);
        return application with
        {
            Entities = new Dictionary<string, Entity> { ["company"] = company with { SortedBy = ["code"], UpdateWhen = Expression.Condition("status == 'new'", fields) } },
            Workflows = new Dictionary<string, Workflow>
            {
                ["propose"] = Step("status == 'new'", [], "'proposed'"),
                ["approve"] = Step("status == 'proposed' and by != currentUser()", [], "'approved'"),
                ["refuse"] = Step("status == 'new' or status == 'proposed'", [new Ask("reason", true)], "'refused'"),
            },
            Roles = new Dictionary<string, Role>(application.Roles) { ["decider"] = new([new Grant("company", [RecordAction.Read])], ["propose", "approve", "refuse"]) },
        };

        Workflow Step(string requires, Ask[] asks, string status) => new(company.Label, "company", Expression.Condition(requires, fields), asks, new Dictionary<string, Expression>
        {
            ["status"] = Expression.Value(status, names, _status),
            ["by"] = Expression.Value("currentUser()", names, _by),
        }, []);
    }

    private Task<RecordVersion> AddAsync(string code) => _records.CreateAsync(_all, "company", Companies.Record(("code", code)), Cancel);

    private Task<RecordVersion> RunAsync(RecordVersion seen, string workflow, string? reason = null) =>
        _records.RunAsync(_all, "company", seen, workflow, reason is null ? Companies.Entered() : Companies.Entered(("reason", reason)), Cancel);

    /// <returns>What a record shows, and what the first person can do with it now.</returns>
    private async Task<(string? Status, string? Reason, string? By, bool MayUpdate, string Steps)> StateAsync(RecordVersion record)
    {
        var found = await _records.FindAsync(_all, "company", record.Id, Cancel);
        return (found.Values["status"], found.Values["reason"], found.References.GetValueOrDefault("by"), found.MayUpdate, string.Join(' ', found.Workflows));
    }

    private static async Task<IReadOnlyList<FieldProblem>> RefusedAsync(Refusal refusal, Func<Task> act)
    {
        var refused = await Assert.ThrowsAsync<RefusedRecordException>(act);
        Assert.Equal(refusal, refused.Refusal);
        return refused.Problems;
    }

    /// <returns>Why it was refused, or null when it was done.</returns>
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
