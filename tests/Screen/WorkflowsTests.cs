using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>The steps of a record, on its page.</summary>
public sealed class WorkflowsTests : IAsyncLifetime
{
    private Installation _slipway = null!;
    private Guid _permit;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Steps.StartAsync();
        _permit = await Steps.AddAsync(_slipway);
    }

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task An_officer_proposes_a_permit_and_then_refuses_it_with_a_reason()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await Expect(officer.Page.GetByRole(AriaRole.Columnheader)).ToHaveTextAsync(["Status", "Code"]);
        await officer.Page.GetByRole(AriaRole.Link, new() { Name = "Submitted" }).ClickAsync();
        await Expect(Change(officer)).ToBeVisibleAsync();

        await officer.Button("Propose").ClickAsync();
        await In(officer.Dialog, "Propose").ClickAsync();
        await Expect(officer.Page.GetByText("Submitted → Proposed")).ToBeVisibleAsync();
        await Expect(Change(officer)).ToBeHiddenAsync();
        await Expect(officer.Button("Propose")).ToBeHiddenAsync();

        await officer.Button("Refuse").ClickAsync();
        await officer.Dialog.GetByLabel("Reason").FillAsync("Not enough.");
        await officer.Dialog.GetByLabel("Reason").PressAsync("Enter");
        await officer.Dialog.GetByLabel("Reason").PressSequentiallyAsync("Sorry.");
        await In(officer.Dialog, "Refuse").ClickAsync();

        await Expect(officer.Dialog).ToBeHiddenAsync();
        var reason = officer.Page.GetByRole(AriaRole.Cell).Filter(new() { HasText = "Sorry." }).First;
        Assert.Contains("Not enough.\nSorry.", await reason.InnerTextAsync(), StringComparison.Ordinal);
        await Expect(officer.Row("Proposed → Refused").GetByText("Refuse", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(officer.Button("Refuse")).ToBeHiddenAsync();
        await Expect(officer.Page.GetByRole(AriaRole.Textbox)).ToHaveCountAsync(0);
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task Whoever_enters_nothing_or_comes_too_late_is_told_and_keeps_what_they_entered()
    {
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");
        await officer.Page.GotoAsync($"/apps/permits/office/permit/{_permit}");
        await officer.Button("Refuse").ClickAsync();
        await In(officer.Dialog, "Refuse").ClickAsync();
        await Expect(officer.Dialog.GetByLabel("Reason")).ToHaveAccessibleDescriptionAsync("Enter something here.");
        await officer.Dialog.GetByLabel("Reason").FillAsync("No");
        await _slipway.RunSqlAsync("""UPDATE "app-permits".permit SET _version = 2, status = 'refused', reason = 'Never'""");

        await In(officer.Dialog, "Refuse").ClickAsync();

        await Expect(officer.Dialog.GetByRole(AriaRole.Alert)).ToHaveTextAsync("This cannot be done now, since the record has changed. Load the page again to see it.");
        await Expect(officer.Dialog.GetByLabel("Reason")).ToHaveValueAsync("No");
        Assert.Equal(["Never"], await _slipway.ReadSqlAsync("""SELECT reason FROM "app-permits".permit"""));
    }

    [Fact]
    public async Task A_record_that_cannot_be_updated_now_has_no_form_for_that()
    {
        await _slipway.RunSqlAsync("""UPDATE "app-permits".permit SET status = 'refused'""");
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer");

        await officer.Page.GotoAsync($"/apps/permits/office/permit/{_permit}/change");

        // It looks like the one that the server says: a title, and a button that leads on.
        await Expect(officer.Page.GetByRole(AriaRole.Heading, new() { Name = "There is no such page, or it is not for you." })).ToHaveCSSAsync("font-size", "20px");
        await Expect(officer.Page.GetByRole(AriaRole.Link, new() { Name = "Go to the first page" })).ToHaveCSSAsync("border-top-style", "solid");
    }

    private static ILocator Change(OpenPage of) => of.Page.GetByRole(AriaRole.Link, new() { Name = "Change", Exact = true });

    private static ILocator In(ILocator dialog, string button) => dialog.GetByRole(AriaRole.Button, new() { Name = button, Exact = true });
}
