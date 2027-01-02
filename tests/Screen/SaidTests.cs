using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>The pages on which the server says one thing, as people see them.</summary>
public class SaidTests
{
    private const int Phone = 390;

    [Fact]
    public async Task People_choose_a_site_and_find_back_from_an_address_that_is_wrong()
    {
        await using var slipway = await Installation.StartSampleAsync();
        await using var applicant = await OpenPage.SignInAsync(slipway, "first-company", width: Phone, address: "/apps/trade-permits/companies");
        var page = applicant.Page;

        await page.GotoAsync("/");
        await Expect(Heading(page, "Where do you want to go?")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link)).ToHaveTextAsync(["Companies", "Office"]);
        await Expect(page.Locator("html")).ToHaveAttributeAsync("lang", "en");
        // A question has no sign over it, which would look like a warning.
        await Expect(Sign(page)).ToHaveCountAsync(0);
        await HasTheLookOfSlipwayAsync(page, "Where do you want to go?", "Companies");
        await page.GetByRole(AriaRole.Link, new() { Name = "Companies" }).ClickAsync();
        await Expect(applicant.Button("Sign out")).ToBeVisibleAsync();
        applicant.HasNoComplaints();

        await page.GotoAsync("/apps/trade-permits/nowhere");
        await Expect(Heading(page, "There is no such page.")).ToBeVisibleAsync();
        await Expect(Sign(page)).ToBeVisibleAsync();
        await HasTheLookOfSlipwayAsync(page, "There is no such page.", "Go to the first page");
        applicant.HasNoComplaints();
        await page.GetByRole(AriaRole.Link, new() { Name = "Go to the first page" }).ClickAsync();
        await Expect(Heading(page, "Where do you want to go?")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Somebody_whose_account_is_refused_is_led_to_another()
    {
        const string Refused = "Không dùng được tài khoản này vì nó không cho biết đúng một “Doanh nghiệp”.";
        await using var slipway = await Installation.StartSampleAsync();
        await using var refused = await OpenPage.SignInAsync(slipway, "no-company", "vi-VN", Phone, "/apps/trade-permits/companies");

        await Expect(Heading(refused.Page, Refused)).ToBeVisibleAsync();
        await Expect(Sign(refused.Page)).ToBeVisibleAsync();
        await HasTheLookOfSlipwayAsync(refused.Page, Refused, "Dùng tài khoản khác");
        refused.HasNoComplaints();
        await refused.Page.GetByRole(AriaRole.Link, new() { Name = "Dùng tài khoản khác" }).ClickAsync();
        await Expect(Heading(refused.Page, "Bạn muốn vào đâu?")).ToBeVisibleAsync();
    }

    private static async Task HasTheLookOfSlipwayAsync(IPage page, string heading, string way)
    {
        // As small as every title in Slipway.
        await Expect(Heading(page, heading)).ToHaveCSSAsync("font-size", "20px");
        // A button, not a line of text.
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = way })).ToHaveCSSAsync("border-top-style", "solid");
        Assert.Equal(Phone, await page.EvaluateAsync<int>("document.documentElement.scrollWidth"));
    }

    private static ILocator Heading(IPage page, string text) => page.GetByRole(AriaRole.Heading, new() { Name = text, Exact = true });

    private static ILocator Sign(IPage page) => page.GetByRole(AriaRole.Img);
}
