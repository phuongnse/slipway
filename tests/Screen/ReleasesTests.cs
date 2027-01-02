using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

public class ReleasesTests
{
    private const string Changed = "The application has changed. Load the page again to go on.";

    [Fact]
    public async Task Whoever_has_a_form_open_while_a_release_comes_is_told_and_can_copy_what_they_entered()
    {
        await using var slipway = await Installation.StartAsync();
        await using var keeper = await OpenPage.WithRoleAsync(slipway, "programme-keeper");
        await keeper.Button("Add").ClickAsync();
        await slipway.ChangeAsync(("entities/company.json",
            """
            { "label": { "vi": "Doanh nghiệp", "en": "Company" }, "fields": [
              { "name": "code", "label": { "vi": "Mã số", "en": "Code" }, "type": "text", "required": true },
              { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text" },
              { "name": "phone", "label": { "vi": "Điện thoại", "en": "Phone" }, "type": "text", "required": true }] }
            """));

        await keeper.SaveAsync(("Code", "A1"), ("Name", "First"));

        var told = keeper.Dialog.GetByRole(AriaRole.Alert);
        await Expect(told).ToContainTextAsync(Changed);
        await Expect(told).ToContainTextAsync("What you have entered here is not kept.");
        await Expect(keeper.Dialog.GetByLabel("Name")).ToHaveValueAsync("First");

        await told.GetByRole(AriaRole.Button, new() { Name = "Load the page again" }).ClickAsync();
        await keeper.Button("Add").ClickAsync();
        await keeper.SaveAsync(("Code", "A1"), ("Name", "First"), ("Phone", "123"));
        await Expect(keeper.Row("A1")).ToContainTextAsync("123");
    }

    [Fact]
    public async Task Whoever_sorts_a_list_from_the_release_before_is_led_to_the_new_one()
    {
        await using var slipway = await Installation.StartAsync();
        await using var keeper = await OpenPage.WithRoleAsync(slipway, "programme-keeper");
        await Expect(keeper.Page.GetByRole(AriaRole.Columnheader, new() { Name = "Name" })).ToBeVisibleAsync();
        await slipway.ChangeAsync(("sites/office.json", """{ "label": { "vi": "Mới", "en": "New office" }, "signIn": "officers", "pages": ["companies"] }"""));

        await keeper.Page.GetByRole(AriaRole.Columnheader, new() { Name = "Name" }).ClickAsync();

        await Expect(keeper.Page.GetByRole(AriaRole.Alert)).ToContainTextAsync(Changed);
        await keeper.Button("Load the page again").ClickAsync();
        await Expect(keeper.Page.GetByText("New office")).ToBeVisibleAsync();
    }
}
