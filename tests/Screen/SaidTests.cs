using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>The pages on which the server says one thing, as people see them.</summary>
public class SaidTests
{
    [Fact]
    public async Task People_choose_a_site_and_find_back_from_an_address_that_is_wrong()
    {
        await using var slipway = await Installation.StartSampleAsync();
        await using var applicant = await OpenPage.SignInAsync(slipway, "first-company", address: "/trade-permits/companies");
        var page = applicant.Page;

        await page.GotoAsync("/");
        await Expect(Heading(page, "Where do you want to go?")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link)).ToHaveTextAsync(["Companies", "Office"]);
        await Expect(page.Locator("html")).ToHaveAttributeAsync("lang", "en");
        await page.GetByRole(AriaRole.Link, new() { Name = "Companies" }).ClickAsync();
        await Expect(applicant.Button("Sign out")).ToBeVisibleAsync();
        applicant.HasNoComplaints();

        await page.GotoAsync("/trade-permits/nowhere");
        await Expect(Heading(page, "There is no such page.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Go to the first page" }).ClickAsync();
        await Expect(Heading(page, "Where do you want to go?")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Somebody_whose_account_is_refused_is_led_to_another()
    {
        await using var slipway = await Installation.StartSampleAsync();
        await using var refused = await OpenPage.SignInAsync(slipway, "no-company", "vi-VN", address: "/trade-permits/companies");

        await Expect(Heading(refused.Page, "Không dùng được tài khoản này vì nó không cho biết đúng một “Doanh nghiệp”.")).ToBeVisibleAsync();
        await refused.Page.GetByRole(AriaRole.Link, new() { Name = "Dùng tài khoản khác" }).ClickAsync();
        await Expect(Heading(refused.Page, "Bạn muốn vào đâu?")).ToBeVisibleAsync();
    }

    private static ILocator Heading(IPage page, string text) => page.GetByRole(AriaRole.Heading, new() { Name = text, Exact = true });
}
