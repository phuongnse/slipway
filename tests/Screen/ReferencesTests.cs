using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>What people see of records that refer to others and that get a number.</summary>
public sealed class ReferencesTests : IAsyncLifetime
{
    private Installation _slipway = null!;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartAsync(changes:
        [
            ("entities/company.json",
                """
                { "label": { "vi": "A", "en": "A" }, "shownBy": ["code", "name"], "fields": [
                  { "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text", "required": true },
                  { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text" }] }
                """),
            ("entities/permit.json",
                """
                { "label": { "vi": "Giấy phép", "en": "Permit" }, "fields": [
                  { "name": "number", "label": { "vi": "Số", "en": "Number" }, "type": "autoNumber", "format": "GP-{000}" },
                  { "name": "holder", "label": { "vi": "Của", "en": "Holder" }, "type": "reference", "to": "company", "required": true },
                  { "name": "agent", "label": { "vi": "Đại lý", "en": "Agent" }, "type": "reference", "to": "company" }] }
                """),
            ("pages/companies.json", """{ "label": { "vi": "A", "en": "A" }, "content": [{ "show": "table", "of": "permit", "actions": ["create", "update"] }] }"""),
            ("roles/officer.json", """{ "records": [{ "entity": "permit", "may": ["read", "create", "update"] }, { "entity": "company", "may": ["read"] }] }"""),
        ]);
        // More than a search gives, so that Last Ltd is there only for whoever searches for it.
        await _slipway.RunSqlAsync(
            """
            INSERT INTO "app-permits".company SELECT gen_random_uuid(), 1, 'C' || lpad(n::text, 3, '0'), 'Company ' || n FROM generate_series(1, 40) n;
            INSERT INTO "app-permits".company VALUES (gen_random_uuid(), 1, 'Z99', 'Last Ltd');
            """);
    }

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task A_record_is_found_by_typing_and_the_new_one_gets_a_number()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Button("Add").ClickAsync();
        await Expect(officer.Dialog.GetByText("Number")).ToHaveCountAsync(0);

        // At every moment, since the name comes from elsewhere while the list is open than after that.
        await officer.Page.EvaluateAsync(
            """
            window.most = 0
            const count = () => { window.most = Math.max(window.most, document.querySelectorAll('[role=dialog] [title="Z99 · Last Ltd"]').length) }
            new MutationObserver(count).observe(document.body, { subtree: true, childList: true, attributes: true })
            """);
        await ChooseAsync(officer, "Holder", "last z9", "Z99 · Last Ltd");
        await Expect(officer.Dialog.GetByTitle("Z99 · Last Ltd")).ToBeVisibleAsync();
        Assert.Equal(1, await officer.Page.EvaluateAsync<int>("window.most"));
        await officer.SaveAsync();

        await Expect(officer.Dialog).ToBeHiddenAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["GP-001", "Z99 · Last Ltd", "", "Change"]);
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task A_reference_is_told_to_be_missing_and_one_that_is_not_required_can_be_taken_away()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Button("Add").ClickAsync();
        await ChooseAsync(officer, "Agent", "C007", "C007 · Company 7");
        await officer.SaveAsync();
        await Expect(officer.Dialog.GetByLabel("Holder")).ToHaveAccessibleDescriptionAsync("Choose one.");

        await ChooseAsync(officer, "Holder", "nobody", null);
        await ChooseAsync(officer, "Holder", "C008", "C008 · Company 8");
        await officer.Select("Agent").HoverAsync();
        await officer.Dialog.Locator(".ant-select-clear").ClickAsync();
        await officer.SaveAsync();

        await Expect(officer.Dialog).ToBeHiddenAsync();
        await Expect(Cells(officer)).ToHaveTextAsync(["GP-001", "C008 · Company 8", "", "Change"]);
    }

    [Fact]
    public async Task What_somebody_chose_while_another_saved_is_told_as_people_see_it()
    {
        await _slipway.RunSqlAsync("""INSERT INTO "app-permits".permit SELECT gen_random_uuid(), 1, 'GP-001', _id FROM "app-permits".company WHERE code = 'C001'""");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Button("Change").ClickAsync();
        await Expect(officer.Dialog.GetByTitle("C001 · Company 1")).ToBeVisibleAsync();
        await ChooseAsync(officer, "Holder", "C002", "C002 · Company 2");
        await _slipway.RunSqlAsync("""UPDATE "app-permits".permit SET holder = (SELECT _id FROM "app-permits".company WHERE code = 'C003'), _version = 2""");

        await officer.SaveAsync();

        await Expect(officer.Dialog.GetByText("You entered: C002 · Company 2")).ToBeVisibleAsync();
        await Expect(officer.Dialog.GetByTitle("C003 · Company 3")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task An_answer_that_comes_late_does_not_take_the_place_of_a_newer_one()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        var held = new TaskCompletionSource<IRoute>();
        await officer.Page.RouteAsync("**/choices?search=C001", route =>
        {
            held.SetResult(route);
            return Task.CompletedTask;
        });
        await officer.Button("Add").ClickAsync();
        var holder = officer.Dialog.GetByLabel("Holder");
        await holder.FillAsync("C001");
        var late = await held.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await holder.FillAsync("Z99");
        await Expect(Offered(officer)).ToHaveTextAsync(["Z99 · Last Ltd"]);
        var answered = officer.Page.WaitForResponseAsync("**/choices?search=C001");
        await late.ContinueAsync();
        await (await answered).FinishedAsync();

        await Expect(Offered(officer)).ToHaveTextAsync(["Z99 · Last Ltd"]);
    }

    [Fact]
    public async Task What_was_found_for_other_letters_cannot_be_chosen()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        var held = new TaskCompletionSource<IRoute>();
        await officer.Page.RouteAsync("**/choices?search=Z99", route =>
        {
            held.SetResult(route);
            return Task.CompletedTask;
        });
        await officer.Button("Add").ClickAsync();
        var holder = officer.Dialog.GetByLabel("Holder");
        await holder.ClickAsync();
        await Expect(Offered(officer).First).ToHaveTextAsync("C001 · Company 1");
        await holder.FillAsync("Z99");
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await holder.PressAsync("Enter");
        await officer.SaveAsync();

        await Expect(holder).ToHaveAccessibleDescriptionAsync("Choose one.");
    }

    /// <param name="choice">What to choose, or nothing when nothing is to be found.</param>
    private static async Task ChooseAsync(OpenPage page, string field, string search, string? choice)
    {
        await page.Dialog.GetByLabel(field).FillAsync(search);
        if (choice is null)
        {
            await Expect(page.Page.GetByText("Nothing found.")).ToBeVisibleAsync();
            return;
        }

        await Expect(Offered(page)).ToHaveTextAsync([choice]);
        await Offered(page).ClickAsync();
    }

    /// <summary>What can be chosen in the list that is open, which lies outside of the form.</summary>
    private static ILocator Offered(OpenPage page) => page.Page.Locator(".ant-select-dropdown:visible .ant-select-item-option");

    private static ILocator Cells(OpenPage page) => page.Page.Locator("tbody tr[data-row-key] td");
}
