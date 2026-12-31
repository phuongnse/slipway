using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

public sealed class CompaniesTests : IAsyncLifetime
{
    private Installation _slipway = null!;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync();

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task The_programme_keeper_adds_and_changes_a_company()
    {
        await using var keeper = await OpenAsync("programme-keeper");

        await keeper.Button("Add").ClickAsync();
        await Expect(keeper.Dialog.GetByLabel("Code")).ToBeFocusedAsync();
        await keeper.SaveAsync(("Code", "A1"), ("Name", "First"));
        await Expect(keeper.Dialog).ToBeHiddenAsync();
        await Expect(keeper.Row("A1")).ToContainTextAsync("First");

        await keeper.Row("A1").GetByRole(AriaRole.Button).ClickAsync();
        await Expect(keeper.Dialog.GetByLabel("Name")).ToHaveValueAsync("First");
        await keeper.Dialog.GetByLabel("Name").FillAsync("Second");
        await keeper.Dialog.GetByLabel("Name").PressAsync("Enter");
        await Expect(keeper.Dialog).ToBeHiddenAsync();
        await Expect(keeper.Row("A1")).ToContainTextAsync("Second");
        keeper.HasNoComplaints();
    }

    [Fact]
    public async Task Who_types_while_a_form_still_opens_stays_in_the_field_they_chose()
    {
        await using var keeper = await OpenAsync("programme-keeper");
        await keeper.Button("Add").ClickAsync();
        var name = keeper.Dialog.GetByLabel("Name");
        await name.FocusAsync();

        // Slowly enough to go on after the form has opened.
        await keeper.Page.Keyboard.TypeAsync("Typed at once", new() { Delay = 80 });

        await Expect(name).ToHaveValueAsync("Typed at once");
        await Expect(keeper.Dialog.GetByLabel("Code")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task A_form_is_saved_once_also_when_it_has_only_one_field()
    {
        await using var slipway = await Installation.StartAsync(changes: ("entities/company.json",
            """{ "label": { "vi": "A", "en": "A" }, "fields": [{ "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text" }] }"""));
        await using var keeper = await OpenAsync("programme-keeper", slipway: slipway);
        // What is sent twice is sent before the first answer comes, so the count is right once the form has closed.
        var sent = new List<string?>();
        keeper.Page.Request += (_, request) =>
        {
            if (request.Method == "POST")
            {
                sent.Add(request.PostData);
            }
        };

        await keeper.Button("Add").ClickAsync();
        await keeper.Dialog.GetByLabel("Name").FillAsync("By key");
        await keeper.Dialog.GetByLabel("Name").PressAsync("Enter");
        await Expect(keeper.Dialog).ToBeHiddenAsync();
        Assert.Equal(["""{"values":{"name":"By key"}}"""], sent);

        await keeper.Button("Add").ClickAsync();
        await keeper.Dialog.GetByLabel("Name").FillAsync("By two clicks");
        await keeper.Dialog.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).EvaluateAsync("button => { button.click(); button.click() }");
        await Expect(keeper.Dialog).ToBeHiddenAsync();
        Assert.Equal(["""{"values":{"name":"By key"}}""", """{"values":{"name":"By two clicks"}}"""], sent);
    }

    [Fact]
    public async Task What_is_wrong_stands_under_its_field_until_that_is_changed()
    {
        await _slipway.RunSqlAsync(Company("A1", "First"));
        await using var keeper = await OpenAsync("programme-keeper");
        await keeper.Button("Add").ClickAsync();
        var code = keeper.Dialog.GetByLabel("Code");
        var name = keeper.Dialog.GetByLabel("Name");

        await keeper.SaveAsync(("Code", "A1"));

        await Expect(code).ToHaveAccessibleDescriptionAsync("This is taken already.");
        await Expect(name).ToHaveAccessibleDescriptionAsync("Enter something here.");
        await Expect(code).ToBeFocusedAsync();

        await code.FillAsync(new string('a', 21));
        await Expect(code).ToHaveAccessibleDescriptionAsync("");
        await keeper.SaveAsync(("Name", "Second"));
        await Expect(code).ToHaveAccessibleDescriptionAsync("Enter at most 20 characters.");

        await keeper.SaveAsync(("Code", "B2"));
        await Expect(keeper.Row("B2")).ToContainTextAsync("Second");
    }

    [Fact]
    public async Task Of_two_people_who_change_a_company_the_second_sees_what_the_first_saved()
    {
        await _slipway.RunSqlAsync(Company("A1", "First"));
        await using var keeper = await OpenAsync("programme-keeper");
        await keeper.Row("A1").GetByRole(AriaRole.Button).ClickAsync();
        await _slipway.RunSqlAsync("""UPDATE "app-permits".company SET name = 'Theirs', _version = 2""");

        await keeper.SaveAsync(("Name", "Mine"));

        await Expect(keeper.Dialog.GetByRole(AriaRole.Alert).First).ToContainTextAsync("Somebody else changed this");
        await Expect(keeper.Dialog.GetByLabel("Name")).ToHaveValueAsync("Theirs");
        await Expect(keeper.Dialog.GetByText("You entered: Mine")).ToBeVisibleAsync();

        await keeper.SaveAsync(("Name", "Ours"));
        await Expect(keeper.Row("A1")).ToContainTextAsync("Ours");
    }

    [Fact]
    public async Task A_click_on_the_head_of_a_column_sorts_and_a_long_list_comes_in_pages()
    {
        await _slipway.RunSqlAsync(string.Concat(Enumerable.Range(10, 60).Select(number => Company($"A{number}", $"Name {100 - number}"))));
        await using var officer = await OpenAsync("officer");
        await Expect(officer.FirstCells.First).ToHaveTextAsync("A10");
        await Expect(officer.FirstCells).ToHaveCountAsync(50);

        await officer.Page.GetByTitle("2", new() { Exact = true }).ClickAsync();
        await Expect(officer.FirstCells.First).ToHaveTextAsync("A60");
        await Expect(officer.FirstCells).ToHaveCountAsync(10);

        // Another order begins with its first page.
        await officer.Page.GetByRole(AriaRole.Columnheader, new() { Name = "Name" }).ClickAsync();
        await Expect(officer.FirstCells.First).ToHaveTextAsync("A69");
        await officer.Page.GetByRole(AriaRole.Columnheader, new() { Name = "Name" }).ClickAsync();
        await Expect(officer.FirstCells.First).ToHaveTextAsync("A10");
    }

    [Fact]
    public async Task An_officer_sees_companies_without_a_button_to_change_them()
    {
        await _slipway.RunSqlAsync(Company("A1", "First"));
        await using var officer = await OpenAsync("officer");

        await Expect(officer.Row("A1")).ToBeVisibleAsync();

        await Expect(officer.Page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Who_has_a_browser_in_Vietnamese_reads_Vietnamese()
    {
        await using var keeper = await OpenAsync("programme-keeper", "vi-VN");

        await Expect(keeper.Page.GetByRole(AriaRole.Heading, new() { Name = "Doanh nghiệp" })).ToBeVisibleAsync();
        await Expect(keeper.Button("Thêm")).ToBeVisibleAsync();
        await Expect(keeper.Page.Locator("html")).ToHaveAttributeAsync("lang", "vi");
    }

    [Fact]
    public async Task Somebody_without_a_role_reads_whom_to_ask_and_can_sign_out()
    {
        await using var stranger = await OpenPage.SignInAsync(_slipway, "officer");
        await Expect(stranger.Page.GetByText("There is nothing for you here yet.")).ToBeVisibleAsync();

        await stranger.Button("Sign out").ClickAsync();

        await Expect(stranger.Page.Locator("#username")).ToBeVisibleAsync();
        stranger.HasNoComplaints();
    }

    private Task<OpenPage> OpenAsync(string account, string language = "en-GB", Installation? slipway = null) =>
        OpenPage.WithRoleAsync(slipway ?? _slipway, account, language);

    private static string Company(string code, string name) =>
        $"""INSERT INTO "app-permits".company VALUES (gen_random_uuid(), 1, '{code}', '{name}');""";
}
