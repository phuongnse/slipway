using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Slipway.Server;

namespace Slipway.Tests.Server;

public sealed class StudioTests : IAsyncLifetime
{
    private const string Api = "/api/studio/permits";
    private const string Releases = $"{Api}/releases";
    private const string Companies = "/api/apps/permits/office/records/company";

    private static readonly (string, string) _phone = ("entities/company.json",
        """
        { "label": { "vi": "Doanh nghiệp", "en": "Company" }, "fields": [
          { "name": "code", "label": { "vi": "Mã số", "en": "Code" }, "type": "text", "required": true, "unique": true, "maxLength": 20 },
          { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true, "maxLength": 200 },
          { "name": "phone", "label": { "vi": "Điện thoại", "en": "Phone" }, "type": "text", "maxLength": 20 }] }
        """);

    // This server has no settings for it, so a release with it cannot be used here.
    private static readonly (string, string)[] _guests =
    [
        ("sign-ins/guests.json", """{ "label": { "vi": "Khách", "en": "Guests" } }"""),
        ("sites/guests.json", """{ "label": { "vi": "Khách", "en": "Guests" }, "signIn": "guests", "pages": ["companies"] }"""),
    ];

    private Installation _slipway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartWithStudioAsync();

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task Each_right_lets_somebody_do_its_part_from_the_next_click_on_until_it_is_taken()
    {
        await _slipway.ChangeAsync(_phone);
        using var browser = await _slipway.InStudioAsync("officer");
        var view = await browser.Http.GetFromJsonAsync<JsonElement>(Api, Cancel);
        Assert.Equal(("officer", 0), (view.GetProperty("person").GetString(), view.GetProperty("rights").GetArrayLength()));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (await AskAsync(browser), await GoBackAsync(browser, 1)));

