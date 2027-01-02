using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>A record with rows, on the page that it has for itself.</summary>
public sealed class RowsTests : IAsyncLifetime
{
    private Installation _slipway = null!;

    public async ValueTask InitializeAsync() => _slipway = await Permits.StartAsync();

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task An_officer_enters_a_permit_with_its_rows_and_changes_it()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await Link(officer, "Add").ClickAsync();
        await Expect(officer.Page.GetByLabel("Note")).ToBeFocusedAsync();

        await ChooseAsync(officer, 1, "C1");
        await officer.Page.GetByLabel("Days, row 1").FillAsync("1500");
        await officer.Button("Add a row").ClickAsync();
        await Expect(officer.Page.GetByLabel("Company, row 2")).ToBeFocusedAsync();
        await ChooseAsync(officer, 2, "C2");
        await officer.Page.GetByLabel("Days, row 2").FillAsync("2");
        await officer.Page.GetByLabel("Days, row 2").PressAsync("Enter");

        await Expect(officer.Page.GetByRole(AriaRole.Heading, new() { Name = "GP-001" })).ToBeVisibleAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["C1", "1,500", "C2", "2"]);
        await Expect(officer.Page).ToHaveTitleAsync("GP-001 · Office");

        await Link(officer, "Change").ClickAsync();
        await officer.Button("Remove, row 1").ClickAsync();
        await Expect(officer.Button("Add a row")).ToBeFocusedAsync();
        await officer.Page.GetByLabel("Days, row 1").FillAsync("20");
        await officer.Button("Save").ClickAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["C2", "20"]);

        // The list leads there too. Going back does not lead to a form that is saved already.
        await Link(officer, "Permits").ClickAsync();
        await Expect(officer.Row("GP-001").GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        await Link(officer, "GP-001").ClickAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["C2", "20"]);
        Assert.Equal(["2"], await _slipway.ReadSqlAsync("SELECT count(*)::text FROM slipway.history"));
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task What_is_wrong_stands_in_its_row_also_when_another_row_goes()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Page.GotoAsync("/apps/permits/office/permit/new");
        await ChooseAsync(officer, 1, "C1");
        await officer.Page.GetByLabel("Days, row 1").FillAsync("1");
        await officer.Button("Add a row").ClickAsync();
        await ChooseAsync(officer, 2, "C1");
        await officer.Page.GetByLabel("Days, row 2").FillAsync("0");

        await officer.Button("Save").ClickAsync();

        await Expect(officer.Page.GetByLabel("Company, row 2")).ToHaveAccessibleDescriptionAsync("Another row has this already.");
        await Expect(officer.Page.GetByLabel("Company, row 2")).ToBeFocusedAsync();
        await Expect(officer.Page.GetByLabel("Days, row 2")).ToHaveAccessibleDescriptionAsync("Enter a number from 1 to 9000.");
        await Expect(officer.Page.GetByLabel("Company, row 1")).ToHaveAccessibleDescriptionAsync("");

        await officer.Button("Remove, row 1").ClickAsync();
        await Expect(officer.Page.GetByLabel("Days, row 1")).ToHaveAccessibleDescriptionAsync("Enter a number from 1 to 9000.");
        await officer.Page.GetByLabel("Days, row 1").FillAsync("5");
        await Expect(officer.Page.GetByLabel("Days, row 1")).ToHaveAccessibleDescriptionAsync("");
        await officer.Button("Remove, row 1").ClickAsync();
        await officer.Button("Save").ClickAsync();
        await Expect(officer.Page.GetByText("Add at least one row.")).ToBeVisibleAsync();
        await officer.Button("Add a row").ClickAsync();
        await Expect(officer.Page.GetByText("Add at least one row.")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Of_two_people_who_change_rows_neither_loses_what_they_did()
    {
        var permit = await Permits.AddAsync(_slipway, "C1", "C2", "C3", "C4");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Page.GotoAsync($"/apps/permits/office/permit/{permit}/change");
        // Here: 10 days for C1, no C2, 30 for C3, and 50 for C5, which is new.
        await officer.Page.GetByLabel("Days, row 1").FillAsync("10");
        await officer.Page.GetByLabel("Days, row 3").FillAsync("30");
        await officer.Button("Remove, row 2").ClickAsync();
        await officer.Button("Add a row").ClickAsync();
        await ChooseAsync(officer, 4, "C5");
        await officer.Page.GetByLabel("Days, row 4").FillAsync("50");
        // Meanwhile: 11 days for C1, no C3 and no C4.
        await _slipway.RunSqlAsync(
            """
            UPDATE "app-permits"."permit.lines" SET days = 11 WHERE _position = 0;
            DELETE FROM "app-permits"."permit.lines" WHERE _position IN (2, 3);
            UPDATE "app-permits".permit SET _version = 2;
            """);

        await officer.Button("Save").ClickAsync();

        await Expect(officer.Page.GetByRole(AriaRole.Alert).First).ToContainTextAsync("Somebody else changed this");
        await Expect(officer.Page.GetByLabel("Days, row 1")).ToHaveValueAsync("11");
        await Expect(officer.Page.GetByLabel("Days, row 1")).ToHaveAccessibleDescriptionAsync("You entered: 10");
        await Expect(officer.Page.GetByLabel("Company, row 2")).ToHaveAccessibleDescriptionAsync("You removed this row.");
        await Expect(officer.Page.GetByLabel("Days, row 2")).ToHaveValueAsync("2");
        // They stand in the order in which they were entered here.
        await Expect(officer.Page.GetByLabel("Company, row 3")).ToHaveAccessibleDescriptionAsync("Somebody else removed this row, which you changed.");
        await Expect(officer.Page.GetByLabel("Days, row 3")).ToHaveValueAsync("30");
        await Expect(officer.Page.GetByLabel("Days, row 4")).ToHaveValueAsync("50");
        await Expect(officer.Page.GetByLabel("Days, row 5")).ToHaveCountAsync(0);
        await Expect(Cells(officer).Locator(".ant-select-content")).ToHaveTextAsync(["C1", "C2", "C3", "C5"]);

        await officer.Button("Save").ClickAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["C1", "11", "C2", "2", "C3", "30", "C5", "50"]);
    }

    [Fact]
    public async Task The_page_of_a_record_tells_who_changed_what_and_when()
    {
        var permit = await Permits.AddAsync(_slipway, "C1", "C2");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Page.GotoAsync($"/apps/permits/office/permit/{permit}/change");
        await officer.Page.GetByLabel("Note").FillAsync("Urgent");
        await officer.Page.GetByLabel("Days, row 1").FillAsync("1500");
        await officer.Button("Remove, row 2").ClickAsync();
        await officer.Button("Save").ClickAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["C1", "1,500"]);

        // It is the next day already in the time zone of the application, which is not that of the browser.
        await _slipway.RunSqlAsync("UPDATE slipway.history SET at = '2026-03-01T20:30:00Z'");
        await officer.Page.ReloadAsync();

        var cells = Cells(officer, "History");
        await Expect(cells.Nth(0)).ToContainTextAsync("Mar 2, 2026, 3:30");
        await Expect(cells.Nth(1)).ToHaveTextAsync("officer");
        await Expect(cells.Nth(2)).ToHaveTextAsync("Note: empty → UrgentLines, row changed: Company: C1 · Days: 1 → 1,500Lines, row removed: Company: C2 · Days: 2");
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task A_long_history_comes_in_pages()
    {
        var permit = await Permits.AddAsync(_slipway, "C1");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await _slipway.RunSqlAsync(
            $$"""
            INSERT INTO slipway.history (record, version, application, entity, person, changes)
            SELECT '{{permit}}', n, 'permits', 'permit', person.id, jsonb_build_object('note', jsonb_build_object('old', NULL, 'new', 'Note ' || n)) FROM slipway.person, generate_series(1, 21) n
            """);
        await officer.Page.GotoAsync($"/apps/permits/office/permit/{permit}");

        await Expect(Cells(officer, "History").Nth(2)).ToHaveTextAsync("Note: empty → Note 21");
        await officer.Page.GetByTitle("2", new() { Exact = true }).ClickAsync();

        await Expect(Cells(officer, "History").Nth(2)).ToHaveTextAsync("AddedNote: Note 1");
        await Expect(Cells(officer, "History")).ToHaveCountAsync(3);
    }

    [Fact]
    public async Task Only_a_column_that_a_list_can_be_sorted_by_offers_that()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        var number = officer.Page.GetByRole(AriaRole.Columnheader, new() { Name = "Number" });
        await Expect(number).ToHaveAttributeAsync("aria-sort", "ascending");

        await officer.Page.GetByRole(AriaRole.Columnheader, new() { Name = "Note" }).ClickAsync();
        await Expect(number).ToHaveAttributeAsync("aria-sort", "ascending");

        await number.ClickAsync();
        await Expect(number).ToHaveAttributeAsync("aria-sort", "descending");
    }

    [Fact]
    public async Task Whoever_leaves_with_something_entered_is_asked_first()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Page.GotoAsync("/apps/permits/office/permit/new");
        var asked = 0;
        officer.Page.Dialog += async (_, dialog) =>
        {
            asked++;
            await dialog.DismissAsync();
        };

        // The first leaves at once, since nothing is entered yet.
        await Link(officer, "Cancel").ClickAsync();
        await Link(officer, "Add").ClickAsync();
        await officer.Page.GetByLabel("Note").FillAsync("Something");
        Assert.Equal(0, asked);
        await Link(officer, "Cancel").ClickAsync();

        await Expect(officer.Page.GetByLabel("Note")).ToHaveValueAsync("Something");
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Whoever_may_only_look_at_permits_finds_no_way_to_change_one()
    {
        var permit = await Permits.AddAsync(_slipway, "C1");
        await using var keeper = await OpenPage.WithRoleAsync(_slipway, "programme-keeper");
        await Expect(Link(keeper, "Add")).ToHaveCountAsync(0);
        await Link(keeper, "GP-001").ClickAsync();
        await Expect(Cells(keeper)).ToHaveTextAsync(["C1", "1"]);
        await Expect(Link(keeper, "Change")).ToHaveCountAsync(0);

        foreach (var address in (string[])["new", $"{permit}/change"])
        {
            await keeper.Page.GotoAsync($"/apps/permits/office/permit/{address}");
            await Expect(keeper.Page.GetByText("There is no such page, or it is not for you.")).ToBeVisibleAsync();
        }
    }

    private static ILocator Link(OpenPage page, string name) => page.Page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

    private static async Task ChooseAsync(OpenPage page, int row, string company)
    {
        await page.Page.GetByLabel($"Company, row {row}").FillAsync(company);
        var offered = page.Page.Locator(".ant-select-dropdown:visible .ant-select-item-option");
        await Expect(offered).ToHaveTextAsync([company]);
        await offered.ClickAsync();
        // It closes slowly, and would be taken for the list of the next row.
        await Expect(offered).ToHaveCountAsync(0);
    }

    private static ILocator Cells(OpenPage page, string table = "Lines") =>
        page.Page.GetByRole(AriaRole.Table, new() { Name = table, Exact = true }).Locator("tbody tr[data-row-key] td");
}
