using System.Net;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Server;

public sealed partial class PageTests : IAsyncLifetime
{
    private Installation _slipway = null!;
    private Browser _officer = null!;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartAsync();
        _officer = await _slipway.SignedInAsync("officer");
    }

    public async ValueTask DisposeAsync()
    {
        _officer.Dispose();
        await _slipway.DisposeAsync();
    }

    [Fact]
    public async Task The_page_and_all_that_it_loads_come_from_the_server()
    {
        var page = await _officer.Http.GetStringAsync("/", TestContext.Current.CancellationToken);

        var loaded = Loaded().Matches(page).Select(match => match.Groups[1].Value).ToList();
        Assert.Contains(loaded, file => file.EndsWith(".js", StringComparison.Ordinal));
        foreach (var file in loaded)
        {
            Assert.Equal(HttpStatusCode.OK, await AskAsync(file));
        }
    }

    [Fact]
    public async Task A_browser_asks_for_the_page_each_time_so_that_it_never_loads_files_that_are_gone()
    {
        using var answer = await _officer.Http.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.True(answer.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("/apps/permits/shop")]
    [InlineData("/apps/other/office")]
    // Signing out is only sent there, so there is nothing to open once the site is gone.
    [InlineData("/apps/permits/shop/sign-out")]
    // Where the site was before its address began with /apps.
    [InlineData("/permits/office/companies")]
    public async Task A_page_that_does_not_exist_is_told_in_the_language_of_the_browser(string address) =>
        await AssertSpeaksTheLanguageOfTheBrowserAsync(_officer, address, HttpStatusCode.NotFound);

    [Fact]
    public async Task A_program_that_asks_for_what_does_not_exist_gets_no_page()
    {
        using var answer = await _officer.Http.GetAsync("/api/nothing-here", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        Assert.Empty(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>The words with which addresses of Slipway itself begin.</summary>
    [Theory]
    [InlineData("api")]
    [InlineData("apps")]
    [InlineData("assets")]
    [InlineData("signin-officers")]
    [InlineData("studio")]
    public async Task An_application_may_have_any_name(string name)
    {
        await using var slipway = await Installation.StartWithStudioAsync(("application.json", $$"""{ "name": "{{name}}", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }"""));
        using var keeper = await slipway.SignedInAsync("programme-keeper", "programme-keeper");

        using var page = await keeper.Http.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode.OK, $"/apps/{name}/office/companies"), (page.StatusCode, page.RequestMessage!.RequestUri!.AbsolutePath));
        using var records = await keeper.Http.GetAsync($"/api/apps/{name}/office/records/company", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, records.StatusCode);
    }

    [Fact]
    public async Task A_sign_in_that_fails_ends_on_a_page_with_a_way_back_in_the_language_of_the_browser()
    {
        using var browser = new Browser(_slipway.Address);

        var (vietnamese, english) = await AssertSpeaksTheLanguageOfTheBrowserAsync(browser, "/signin-officers?code=old&state=old", HttpStatusCode.BadRequest);

        // With several sign-ins, people can tell which one it was.
        Assert.Contains("Nhân viên", WebUtility.HtmlDecode(vietnamese), StringComparison.Ordinal);
        Assert.Contains("Staff", WebUtility.HtmlDecode(english), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_that_cannot_be_reached_is_told_with_a_way_back_in_the_language_of_the_browser()
    {
        // Nothing listens there. Slipway starts all the same, since Keycloak may come up later.
        await using var alone = await Installation.StartAsync("http://127.0.0.1:1/realms/slipway");
        using var browser = new Browser(alone.Address);

        await AssertSpeaksTheLanguageOfTheBrowserAsync(browser, "/", HttpStatusCode.ServiceUnavailable);
    }

    private async Task<HttpStatusCode> AskAsync(string address)
    {
        using var answer = await _officer.Http.GetAsync(address, TestContext.Current.CancellationToken);
        return answer.StatusCode;
    }

    /// <summary>Asks with a browser in Vietnamese, in English and in French. Slipway speaks the first two, and the application has Vietnamese first.</summary>
    /// <returns>What the heading says in Vietnamese and in English.</returns>
    private static async Task<(string Vietnamese, string English)> AssertSpeaksTheLanguageOfTheBrowserAsync(Browser browser, string address, HttpStatusCode status)
    {
        var vietnamese = await SayAsync(browser, address, status, "vi-VN");
        var english = await SayAsync(browser, address, status, "en-GB");
        var french = await SayAsync(browser, address, status, "fr");

        Assert.Equal("vi", vietnamese.Language);
        Assert.Equal("en", english.Language);
        Assert.NotEqual(vietnamese.Heading, english.Heading);
        Assert.NotEqual(vietnamese.Link, english.Link);
        Assert.Equal(vietnamese, french);
        return (vietnamese.Heading, english.Heading);
    }

    /// <returns>The language that the page names, and what its heading and its link say.</returns>
    private static async Task<(string Language, string Heading, string Link)> SayAsync(Browser browser, string address, HttpStatusCode status, string language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.AcceptLanguage.ParseAdd(language);
        using var answer = await browser.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(status, answer.StatusCode);
        var said = Said().Match(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(said.Success, $"The page for {language} says nothing that is recognised.");
        return (said.Groups[1].Value, said.Groups[2].Value, said.Groups[3].Value);
    }

    [GeneratedRegex("(?:src|href)=\"([^\"]+)\"")]
    private static partial Regex Loaded();

    [GeneratedRegex("<template lang=\"([^\"]+)\"[^>]*><h1>([^<]*)</h1><a href=\"/\">([^<]*)</a>")]
    private static partial Regex Said();
}