        await CommandAsync("allow", "change");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (await AskAsync(browser), await GoBackAsync(browser, 1)));

        await CommandAsync("allow", "release");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (await AskAsync(browser), await GoBackAsync(browser, 1)));

        await CommandAsync("disallow", "release");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (await AskAsync(browser), await GoBackAsync(browser, 2)));

        await CommandAsync("disallow", "change");
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (await AskAsync(browser), await GoBackAsync(browser, 2)));
        Assert.Equal(["3"], await _slipway.ReadSqlAsync("SELECT max(number)::text FROM slipway.release"));

        async Task CommandAsync(string command, string right) => Assert.Equal(0, (await _slipway.CommandAsync(command, right, "officer")).Code);
    }

    /// <summary>Both use the same accounts here, so only Slipway keeps them apart.</summary>
    [Fact]
    public async Task Who_is_let_into_studio_is_not_let_into_the_application_nor_the_other_way_round()
    {
        using var builder = await _slipway.InStudioAsync("officer", "change", "release");
        using var keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Unauthorized), (await AskAsync(builder), await AskAsync(builder, Companies)));
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.OK), (await AskAsync(keeper), await AskAsync(keeper, Companies)));

        // Also not with the cookie of the one under the name of the other.
        using var plain = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = _slipway.Address };
        plain.DefaultRequestHeaders.Add("Cookie", $"slipway.permits.officers={CookieOf(builder, "slipway-studio")}; slipway-studio={CookieOf(keeper, "slipway.permits.officers")}");
        foreach (var address in (string[])[Api, Releases, Companies])
        {
            using var answer = await plain.GetAsync(address, Cancel);
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        }

        // Whoever signs in to the other as well is the same person, and still has nothing there.
        using var page = await builder.Http.GetAsync("/", Cancel);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync(builder, Companies));
        Assert.Equal(2, (await _slipway.ReadSqlAsync("SELECT name FROM slipway.person")).Count);
    }

    [Fact]
    public async Task Nobody_is_told_anything_without_signing_in_or_at_another_address()
    {
        using var nobody = new Browser(_slipway.Address);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (await AskAsync(nobody, Api), await AskAsync(nobody)));
        using var builder = await _slipway.InStudioAsync("officer", "release");
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await AskAsync(builder, "/api/studio/other"), await AskAsync(builder, "/studio/other/releases")));
        Assert.Equal(HttpStatusCode.NotFound, await GoBackAsync(builder, 7));

        // Whoever opens what can only be sent is told so, and led to where Studio begins.
        using var opened = await builder.Http.GetAsync("/studio/permits/sign-out", Cancel);
        Assert.Equal(HttpStatusCode.NotFound, opened.StatusCode);
        Assert.Contains("href=\"/studio\"", await opened.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whoever_signs_out_of_studio_is_signed_out_there_and_at_Keycloak()
    {
        using var builder = await _slipway.InStudioAsync("officer", "change");
        using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = _slipway.Address };
        copy.DefaultRequestHeaders.Add("Cookie", $"slipway-studio={CookieOf(builder, "slipway-studio")}");
        using (var before = await copy.GetAsync(Releases, Cancel))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        // It leads through Keycloak back to Studio, and that to the sign-in, which asks for the password again.
        using var left = await builder.Http.PostAsync("/studio/permits/sign-out", null, Cancel);

        Assert.NotEqual(_slipway.Address.Authority, left.RequestMessage!.RequestUri!.Authority);
        Assert.Contains("type=\"password\"", await left.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
        using var after = await copy.GetAsync(Releases, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task The_releases_say_who_made_them_and_what_they_changed_in_the_words_of_the_application()
    {
        await _slipway.ChangeAsync(_phone, ("roles/guest.json", """{ "records": [{ "entity": "company", "may": ["read"] }] }"""),
            ("application.json", """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "UTC" }"""));
        using var builder = await _slipway.InStudioAsync("officer", "release");
        Assert.Equal(HttpStatusCode.OK, await GoBackAsync(builder, 1));

        var shown = await ShownAsync(builder);

        Assert.Equal((3, 3), (shown.GetProperty("total").GetInt32(), shown.GetProperty("newest").GetProperty("number").GetInt32()));
        Assert.Equal(
            [
                "3 officer: changed settings , changed entity Company, removed role guest",
                "2 : added role guest, changed settings , changed entity Company",
                "1  first: ",
            ],
            shown.GetProperty("releases").EnumerateArray().Select(Told));

        builder.Http.DefaultRequestHeaders.Remove("Accept-Language");
        builder.Http.DefaultRequestHeaders.Add("Accept-Language", "vi");
        Assert.Contains("entity Doanh nghiệp", Told((await ShownAsync(builder)).GetProperty("releases")[0]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_comes_in_pages_and_each_release_is_compared_with_the_one_before()
    {
        await _slipway.RunSqlAsync("""
            INSERT INTO slipway.release (application, number, files)
            SELECT application, later, files || jsonb_build_object('pages/p' || later || '.json', '{ "label": { "en": "P' || later || '" } }') FROM slipway.release, generate_series(2, 22) later
            """);
        using var builder = await _slipway.InStudioAsync("officer", "change");

        var (first, second) = (await ShownAsync(builder), await ShownAsync(builder, 1));

        Assert.Equal(Enumerable.Range(3, 20).Reverse(), first.GetProperty("releases").EnumerateArray().Select(one => one.GetProperty("number").GetInt32()));
        Assert.EndsWith(": added page P3, removed page P2", Told(first.GetProperty("releases")[19]), StringComparison.Ordinal);
        Assert.Equal(["2 : added page P2", "1  first: "], second.GetProperty("releases").EnumerateArray().Select(Told));
        Assert.Equal((22, 22), (second.GetProperty("total").GetInt32(), second.GetProperty("newest").GetProperty("number").GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, await AskAsync(builder, $"{Releases}?page=-1"));
    }

    [Fact]
    public async Task Somebody_who_has_not_seen_the_newest_release_does_not_undo_it()
    {
        using var builder = await _slipway.InStudioAsync("officer", "release");
        await _slipway.ChangeAsync(_phone);
        var seen = (await ShownAsync(builder)).GetProperty("newest");
        await _slipway.ChangeAsync(_phone, ("roles/guest.json", """{ "records": [{ "entity": "company", "may": ["read"] }] }"""));

        using var answer = await AskBackAsync(builder, 1, seen);
        Assert.Equal((HttpStatusCode.Conflict, "newRelease"), (answer.StatusCode, (await answer.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("refusal").GetString()));
        Assert.Equal(["3"], await _slipway.ReadSqlAsync("SELECT max(number)::text FROM slipway.release"));

        // Of two who have seen the same, one goes back.
        seen = (await ShownAsync(builder)).GetProperty("newest");
        var both = await Task.WhenAll(AskBackAsync(builder, 1, seen), AskBackAsync(builder, 2, seen));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(one => one.StatusCode).Order());
        Assert.Equal(["4"], await _slipway.ReadSqlAsync("SELECT max(number)::text FROM slipway.release"));
    }

    [Fact]
    public async Task What_stands_in_the_way_is_told_by_the_names_that_people_know()
    {
        using var builder = await _slipway.InStudioAsync("officer", "release");
        await _slipway.ChangeAsync((_phone.Item1, _phone.Item2.Replace(", \"maxLength\": 200", "", StringComparison.Ordinal)));
        await _slipway.RunSqlAsync("""INSERT INTO "app-permits".company (_id, _version, code, name, phone) VALUES (gen_random_uuid(), 1, 'A1', repeat('a', 201), '123'), (gen_random_uuid(), 1, 'B2', 'Second', NULL)""");

        using var answer = await AskBackAsync(builder, 1);

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        var refused = await answer.Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal("notReleased", refused.GetProperty("refusal").GetString());
        // The field that is gone stands only in the release that runs.
        Assert.Equal(
            ["gone Company Phone 1 ", "tooLong Company Name 1 200"],
            refused.GetProperty("problems").EnumerateArray().Select(problem => problem.GetProperty("stuck")).Select(stuck =>
                $"{stuck.GetProperty("why").GetString()} {stuck.GetProperty("entity").GetString()} {stuck.GetProperty("field").GetString()} {stuck.GetProperty("count").GetInt32()} {stuck.GetProperty("limit").GetString()}"));
        Assert.Equal(["2"], await _slipway.ReadSqlAsync("SELECT max(number)::text FROM slipway.release"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task While_the_newest_release_cannot_be_used_studio_works_and_leads_back(bool startedSince)
    {
        using var keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");
        await _slipway.ChangeAsync(_guests);
        if (startedSince)
        {
            await _slipway.RestartAsync();
        }

        using var builder = await _slipway.InStudioAsync("officer", "release");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK), (await AskAsync(builder, "/"), await AskAsync(builder)));

        // To the same release again there is no way, and it is told why it cannot be used here.
        using (var refused = await AskBackAsync(builder, 2))
        {
            var problem = (await refused.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("problems")[0];
            Assert.Equal((HttpStatusCode.Conflict, JsonValueKind.Null), (refused.StatusCode, problem.GetProperty("stuck").ValueKind));
            Assert.Contains("signIns:guests:address", problem.GetProperty("message").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, await GoBackAsync(builder, 1));

        // Whoever was signed in to the application still is.
        using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = _slipway.Address };
        copy.DefaultRequestHeaders.Add("Cookie", $"slipway.permits.officers={CookieOf(keeper, "slipway.permits.officers")}");
        using var records = await copy.GetAsync(Companies, Cancel);
        Assert.Equal(HttpStatusCode.OK, records.StatusCode);
    }

    [Fact]
    public async Task Where_a_server_starts_without_a_release_that_it_can_use_people_can_still_sign_out()
    {
        using var keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");
        using var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false });
        copy.DefaultRequestHeaders.Add("Cookie", $"slipway.permits.officers={CookieOf(keeper, "slipway.permits.officers")}");
        await _slipway.ChangeAsync(_guests);
        await _slipway.RestartAsync();

        using var left = await copy.PostAsync(new Uri(_slipway.Address, "/apps/permits/office/sign-out?sign-in=officers"), null, Cancel);

        Assert.Equal(HttpStatusCode.OK, left.StatusCode);
        Assert.Empty(await _slipway.ReadSqlAsync("SELECT id::text FROM slipway.session"));
    }

    [Fact]
    public async Task Before_anything_is_released_a_server_with_studio_waits_for_it()
    {
        await _slipway.RunSqlAsync("CREATE TABLE kept AS SELECT * FROM slipway.release; DELETE FROM slipway.release");
        await _slipway.RestartAsync();
        using var builder = await _slipway.InStudioAsync("officer", "release");
        Assert.Equal(0, (await ShownAsync(builder)).GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await AskAsync(builder, "/"));

        await _slipway.RunSqlAsync("INSERT INTO slipway.release SELECT * FROM kept");

        Assert.Equal(HttpStatusCode.OK, await AskAsync(builder, "/"));
    }

    [Fact]
    public async Task Without_its_settings_there_is_no_studio()
    {
        await using var slipway = await Installation.StartAsync("http://127.0.0.1:1/realms/slipway");
        using var browser = new Browser(slipway.Address);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (await AskAsync(browser, "/studio"), await AskAsync(browser, Api)));
    }

    [Theory]
    [InlineData("studio:address", "https://example.com", "--studio:client")]
    [InlineData("studio:address", "http://example.com", "https://")]
    [InlineData("studio:claims:company", "code", "studio:claims")]
    [InlineData("studio:requires", "example.com", "studio:requires")]
    public async Task A_part_of_the_settings_of_studio_that_is_wrong_is_told_at_the_start(string setting, string value, string told)
    {
        string[] settings = [.. Installation.Settings(_slipway.Database, "http://127.0.0.1:1"), $"--{setting}={value}"];

        var refused = await Assert.ThrowsAsync<RefusedApplicationException>(() => SlipwayServer.BuildAsync(settings));

        Assert.Contains(told, refused.Message, StringComparison.Ordinal);
    }

    private static string Told(JsonElement release) =>
        $"{release.GetProperty("number").GetInt32()} {release.GetProperty("by").GetString()}{(release.GetProperty("first").GetBoolean() ? " first" : "")}: "
        + string.Join(", ", release.GetProperty("changes").EnumerateArray().Select(change => $"{change.GetProperty("how").GetString()} {change.GetProperty("kind").GetString()} {change.GetProperty("label").GetString()}"));

    private string CookieOf(Browser browser, string name) => browser.Cookies.GetCookies(_slipway.Address)[name]!.Value;

    private static Task<JsonElement> ShownAsync(Browser builder, int page = 0) => builder.Http.GetFromJsonAsync<JsonElement>($"{Releases}?page={page}", Cancel);

    private static async Task<HttpStatusCode> AskAsync(Browser browser, string address = Releases)
    {
        using var answer = await browser.Http.GetAsync(address, Cancel);
        return answer.StatusCode;
    }

    private async Task<HttpStatusCode> GoBackAsync(Browser browser, int release)
    {
        using var answer = await AskBackAsync(browser, release);
        return answer.StatusCode;
    }

    /// <param name="seen">The newest release that the person saw, or nothing when it is the one that there is now.</param>
    private async Task<HttpResponseMessage> AskBackAsync(Browser browser, int release, JsonElement? seen = null)
    {
        object newest = seen ?? JsonSerializer.Deserialize<object>(Assert.Single(await _slipway.ReadSqlAsync(
            "SELECT json_build_object('number', number, 'at', at)::text FROM slipway.release ORDER BY number DESC LIMIT 1")))!;
        return await browser.Http.PostAsJsonAsync($"{Releases}/{release}/back", new { newest }, Cancel);
    }
}
