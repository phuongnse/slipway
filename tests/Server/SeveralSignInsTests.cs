using System.Net;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Server;

/// <summary>
/// Officers come to the office through one sign-in and guests to the shop through another. Each realm of Keycloak has
/// somebody who is called officer there.
/// </summary>
public sealed partial class SeveralSignInsTests : IAsyncLifetime
{
    private const string Office = "/apps/permits/office";
    private const string Shop = "/apps/permits/shop";
    private const string Companies = "records/company";

    private static readonly (string File, string Content)[] _shop =
    [
        ("sign-ins/guests.json", """{ "label": { "vi": "Khách <A&B>", "en": "Guests <A&B>" } }"""),
        ("sites/shop.json", """{ "label": { "vi": "Cửa hàng", "en": "Shop <A&B>" }, "signIn": "guests", "pages": ["companies"] }"""),
    ];

    private Installation _slipway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _slipway = await StartAsync();

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task Each_site_knows_people_by_its_own_sign_in_alone()
    {
        using var browser = new Browser(_slipway.Address);
        using var office = await browser.SignInAsync("officer", Office);
        Assert.Equal(new Uri(_slipway.Address, Office), office.RequestMessage!.RequestUri);
        await GiveAsync("slipway", "officer");

        Assert.Equal(HttpStatusCode.OK, await AskAsync(browser, $"/api{Office}/{Companies}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(browser, $"/api{Shop}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(browser, $"/api{Shop}/{Companies}"));

        // The shop leads to its own sign-in, and whoever comes through that is somebody else, without the role.
        using var shop = await browser.SignInAsync("officer", Shop);
        Assert.Equal(new Uri(_slipway.Address, Shop), shop.RequestMessage!.RequestUri);
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(browser, $"/api{Shop}/{Companies}"));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(browser, $"/api{Office}/{Companies}"));
        Assert.Equal(["2"], await _slipway.ReadSqlAsync("SELECT count(*)::text FROM slipway.person WHERE name = 'officer'"));
    }

    [Fact]
    public async Task Signing_out_of_one_site_leaves_the_other_alone()
    {
        using var browser = new Browser(_slipway.Address);
        (await browser.SignInAsync("officer", Office)).Dispose();
        (await browser.SignInAsync("officer", Shop)).Dispose();

        using var left = await browser.Http.PostAsync($"{Shop}/sign-out", null, Cancel);

        // Back where people choose a site.
        Assert.Equal(new Uri(_slipway.Address, "/"), left.RequestMessage!.RequestUri);
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(browser, $"/api{Shop}"));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(browser, $"/api{Office}"));
    }

    [Fact]
    public async Task A_cookie_under_the_name_of_another_sign_in_opens_nothing()
    {
        using var browser = new Browser(_slipway.Address);
        (await browser.SignInAsync("officer", Office)).Dispose();
        var cookie = browser.Cookies.GetCookies(_slipway.Address)["slipway.permits.officers"]!.Value;

        Assert.Equal(HttpStatusCode.OK, await AskWithAsync("slipway.permits.officers", Office));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskWithAsync("slipway.permits.guests", Shop));

        async Task<HttpStatusCode> AskWithAsync(string name, string site)
        {
            using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = _slipway.Address };
            copy.DefaultRequestHeaders.Add("Cookie", $"{name}={cookie}");
            using var answer = await copy.GetAsync($"/api{site}", Cancel);
            return answer.StatusCode;
        }
    }

    [Fact]
    public async Task The_first_page_lists_the_sites_when_they_have_different_sign_ins()
    {
        using var browser = new Browser(_slipway.Address);
        browser.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");

        using var page = await browser.Http.GetAsync("/", Cancel);

        Assert.Equal(new Uri(_slipway.Address, "/"), page.RequestMessage!.RequestUri);
        Assert.Equal(
            [(Office, "Office"), (Shop, "Shop <A&B>")],
            Link().Matches(await page.Content.ReadAsStringAsync(Cancel)).Select(link => (link.Groups[1].Value, WebUtility.HtmlDecode(link.Groups[2].Value))));
    }

    [Fact]
    public async Task Where_nobody_can_sign_out_from_elsewhere_the_session_ends_and_that_is_said()
    {
        using var browser = new Browser(_slipway.Address);
        await _slipway.OfferNoWayOutAsync("guests");
        (await browser.SignInAsync("officer", Shop)).Dispose();

        using var left = await browser.Http.PostAsync($"{Shop}/sign-out", null, Cancel);

        Assert.Equal((HttpStatusCode.OK, new Uri(_slipway.Address, $"{Shop}/sign-out")), (left.StatusCode, left.RequestMessage!.RequestUri));
        Assert.Contains("Khách <A&B>", WebUtility.HtmlDecode(await left.Content.ReadAsStringAsync(Cancel)), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(browser, $"/api{Shop}"));
    }

    [Theory]
    [InlineData("guests", "guests.example", true)]
    [InlineData("guests", "guests.exampl", false)]
    [InlineData("guests", "Guests.example", false)]
    // The other realm says nothing of where somebody is from.
    [InlineData("officers", "guests.example", false)]
    public async Task Only_an_account_with_what_is_required_is_let_in(string signIn, string domain, bool isLetIn)
    {
        await using var slipway = await StartAsync($"--signIns:{signIn}:requires:hd", domain);
        var site = signIn == "guests" ? Shop : Office;
        using var browser = new Browser(slipway.Address);

        using var page = await browser.SignInAsync("officer", site);

        Assert.Equal(isLetIn ? HttpStatusCode.OK : HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Equal(isLetIn ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, await AskAsync(browser, $"/api{site}"));
        // Nothing is kept of somebody who is not.
        Assert.Equal([isLetIn ? "1 1" : "0 0"], await slipway.ReadSqlAsync("SELECT (SELECT count(*) FROM slipway.person) || ' ' || (SELECT count(*) FROM slipway.session)"));
        if (!isLetIn)
        {
            // Keycloak would name the same account again, unless the way to another one leads through signing out there.
            var another = WebUtility.HtmlDecode(Link().Match(await page.Content.ReadAsStringAsync(Cancel)).Groups[1].Value);
            // The way back from there is the one of signing out, so that only one address has to be registered for that.
            Assert.Contains($"post_logout_redirect_uri={Uri.EscapeDataString(new Uri(slipway.Address, $"/signout-callback-{signIn}").ToString())}", another, StringComparison.Ordinal);
            using var back = await browser.Http.GetAsync(another, Cancel);
            Assert.Equal(new Uri(slipway.Address, "/"), back.RequestMessage!.RequestUri);
            (await browser.SignInAsync("programme-keeper", site)).Dispose();
        }
    }

    [Fact]
    public async Task Where_nobody_can_sign_out_from_elsewhere_the_way_to_another_account_asks_which_one()
    {
        await using var slipway = await StartAsync("--signIns:guests:requires:hd", "elsewhere.example");
        await slipway.OfferNoWayOutAsync("guests");
        using var browser = new Browser(slipway.Address);
        using var page = await browser.SignInAsync("officer", Shop);
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);

        var another = WebUtility.HtmlDecode(Link().Match(await page.Content.ReadAsStringAsync(Cancel)).Groups[1].Value);

        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = slipway.Address };
        Assert.DoesNotContain("prompt=", await LedToAsync(Shop), StringComparison.Ordinal);
        Assert.Contains("prompt=select_account", await LedToAsync(another), StringComparison.Ordinal);

        async Task<string> LedToAsync(string address)
        {
            using var answer = await client.GetAsync(address, Cancel);
            Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
            Assert.StartsWith(await Keycloak.GuestsAsync(), answer.Headers.Location!.ToString(), StringComparison.Ordinal);
            return answer.Headers.Location.Query;
        }
    }

    [Fact]
    public async Task Whoever_came_before_something_else_was_asked_of_accounts_has_to_sign_in_again()
    {
        await using var slipway = await StartAsync();
        using var browser = new Browser(slipway.Address);
        (await browser.SignInAsync("officer", Shop)).Dispose();
        var cookies = browser.Cookies.GetCookieHeader(slipway.Address);

        await slipway.RestartAsync();
        Assert.Equal(HttpStatusCode.OK, await AskWithCookiesAsync());

        await slipway.RestartAsync("--signIns:guests:requires:hd", "elsewhere.example");
        Assert.Equal(HttpStatusCode.Unauthorized, await AskWithCookiesAsync());

        async Task<HttpStatusCode> AskWithCookiesAsync()
        {
            using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = slipway.Address };
            copy.DefaultRequestHeaders.Add("Cookie", cookies);
            using var answer = await copy.GetAsync($"/api{Shop}", Cancel);
            return answer.StatusCode;
        }
    }

    [Fact]
    public async Task A_sign_in_that_cannot_be_reached_keeps_nobody_from_the_other()
    {
        await using var slipway = await StartAsync("--signIns:guests:address", "http://127.0.0.1:1");
        using var browser = new Browser(slipway.Address);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await AskAsync(browser, Shop));
        using var office = await browser.SignInAsync("officer", Office);
        Assert.Equal(HttpStatusCode.OK, office.StatusCode);
    }

    [Fact]
    public async Task A_page_lets_signing_out_lead_only_to_where_its_own_people_sign_in()
    {
        await using var slipway = await StartAsync();
        using var browser = new Browser(slipway.Address);

        using var page = await browser.SignInAsync("officer", Shop);

        var keycloak = new Uri(await Keycloak.GuestsAsync()).GetLeftPart(UriPartial.Authority);
        Assert.Contains($"form-action 'self' {keycloak};", Assert.Single(page.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
        using var begin = await browser.Http.GetAsync("/", Cancel);
        Assert.Contains("form-action 'self';", Assert.Single(begin.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
    }

    /// <param name="settings">What counts instead of, or beside, the usual settings.</param>
    private static async Task<Installation> StartAsync(params string[] settings) =>
        await Installation.StartAsync(null, [.. Installation.SignIn("guests", await Keycloak.GuestsAsync()), .. settings], _shop);

    /// <summary>Gives a role to the one officer for whom this realm vouches.</summary>
    private async Task GiveAsync(string realm, string role)
    {
        var id = Assert.Single(await _slipway.ReadSqlAsync($"SELECT id::text FROM slipway.person WHERE issuer LIKE '%/{realm}' AND name = 'officer'"));
        Assert.Equal(0, (await _slipway.CommandAsync("give", role, id)).Code);
    }

    private static async Task<HttpStatusCode> AskAsync(Browser browser, string address)
    {
        using var answer = await browser.Http.GetAsync(address, Cancel);
        return answer.StatusCode;
    }

    [GeneratedRegex("<a href=\"([^\"]*)\">([^<]*)</a>")]
    private static partial Regex Link();
}
