using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>A step that creates another record from the one that it runs on.</summary>
public sealed class IssuingTests : IAsyncLifetime
{
    private static readonly Person _first = Companies.Person("officer");

    private string _database = "";
    private Application _application = null!;
    private Database _opened = null!;
    private Records _records = null!;
    private Person _second = null!;
    private RecordVersion _acme = null!;
    private RecordVersion _bolt = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var folder = Installation.CopyWith(Issuing.Files);
        var (application, _, problems) = ApplicationFolder.Read(folder);
        Directory.Delete(folder, recursive: true);
        Assert.Empty(problems);
        _application = application!;
        _database = await Postgres.NewDatabaseAsync();
        _opened = await Database.OpenAsync(_database, Cancel);
        await Companies.MeetAsync(_database);
        _second = new Person(await _opened.PeopleOf(_application).MeetAsync("issuer", "2", "Somebody else", Cancel), "Somebody else", _first.Roles);
        _records = await _opened.FitAsync(_application, Cancel);
        _acme = await CompanyAsync("A", "Acme", 90);
        _bolt = await CompanyAsync("B", "Bolt", 1);
    }

    public ValueTask DisposeAsync() => _opened.DisposeAsync();

    [Fact]
    public async Task A_step_creates_a_record_with_its_rows_and_what_others_say_and_the_history_of_both_names_it()
    {
        var paper = await ProposedAsync("P1", (_bolt, "7"), (_acme, null));
        var before = Today();

        var issued = await _records.RunAsync(_second, "paper", paper, "issue", Companies.Entered(), Cancel);

        var permit = Assert.Single(await PermitsAsync());
        var days = new[] { before, Today() }.Select(day => (Text(day), Text(day.AddDays(89)))).ToList();
        Assert.Equal(("GP-001", $"{paper.Id}", $"{_acme.Id}", "Acme"), (permit.Title, permit.Values["paper"], permit.Values["company"], permit.Values["companyName"]));
        Assert.Contains((permit.Values["validFrom"], permit.Values["validTo"]), days!);
        Assert.Equal([($"{_bolt.Id}", "Bolt", "7"), ($"{_acme.Id}", "Acme", null)], permit.Rows["parts"].Select(row => (row.Values["company"], row.Values["name"], row.Values["days"])));
        Assert.Equal("P1", permit.References["paper"]);

        Assert.Equal((3, "issued"), (issued.Version, (await FindAsync(issued)).Values["status"]));
        var history = Assert.Single((await _records.HistoryAsync(_second, "permit", permit.Version.Id, cancel: Cancel)).Entries);
        Assert.Equal((1, "Somebody else", "issue", true), (history.Version, history.Person, history.Workflow, history.Added));
        Assert.Equal(new Change(null, permit.Values["validTo"]), history.Fields["validTo"]);
        Assert.Equal([RowWas.Added, RowWas.Added], history.Rows["parts"].Select(row => row.Was));
        Assert.Equal("issue", (await _records.HistoryAsync(_second, "paper", paper.Id, cancel: Cancel)).Entries[0].Workflow);

        static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task What_was_copied_stays_when_the_other_record_is_called_something_else()
    {
        await IssueAsync(await ProposedAsync("P1", (_acme, null)));

        await _records.UpdateAsync(_first, "company", _acme, Companies.Record(("name", "Acme Ltd")), Cancel);

        var permit = Assert.Single(await PermitsAsync());
        Assert.Equal(("Acme", "Acme"), (permit.Values["companyName"], permit.Rows["parts"][0].Values["name"]));
    }

    [Fact]
    public async Task Whoever_proposed_can_neither_issue_nor_send_back()
    {
        var paper = await ProposedAsync("P1", (_acme, null));

        await RefusedAsync(Refusal.NotNow, () => _records.RunAsync(_first, "paper", paper, "issue", Companies.Entered(), Cancel));
        await RefusedAsync(Refusal.NotNow, () => _records.RunAsync(_first, "paper", paper, "send-back", Companies.Entered(("reason", "No")), Cancel));

        Assert.Empty(await PermitsAsync());
        Assert.Empty((await _records.FindAsync(_first, "paper", paper.Id, Cancel)).Workflows);
        Assert.Equal(["issue", "send-back"], (await _records.FindAsync(_second, "paper", paper.Id, Cancel)).Workflows.Order());
    }

    [Fact]
    public async Task Of_many_who_issue_at_once_one_does()
    {
        var paper = await ProposedAsync("P1", (_acme, null));

        var refused = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Xunit.Record.ExceptionAsync(() => IssueAsync(paper)).AsTask()));

        Assert.Single(refused, problem => problem is null);
        Assert.All(refused.OfType<Exception>(), problem => Assert.Equal(Refusal.Changed, Assert.IsType<RefusedRecordException>(problem).Refusal));
        Assert.Single(await PermitsAsync());
    }

    [Fact]
    public async Task A_second_record_that_may_be_there_once_is_refused_and_nothing_of_the_step_is_written()
    {
        var paper = await IssueAsync(await ProposedAsync("P1", (_acme, null)));
        // As if the condition of the step had let it through.
        await Postgres.RunAsync(_database, """UPDATE "app-permits".paper SET status = 'proposed'""");

        await RefusedAsync(Refusal.NotNow, () => IssueAsync(paper));

        Assert.Equal("proposed", (await FindAsync(paper)).Values["status"]);
        Assert.Equal(3, (await _records.HistoryAsync(_first, "paper", paper.Id, cancel: Cancel)).Total);
        // Its number was not used up either.
        await IssueAsync(await ProposedAsync("P2", (_bolt, null)));
        Assert.Equal(["GP-001", "GP-002"], (await PermitsAsync()).Select(permit => permit.Title));
    }

    [Fact]
    public async Task What_is_sent_back_can_be_changed_and_proposed_again_and_the_history_keeps_who_proposed_it()
    {
        var paper = await ProposedAsync("P1", (_acme, null));
        paper = await _records.RunAsync(_second, "paper", paper, "send-back", Companies.Entered(("reason", "Too few")), Cancel);

        var back = await FindAsync(paper);
        Assert.Equal(("submitted", null, "Too few", true), (back.Values["status"], back.Values["proposedBy"], back.Values["reason"], back.MayUpdate));
        Assert.Equal(new Change($"{_first.Id}", null), (await _records.HistoryAsync(_first, "paper", paper.Id, cancel: Cancel)).Entries[0].Fields["proposedBy"]);

        paper = await _records.UpdateAsync(_second, "paper", paper, Companies.Record(("code", "P2")), Cancel);
        paper = await _records.RunAsync(_second, "paper", paper, "propose", Companies.Entered(), Cancel);
        Assert.Equal(("proposed", null), ((await FindAsync(paper)).Values["status"], (await FindAsync(paper)).Values["reason"]));
        // Now the first one is somebody else than who proposed.
        await _records.RunAsync(_first, "paper", paper, "issue", Companies.Entered(), Cancel);
        Assert.Single(await PermitsAsync());
    }

    [Fact]
    public async Task Records_are_listed_in_the_order_of_their_dates()
    {
        await IssueAsync(await ProposedAsync("P1", (_acme, null)));
        await IssueAsync(await ProposedAsync("P2", (_acme, null)));
        await Postgres.RunAsync(_database, """UPDATE "app-permits".permit SET "validTo" = '2026-12-31' WHERE number = 'GP-002'""");

        var listed = (await _records.ListAsync(_first, "permit", new RecordOrder("validTo", false), cancel: Cancel)).Records;

        Assert.Equal(["GP-002", "GP-001"], listed.Select(permit => permit.Values["number"]));
        Assert.Equal("2026-12-31", listed[0].Values["validTo"]);
    }

    private DateOnly Today() => _application.DayOf(DateTimeOffset.UtcNow);

    private Task<RecordVersion> CompanyAsync(string code, string name, int days) =>
        _records.CreateAsync(_first, "company", Companies.Record(("code", code), ("name", name), ("days", $"{days}")), Cancel);

    /// <summary>A paper for the first company that the first person has proposed, with a row for each of these.</summary>
    private async Task<RecordVersion> ProposedAsync(string code, params (RecordVersion Company, string? Days)[] lines)
    {
        var made = await _records.CreateAsync(_first, "paper", new EnteredRecord(
            Companies.Entered(("code", code), ("company", $"{_acme.Id}")),
            new Dictionary<string, IReadOnlyList<EnteredRow>> { ["lines"] = [.. lines.Select(line => new EnteredRow(Companies.Entered(("company", $"{line.Company.Id}"), ("days", line.Days))))] }), Cancel);
        return await _records.RunAsync(_first, "paper", made, "propose", Companies.Entered(), Cancel);
    }

    private Task<RecordVersion> IssueAsync(RecordVersion paper) => _records.RunAsync(_second, "paper", paper, "issue", Companies.Entered(), Cancel);

    private Task<FullRecord> FindAsync(RecordVersion paper) => _records.FindAsync(_first, "paper", paper.Id, Cancel);

    /// <returns>All permits in the order of their numbers.</returns>
    private async Task<List<FullRecord>> PermitsAsync()
    {
        var permits = new List<FullRecord>();
        foreach (var permit in (await _records.ListAsync(_first, "permit", cancel: Cancel)).Records)
        {
            permits.Add(await _records.FindAsync(_first, "permit", permit.Version.Id, Cancel));
        }

        return permits;
    }

    private static async Task RefusedAsync(Refusal refusal, Func<Task> act) => Assert.Equal(refusal, (await Assert.ThrowsAsync<RefusedRecordException>(act)).Refusal);
}
