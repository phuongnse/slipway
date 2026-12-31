using System.Net;
using System.Net.Http.Json;

namespace Slipway.Tests.Server;

public sealed class SignInTests : IAsyncLifetime
{
    private const string Companies = "/api/trade-permits/records/company";

    private Installation _slipway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync();

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task Without_signing_in_nothing_is_to_be_had()
    {
        using var stranger = new HttpClient { BaseAddress = _slipway.Address };

        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(stranger));
        using var added = await stranger.PostAsJsonAsync(Companies, new { values = new { code = "A1", name = "First" } }, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, added.StatusCode);
        using var changed = await stranger.PatchAsJsonAsync($"{Companies}/{Guid.NewGuid()}", new { version = 1, values = new { name = "First" } }, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, changed.StatusCode);
    }

    [Fact]
    public async Task Whoever_signs_in_may_do_nothing_until_they_have_a_role()
    {
        using var officer = await _slipway.SignedInAsync("officer");

        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(officer.Http));
    }

    [Fact]
    public async Task A_role_counts_from_the_next_request_on_and_is_gone_as_fast()
    {
        using var officer = await _slipway.SignedInAsync("officer");

        await _slipway.CommandAsync("give", "officer", "officer");
        Assert.Equal(HttpStatusCode.OK, await AskAsync(officer.Http));

        await _slipway.CommandAsync("take", "officer", "officer");
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(officer.Http));
    }

    [Fact]
    public async Task A_role_in_another_application_is_none_in_this_one()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        await _slipway.RunSqlAsync("UPDATE slipway.person_role SET application = 'other'");

        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(officer.Http));
    }

    [Fact]
    public async Task Signing_out_ends_the_session_here_and_at_Keycloak()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        // It leads through Keycloak back to the page, and that to the sign-in, which asks for the password again.
        using var left = await officer.Http.PostAsync("/sign-out", null, Cancel);

        Assert.NotEqual(_slipway.Address.Authority, left.RequestMessage!.RequestUri!.Authority);
        Assert.Contains("type=\"password\"", await left.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(officer.Http));
    }

    [Fact]
    public async Task A_copy_of_the_cookie_is_worth_nothing_after_signing_out_and_other_sessions_go_on()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");
        using var elsewhere = await _slipway.SignedInAsync("officer");
        using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = _slipway.Address };
        copy.DefaultRequestHeaders.Add("Cookie", officer.Cookies.GetCookieHeader(_slipway.Address));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(copy));

        using var left = await officer.Http.PostAsync("/sign-out", null, Cancel);

        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(copy));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(elsewhere.Http));
    }

    [Fact]
    public async Task Whoever_signs_out_and_closes_the_browser_at_once_is_signed_out()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");
        using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = _slipway.Address };
        copy.DefaultRequestHeaders.Add("Cookie", officer.Cookies.GetCookieHeader(_slipway.Address));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(copy));
        _slipway.CloseBrowsersThatAsk("/sign-out");

        // Nobody is there to see the answer, whatever it is.
        using var unseen = await copy.PostAsync("/sign-out", null, Cancel);

        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(copy));
    }

    [Fact]
    public async Task Whoever_signs_in_again_is_the_same_person_and_brings_their_new_name()
    {
        using var before = await _slipway.SignedInAsync("officer", "officer");
        await _slipway.RunSqlAsync("UPDATE slipway.person SET name = 'before'");

        using var after = await _slipway.SignedInAsync("officer");

        Assert.Equal(HttpStatusCode.OK, await AskAsync(after.Http));
        Assert.EndsWith("  officer: officer", (await _slipway.CommandAsync("people")).Output.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Somebody_whom_the_database_no_longer_knows_signs_in_again()
    {
        using var officer = await _slipway.SignedInAsync("officer");
        await _slipway.RunSqlAsync("DELETE FROM slipway.session; DELETE FROM slipway.person");

        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(officer.Http));

        // Keycloak still knows the browser, so nobody has to enter anything.
        using var page = await officer.Http.GetAsync("/", Cancel);
        Assert.Equal((HttpStatusCode.OK, new Uri(_slipway.Address, "/")), (page.StatusCode, page.RequestMessage!.RequestUri));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(officer.Http));
    }

    [Fact]
    public async Task A_session_ends_after_twelve_hours_also_for_somebody_who_uses_it()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        _slipway.MoveOn(new TimeSpan(11, 50, 0));
        Assert.Equal(HttpStatusCode.OK, await AskAsync(officer.Http));

        _slipway.MoveOn(new TimeSpan(12, 0, 1));
        Assert.Equal(HttpStatusCode.Unauthorized, await AskAsync(officer.Http));
    }

    [Fact]
    public async Task No_script_can_read_the_cookie_and_no_form_of_another_site_brings_it()
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = _slipway.Address };
        using var officer = await _slipway.SignedInAsync("officer");
        using var left = new HttpRequestMessage(HttpMethod.Post, "/sign-out");
        left.Headers.Add("Cookie", officer.Cookies.GetCookieHeader(_slipway.Address));

        // The one that takes the cookie away has the same rules as the one that gave it.
        using var answer = await client.SendAsync(left, Cancel);

        var cookie = Assert.Single(answer.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("slipway=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_sign_in_that_fails_ends_on_a_page_with_a_way_back()
    {
        using var browser = new Browser(_slipway.Address);

        using var answer = await browser.Http.GetAsync("/signin-oidc?code=old&state=old", Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains("<a href=\"/\">", await answer.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_that_cannot_be_reached_is_told()
    {
        // Nothing listens there. Slipway starts all the same, since Keycloak may come up later.
        await using var alone = await Installation.StartAsync("http://127.0.0.1:1/realms/slipway");
        using var browser = new Browser(alone.Address);

        using var answer = await browser.Http.GetAsync("/", Cancel);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.Contains("<a href=\"/\">", await answer.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
    }

    private static async Task<HttpStatusCode> AskAsync(HttpClient http)
    {
        using var answer = await http.GetAsync(Companies, Cancel);
        return answer.StatusCode;
    }
}
