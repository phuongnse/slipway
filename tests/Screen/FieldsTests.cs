using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>What people see of the fields that are no texts.</summary>
public sealed class FieldsTests : IAsyncLifetime
{
    private Installation _slipway = null!;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync(changes: ("entities/company.json",
        """
        { "label": { "vi": "A", "en": "A" }, "fields": [
          { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true },
          { "name": "direction", "label": { "vi": "Chiều", "en": "Direction" }, "type": "choice", "required": true, "choices": [
            { "name": "import", "label": { "vi": "Nhập khẩu", "en": "Import" } }, { "name": "export", "label": { "vi": "Xuất khẩu", "en": "Export" } }] },
          { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": 1, "max": 3650 },
          { "name": "size", "label": { "vi": "Cỡ", "en": "Size" }, "type": "choice", "choices": [{ "name": "small", "label": { "vi": "Nhỏ", "en": "Small" } }] }] }
        """));

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task A_number_and_a_choice_are_entered_and_shown()
    {
        await using var keeper = await OpenAsync();
        await OpenFormAsync(keeper, "Add");

        await ChooseAsync(keeper, "Direction", "Export");
        await keeper.SaveAsync(("Name", "First"), ("Days", "1234"));

        await Expect(keeper.Dialog).ToBeHiddenAsync();
        await Expect(Cells(keeper)).ToHaveTextAsync(["First", "Export", "1,234", "", "Change"]);
        await Expect(Cells(keeper).Nth(2)).ToHaveCSSAsync("text-align", "end");
        keeper.HasNoComplaints();
    }

    [Fact]
    public async Task What_is_wrong_with_a_number_or_a_choice_stands_under_its_field()
    {
        await using var keeper = await OpenAsync();
        await OpenFormAsync(keeper, "Add");
        var direction = keeper.Dialog.GetByLabel("Direction");
        var days = keeper.Dialog.GetByLabel("Days");
        await Expect(direction).ToHaveAttributeAsync("aria-required", "true");
        await Expect(days).ToHaveAttributeAsync("inputmode", "numeric");

        await keeper.SaveAsync(("Name", "First"), ("Days", "1.5"));
        await Expect(direction).ToHaveAccessibleDescriptionAsync("Choose one.");
        await Expect(direction).ToBeFocusedAsync();
        await Expect(days).ToHaveAccessibleDescriptionAsync("Enter a whole number, such as 90.");

        await ChooseAsync(keeper, "Direction", "Export");
        await Expect(direction).ToHaveAccessibleDescriptionAsync("");
        await keeper.SaveAsync(("Days", "4000"));
        await Expect(days).ToHaveAccessibleDescriptionAsync("Enter a number from 1 to 3650.");

        await keeper.SaveAsync(("Days", "3650"));
        await Expect(keeper.Dialog).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Numbers_and_choices_are_shown_as_the_language_of_the_browser_has_them()
    {
        await _slipway.RunSqlAsync(Company("import", 1234));
        await using var officer = await OpenPage.WithRoleAsync(_slipway, "officer", "vi-VN");

        await Expect(Cells(officer)).ToHaveTextAsync(["First", "Nhập khẩu", "1.234", "Nhỏ"]);
    }

    [Fact]
    public async Task A_choice_that_is_not_required_can_be_taken_away()
    {
        await _slipway.RunSqlAsync(Company("import", 7));
        await using var keeper = await OpenAsync();
        await OpenFormAsync(keeper, "Change");
        await Expect(keeper.Dialog.GetByTitle("Small")).ToBeVisibleAsync();

        await keeper.Dialog.GetByLabel("Size").HoverAsync(new() { Force = true });
        await keeper.Dialog.Locator(".ant-select-clear").ClickAsync();
        await keeper.SaveAsync();

        await Expect(keeper.Dialog).ToBeHiddenAsync();
        await Expect(Cells(keeper)).ToHaveTextAsync(["First", "Import", "7", "", "Change"]);
    }

    [Fact]
    public async Task What_somebody_chose_while_another_saved_is_told_by_its_label()
    {
        await _slipway.RunSqlAsync(Company("import", 7));
        await using var keeper = await OpenAsync();
        await OpenFormAsync(keeper, "Change");
        await ChooseAsync(keeper, "Direction", "Export");
        await _slipway.RunSqlAsync("""UPDATE "app-permits".company SET days = 8, _version = 2""");

        await keeper.SaveAsync();

        await Expect(keeper.Dialog.GetByText("You entered: Export")).ToBeVisibleAsync();
        await Expect(keeper.Dialog.GetByTitle("Import")).ToBeVisibleAsync();
        await Expect(keeper.Dialog.GetByLabel("Days")).ToHaveValueAsync("8");
    }

    private Task<OpenPage> OpenAsync() => OpenPage.WithRoleAsync(_slipway, "programme-keeper");

    /// <summary>Opens the form and waits until it takes the focus, which would close a list that is open already.</summary>
    private static async Task OpenFormAsync(OpenPage page, string button)
    {
        await page.Button(button).ClickAsync();
        await Expect(page.Dialog.GetByLabel("Name")).ToBeFocusedAsync();
    }

    private static async Task ChooseAsync(OpenPage page, string field, string choice)
    {
        await page.Dialog.GetByLabel(field).ClickAsync(new() { Force = true });
        // The list lies outside of the form.
        await page.Page.Locator(".ant-select-dropdown").GetByTitle(choice, new() { Exact = true }).ClickAsync();
    }

    private static ILocator Cells(OpenPage page) => page.Page.Locator("tbody tr[data-row-key] td");

    private static string Company(string direction, int days) =>
        $"""INSERT INTO "app-permits".company VALUES (gen_random_uuid(), 1, 'First', '{direction}', {days}, 'small');""";
}
