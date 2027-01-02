using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>Two people who decide on a paper one after the other, each in a browser of their own.</summary>
public sealed class IssuingTests : IAsyncLifetime
{
    private const string Papers = "/apps/permits/office/paper";

    private Installation _slipway = null!;
    private string _paper = "";

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartAsync(changes: Issuing.Files);
        await _slipway.RunSqlAsync(
            """
            INSERT INTO "app-permits".company (_id, _version, code, name, days) VALUES (gen_random_uuid(), 1, 'A', 'Acme', 90);
            INSERT INTO "app-permits".paper (_id, _version, code, company, status) SELECT gen_random_uuid(), 1, 'P1', _id, 'submitted' FROM "app-permits".company;
            INSERT INTO "app-permits"."paper.lines" (_id, _record, _position, company, days, remark)
              SELECT gen_random_uuid(), paper._id, 0, company, 7, E'One\nTwo' FROM "app-permits".paper
            """);
        _paper = Assert.Single(await _slipway.ReadSqlAsync("""SELECT _id::text FROM "app-permits".paper"""));
    }

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task A_second_person_sends_a_paper_back_and_later_issues_the_permit()
    {
        await using var keeper = await OpenPage.WithRoleAsync(_slipway, "programme-keeper");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await keeper.Page.GotoAsync($"{Papers}/{_paper}");
        // A text of a row keeps its lines too.
        Assert.Equal("One\nTwo", await keeper.Page.GetByRole(AriaRole.Cell, new() { Name = "One Two", Exact = true }).InnerTextAsync());
        await RunAsync(keeper, "Propose");
        await Expect(keeper.Button("Issue")).ToBeHiddenAsync();
        await Expect(keeper.Button("Send back")).ToBeHiddenAsync();

        await officer.Page.GotoAsync($"{Papers}/{_paper}");
        await officer.Button("Send back").ClickAsync();
        await officer.Dialog.GetByLabel("Reason").FillAsync("Too few");
        await In(officer.Dialog, "Send back").ClickAsync();
        await Expect(officer.Row("Proposed → Submitted")).ToContainTextAsync("Proposed by: programme-keeper → empty");

        await keeper.Page.ReloadAsync();
        // The history has it too, with more around it.
        await Expect(keeper.Page.GetByText("Too few", new() { Exact = true })).ToBeVisibleAsync();
        await RunAsync(keeper, "Propose");
        await officer.Page.ReloadAsync();
        await RunAsync(officer, "Issue");
        await Expect(officer.Page.GetByText("Proposed → Issued")).ToBeVisibleAsync();
        await _slipway.RunSqlAsync("""UPDATE "app-permits".permit SET "validFrom" = '2027-01-01', "validTo" = '2027-03-31'""");

        await officer.Page.GetByRole(AriaRole.Link, new() { Name = "Permits", Exact = true }).ClickAsync();
        await Expect(officer.Page.Locator("tbody tr[data-row-key] td")).ToHaveTextAsync(["GP-001", "Acme", "Mar 31, 2027"]);
        await officer.Page.GetByRole(AriaRole.Link, new() { Name = "GP-001", Exact = true }).ClickAsync();
        await Expect(officer.Page.GetByText("Jan 1, 2027", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(officer.Page.GetByRole(AriaRole.Table, new() { Name = "Parts" }).GetByRole(AriaRole.Cell)).ToHaveTextAsync(["A", "Acme", "7"]);
        // Its history begins with the step that made it, and nobody is offered to change it.
        await Expect(officer.Row("Name when issued: Acme").GetByText("Issue", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(officer.Page.GetByRole(AriaRole.Link, new() { Name = "Change", Exact = true })).ToBeHiddenAsync();
        keeper.HasNoComplaints();
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task What_waits_for_somebody_is_in_a_list_until_its_step_is_done()
    {
        await using var keeper = await OpenPage.WithRoleAsync(_slipway, "programme-keeper");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await ShowsAsync(keeper, "To propose", "P1");
        await ShowsAsync(keeper, "To decide");
        // A new one is added among all.
        var add = keeper.Page.GetByRole(AriaRole.Link, new() { Name = "Add", Exact = true });
        await Expect(add).ToBeHiddenAsync();
        await ShowsAsync(keeper, "Papers", "P1");
        await Expect(add).ToBeVisibleAsync();

        await ShowsAsync(keeper, "To propose", "P1");
        await keeper.Page.GetByRole(AriaRole.Link, new() { Name = "P1", Exact = true }).ClickAsync();
        await RunAsync(keeper, "Propose");
        // It is in none of the lists for long, so it counts as one of all.
        await Expect(keeper.Page.GetByRole(AriaRole.Menuitem).And(keeper.Page.Locator(".ant-menu-item-selected"))).ToHaveTextAsync("Papers");
        await ShowsAsync(keeper, "To propose");
        await ShowsAsync(keeper, "To decide");

        await ShowsAsync(officer, "To decide", "P1");
        await officer.Page.GetByRole(AriaRole.Link, new() { Name = "P1", Exact = true }).ClickAsync();
        await RunAsync(officer, "Issue");
        await ShowsAsync(officer, "To decide");
        await ShowsAsync(officer, "Papers", "P1");
        keeper.HasNoComplaints();
        officer.HasNoComplaints();
    }

    /// <summary>Goes to a list by the menu, and looks at which papers it has.</summary>
    private static async Task ShowsAsync(OpenPage page, string list, params string[] codes)
    {
        await page.Page.GotoAsync("/apps/permits/office");
        await page.Page.GetByRole(AriaRole.Link, new() { Name = list, Exact = true }).ClickAsync();
        await Expect(page.Page.GetByRole(AriaRole.Heading, new() { Name = list, Exact = true })).ToBeVisibleAsync();
        await Expect(page.Page.Locator(codes.Length == 0 ? ".ant-empty" : "tbody tr[data-row-key]").First).ToBeVisibleAsync();
        await Expect(page.Page.Locator("tbody tr[data-row-key] td:first-child")).ToHaveTextAsync(codes);
    }

    [Fact]
    public async Task Whoever_changes_what_somebody_else_has_decided_on_is_told_that_it_is_too_late()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Page.GotoAsync($"{Papers}/{_paper}/change");
        await officer.Page.GetByLabel("Code").FillAsync("P2");
        await _slipway.RunSqlAsync("""UPDATE "app-permits".paper SET status = 'proposed', _version = 2""");

        await officer.Button("Save").ClickAsync();

        await Expect(officer.Page.GetByRole(AriaRole.Alert).First).ToHaveTextAsync("This cannot be done now, since the record has changed. Load the page again to see it.");
        await Expect(officer.Page.GetByText("You entered: P2")).ToBeVisibleAsync();
    }

    private static async Task RunAsync(OpenPage page, string step)
    {
        await page.Button(step).ClickAsync();
        await In(page.Dialog, step).ClickAsync();
        await Expect(page.Dialog).ToBeHiddenAsync();
        await Expect(page.Button(step)).ToBeHiddenAsync();
    }

    private static ILocator In(ILocator dialog, string button) => dialog.GetByRole(AriaRole.Button, new() { Name = button, Exact = true });
}
