using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

public class SeveralSignInsTests
{
    [Fact]
    public async Task People_choose_a_site_sign_in_for_it_and_sign_out_of_it_alone()
    {
        await using var slipway = await Installation.StartAsync(null, Installation.SignIn("guests", await Keycloak.GuestsAsync()),
            ("sign-ins/guests.json", """{ "label": { "vi": "Khách", "en": "Guests" } }"""),
            ("sites/shop.json", """{ "label": { "vi": "Cửa hàng", "en": "Shop" }, "signIn": "guests", "pages": ["companies"] }"""));
        var context = await (await Chromium.GetAsync()).NewContextAsync(new() { BaseURL = slipway.Address.ToString(), Locale = "en-GB" });
        await using var closed = context;
        var (office, shop) = (await context.NewPageAsync(), await context.NewPageAsync());

        await EnterAsync(office, "Office", "slipway");
        await EnterAsync(shop, "Shop", "guests");
        await Expect(shop.GetByText("There is nothing for you here yet.")).ToBeVisibleAsync();

        // The browser follows a form only to where the policy of the page lets it lead.
        await shop.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(shop.GetByRole(AriaRole.Heading, new() { Name = "Where do you want to go?" })).ToBeVisibleAsync();

        await office.ReloadAsync();
        await Expect(office.GetByText("There is nothing for you here yet.")).ToBeVisibleAsync();
        await shop.GetByRole(AriaRole.Link, new() { Name = "Shop" }).ClickAsync();
        await Expect(shop.Locator("#password")).ToBeVisibleAsync();
    }

    private static async Task EnterAsync(IPage page, string site, string realm)
    {
        await page.GotoAsync("/");
        await page.GetByRole(AriaRole.Link, new() { Name = site }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new Regex($"/realms/{realm}/"));
        await page.Locator("#username").FillAsync("officer");
        await page.Locator("#password").FillAsync("officer");
        await page.Locator("#kc-login").ClickAsync();
        await Expect(page).ToHaveTitleAsync(site);
    }
}
