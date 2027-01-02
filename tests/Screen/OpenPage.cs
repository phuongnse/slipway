using System.Collections.Concurrent;
using Microsoft.Playwright;
using Slipway.Tests.Server;

namespace Slipway.Tests.Screen;

/// <summary>What somebody sees who has signed in, in a browser that remembers nothing from another test.</summary>
internal sealed class OpenPage : IAsyncDisposable
{
    private readonly IBrowserContext _context;
    private readonly ConcurrentQueue<string> _complaints = [];

    private OpenPage(IBrowserContext context, IPage page)
    {
        _context = context;
        Page = page;
    }

    public IPage Page { get; }

    public ILocator Dialog => Page.GetByRole(AriaRole.Dialog);

    public static async Task<OpenPage> SignInAsync(Installation slipway, string account, string language = "en-GB", int width = 1280, string address = "/")
    {
        // A narrow one is that of a phone, which shows a page that does not say its width as a wide one, made small.
        // Somewhere else than where the application is used, and behind UTC: a date that goes through a time there becomes another day.
        var context = await (await Chromium.GetAsync()).NewContextAsync(new() { BaseURL = slipway.Address.ToString(), Locale = language, TimezoneId = "America/Lima", ViewportSize = new() { Width = width, Height = 720 }, IsMobile = width < 600 });
        // The browser says by itself that it blocked a style, but not which one.
        await context.AddInitScriptAsync("document.addEventListener('securitypolicyviolation', blocked => console.error('Blocked by ' + blocked.effectiveDirective + ': ' + blocked.sample))");
        var page = await context.NewPageAsync();
        var opened = new OpenPage(context, page);
        // Listening from before the way back, so that nothing is missed while a page of Slipway loads. What Keycloak's own
        // pages do is not for Slipway to answer for.
        page.Console += (_, said) =>
        {
            // The table of Ant Design tries out how wide a scroll bar is with a style that lacks the code of the page. That
            // it is blocked changes nothing, since Slipway leaves scroll bars as they are.
            // A page that is not there or an account that is refused is answered as such, such as with 404, and the browser
            // calls that a failure of the page itself. Whatever else fails to load still counts.
            var answeredSo = said.Text.StartsWith("Failed to load resource", StringComparison.Ordinal) && said.Location.StartsWith($"{page.Url}:", StringComparison.Ordinal);
            if (!answeredSo && page.Url.StartsWith(slipway.Address.ToString(), StringComparison.Ordinal) && said.Type == "error" && !said.Text.StartsWith("Applying inline style", StringComparison.Ordinal) && !said.Text.Contains("#rc-scrollbar-measure-", StringComparison.Ordinal))
            {
                opened._complaints.Enqueue($"{said.Text} at {said.Location}");
            }
        };
        page.PageError += (_, problem) =>
        {
            if (page.Url.StartsWith(slipway.Address.ToString(), StringComparison.Ordinal))
            {
                opened._complaints.Enqueue(problem);
            }
        };
        await page.GotoAsync(address);
        await page.Locator("#username").FillAsync(account);
        await page.Locator("#password").FillAsync(account);
        await page.Locator("#kc-login").ClickAsync();
        await page.WaitForURLAsync($"{slipway.Address}**");
        return opened;
    }

    public ILocator Button(string name) => Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    public ILocator Row(string text) => Page.GetByRole(AriaRole.Row).Filter(new() { HasText = text });

    /// <summary>
    /// What people click of a field of the open form that offers a list. The input itself lies below the value that is chosen,
    /// so a click on it would have to be forced, and a forced one does not wait until the form stands still.
    /// </summary>
    public ILocator Select(string field) => Dialog.Locator(".ant-select").Filter(new() { Has = Page.GetByLabel(field) });

    /// <summary>The first value of each record, in the order in which they stand.</summary>
    public ILocator FirstCells => Page.Locator("tbody tr[data-row-key] td:first-child");

    /// <summary>Enters something in each field of the open form and saves it.</summary>
    public async Task SaveAsync(params (string Field, string Value)[] entered)
    {
        foreach (var (field, value) in entered)
        {
            await Dialog.GetByLabel(field).FillAsync(value);
        }

        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
    }

    /// <summary>Signs in somebody whose account is called as the role that they have.</summary>
    public static async Task<OpenPage> WithRoleAsync(Installation slipway, string account, string language = "en-GB", int width = 1280)
    {
        // Slipway gives roles only to people whom it has seen.
        using (await slipway.SignedInAsync(account, account))
        {
            return await SignInAsync(slipway, account, language, width);
        }
    }

    /// <summary>The browser itself found nothing wrong, such as something that the policy of the page forbids.</summary>
    public void HasNoComplaints() => Assert.True(_complaints.IsEmpty, string.Join(Environment.NewLine, _complaints));

    public ValueTask DisposeAsync() => _context.DisposeAsync();
}
