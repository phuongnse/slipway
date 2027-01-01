using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

public sealed class LookTests
{
    private const string Label = """ "label": { "vi": "A", "en": "A" } """;
    private const string Office = "sites/office.json";

    private static readonly (string File, string Content)[] _twoPages =
    [
        ("pages/others.json", """{ "label": { "vi": "Khác", "en": "Others" }, "content": [{ "show": "table", "of": "company" }] }"""),
        (Office, $$"""{ {{Label}}, "signIn": "officers", "pages": ["companies", "others"] }"""),
    ];

    [Theory]
    [InlineData("", "rgb(26, 98, 214)")]
    [InlineData(""", "theme": { "color": "#0a6c78" } """, "rgb(10, 108, 120)")]
    public async Task A_site_has_its_own_main_colour_or_else_that_of_Slipway(string theme, string color)
    {
        await using var slipway = await Installation.StartAsync(changes: (Office, $$"""{ {{Label}}, "signIn": "officers", "pages": ["companies"]{{theme}} }"""));
        await using var keeper = await OpenPage.WithRoleAsync(slipway, "programme-keeper");

        await Expect(keeper.Button("Add")).ToHaveCSSAsync("background-color", color);
    }

    [Fact]
    public async Task On_a_wide_screen_the_menu_stands_at_the_left_of_the_page()
    {
        await using var slipway = await Installation.StartAsync(changes: _twoPages);
        await using var officer = await OpenPage.WithRoleAsync(slipway, "officer");
        var heading = officer.Page.GetByRole(AriaRole.Heading, new() { Level = 1 });
        await Expect(heading).ToHaveTextAsync("Companies");

        var first = await BoxAsync(Link(officer, "Companies"));
        var second = await BoxAsync(Link(officer, "Others"));

        Assert.True(first.X + first.Width < (await BoxAsync(heading)).X);
        Assert.True(first.Y + first.Height <= second.Y);
        await Expect(officer.Button("Menu")).ToHaveCountAsync(0);

        await Link(officer, "Others").ClickAsync();
        await Expect(heading).ToHaveTextAsync("Others");
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task On_a_phone_a_button_opens_the_menu()
    {
        await using var slipway = await Installation.StartAsync(changes: _twoPages);
        await using var officer = await OpenPage.WithRoleAsync(slipway, "officer", width: 390);
        var heading = officer.Page.GetByRole(AriaRole.Heading, new() { Level = 1 });
        await Expect(heading).ToHaveTextAsync("Companies");
        await Expect(Link(officer, "Others")).ToHaveCountAsync(0);
        Assert.Equal(390, await officer.Page.EvaluateAsync<int>("document.documentElement.scrollWidth"));

        await officer.Button("Menu").ClickAsync();
        await Link(officer, "Others").ClickAsync();

        await Expect(heading).ToHaveTextAsync("Others");
        await Expect(Link(officer, "Others")).ToHaveCountAsync(0);
        officer.HasNoComplaints();
    }

    [Fact]
    public async Task Labels_begin_at_the_same_edge_whether_a_field_is_required_or_not()
    {
        await using var slipway = await Installation.StartAsync(changes: ("entities/company.json",
            """
            { "label": { "vi": "A", "en": "A" }, "fields": [
              { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true },
              { "name": "note", "label": { "vi": "Ghi chú", "en": "Note" }, "type": "text" }] }
            """));
        await using var keeper = await OpenPage.WithRoleAsync(slipway, "programme-keeper");
        await keeper.Button("Add").ClickAsync();
        await Expect(keeper.Dialog.GetByLabel("Name")).ToBeFocusedAsync();

        var required = await StartOfAsync("Name");

        Assert.Equal(required, await StartOfAsync("Note"));
        await Expect(keeper.Dialog.Locator("label").First).ToHaveTextAsync("Name*");
        // The mark is only seen. What a screen reader says is the name, and that the field is required.
        await Expect(keeper.Dialog.GetByRole(AriaRole.Textbox, new() { Name = "Name", Exact = true })).ToHaveAttributeAsync("aria-required", "true");

        // Where its letters begin, since Ant Design's own mark stands inside the label too.
        Task<double> StartOfAsync(string text) => keeper.Dialog.Locator("label").Filter(new() { HasText = text }).EvaluateAsync<double>(
            """
            label => {
              const letters = document.createRange()
              letters.selectNodeContents(document.createTreeWalker(label, NodeFilter.SHOW_TEXT).nextNode())
              return letters.getBoundingClientRect().left
            }
            """);
    }

    private static ILocator Link(OpenPage page, string name) =>
        page.Page.GetByRole(AriaRole.Navigation, new() { Name = "Menu" }).GetByRole(AriaRole.Link, new() { Name = name });

    private static async Task<LocatorBoundingBoxResult> BoxAsync(ILocator part) => (await part.BoundingBoxAsync())!;
}
