using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Slipway.Tests.Server;

/// <summary>
/// The sample, in which companies follow their applications. The first company has one that was assessed, sent back and
/// refused, the second has one that waits. Both accounts are those with which people try Slipway out.
/// </summary>
public sealed class ApplicantsTests : IAsyncLifetime
{
    private const string Site = "/trade-permits/companies";
    private const string Records = $"/api{Site}/records";
    private const string Office = "/api/trade-permits/office/records";

    private Installation _slipway = null!;
    private Browser _keeper = null!;
    private string _first = "";
    private string _second = "";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartSampleAsync();
        _keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper", "officer");
        using var officer = await _slipway.SignedInAsync("officer", "officer");
        var programme = await AddAsync(_keeper, "programme", new { values = new { name = "Coffee", direction = "export", days = "90" } });
        var product = await AddAsync(_keeper, "product", new { values = new { code = "P", name = "Beans" } });
        _first = await ApplyAsync("DN-0001", "First");
        _second = await ApplyAsync("DN-0002", "Second");
        await RunAsync(officer, 1, "propose", new { assessment = "HIDDEN-ASSESSMENT" });
        await RunAsync(_keeper, 2, "send-back", new { returnReason = "HIDDEN-RETURN" });
        await RunAsync(officer, 3, "reject", new { reason = "Too late" });

        async Task<string> ApplyAsync(string code, string name) => await AddAsync(officer, "application", new
        {
            values = new { company = await AddAsync(_keeper, "company", new { values = new { code, name } }), programme },
            rows = new { lines = new[] { new { values = new { product, quantity = "5" } } } },
        });

        async Task RunAsync(Browser person, int version, string workflow, object values)
        {
            using var done = await person.Http.PostAsJsonAsync($"{Office}/application/{_first}/workflows/{workflow}", new { version, values }, Cancel);
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        }
    }

    public ValueTask DisposeAsync()
    {
        _keeper.Dispose();
        return _slipway.DisposeAsync();
    }

    [Theory]
    [InlineData("first-company", true)]
    [InlineData("second-company", false)]
    public async Task A_company_finds_its_own_applications_and_none_of_others(string account, bool isFirst)
    {
        using var applicant = await EnterAsync(account);
        var (own, others) = isFirst ? (_first, _second) : (_second, _first);

        var listed = await applicant.Http.GetFromJsonAsync<JsonElement>($"{Records}/application", Cancel);
        Assert.Equal((1, own), (listed.GetProperty("total").GetInt32(), listed.GetProperty("records")[0].GetProperty("id").GetString()));
        var companies = await applicant.Http.GetFromJsonAsync<JsonElement>($"{Records}/company/choices", Cancel);
        Assert.StartsWith(isFirst ? "DN-0001" : "DN-0002", Assert.Single(companies.EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);
        foreach (var address in (string[])["", "/history"])
        {
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(applicant, $"{Records}/application/{own}{address}")).Status);
            Assert.Equal(await AskAsync(applicant, $"{Records}/application/{Guid.NewGuid()}{address}"), await AskAsync(applicant, $"{Records}/application/{others}{address}"));
        }
    }

    [Fact]
    public async Task An_applicant_changes_nothing()
    {
        using var applicant = await EnterAsync("second-company");

        using var changed = await applicant.Http.PatchAsJsonAsync($"{Records}/application/{_second}", new { version = 1, values = new { } }, Cancel);
        using var proposed = await applicant.Http.PostAsJsonAsync($"{Records}/application/{_second}/workflows/propose", new { version = 1, values = new { assessment = "x" } }, Cancel);
        using var added = await applicant.Http.PostAsJsonAsync($"{Records}/company", new { values = new { code = "DN-0003", name = "Third" } }, Cancel);
        using var permits = await applicant.Http.GetAsync($"{Records}/permit", Cancel);

        Assert.All([changed, proposed, added, permits], answer => Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode));
    }

    [Fact]
    public async Task What_officers_write_for_each_other_and_who_they_are_is_in_no_answer()
    {
        using var applicant = await EnterAsync("first-company");
        var officers = await _slipway.ReadSqlAsync("SELECT id::text FROM slipway.person WHERE name IN ('officer', 'programme-keeper')");
        Assert.Equal(2, officers.Count);

        foreach (var address in (string[])["", "/records/application", $"/records/application/{_first}", $"/records/application/{_first}/history"])
        {
            var (status, text) = await AskAsync(applicant, $"/api{Site}{address}");
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.All([.. officers, "HIDDEN", "\"assessment\"", "assessedBy", "decidedBy", "returnReason", "\"officer\"", "programme-keeper"], hidden => Assert.DoesNotContain(hidden, text, StringComparison.Ordinal));
        }

        Assert.Contains("Too late", (await AskAsync(applicant, $"{Records}/application/{_first}")).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_company_counts_from_the_moment_it_is_there_and_only_under_its_code()
    {
        await _slipway.RunSqlAsync("""UPDATE "app-trade-permits".company SET code = 'X' WHERE code = 'DN-0001'""");
        using var applicant = await EnterAsync("first-company");

        var site = await SiteAsync();
        Assert.Equal((0, "DN-0001"), (site.GetProperty("pages").GetArrayLength(), site.GetProperty("missing").GetProperty("code").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(applicant, $"{Records}/application")).Status);

        await _slipway.RunSqlAsync("""UPDATE "app-trade-permits".company SET code = 'DN-0001' WHERE code = 'X'""");
        site = await SiteAsync();
        Assert.Equal((1, JsonValueKind.Null), (site.GetProperty("pages").GetArrayLength(), site.GetProperty("missing").ValueKind));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(applicant, $"{Records}/application/{_first}")).Status);

        // The code moves to the other company, and so does what whoever has it may see.
        await _slipway.RunSqlAsync("""UPDATE "app-trade-permits".company SET code = 'X' WHERE code = 'DN-0001'; UPDATE "app-trade-permits".company SET code = 'DN-0001' WHERE code = 'DN-0002'""");
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(applicant, $"{Records}/application/{_first}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(applicant, $"{Records}/application/{_second}")).Status);

        async Task<JsonElement> SiteAsync() => await applicant.Http.GetFromJsonAsync<JsonElement>($"/api{Site}", Cancel);
    }

    [Theory]
    [InlineData("no-company")]
    [InlineData("two-companies")]
    public async Task An_account_that_does_not_name_one_company_is_not_let_in(string account)
    {
        using var browser = new Browser(_slipway.Address);

        using var page = await browser.SignInAsync(account, Site);

        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Contains("Doanh nghiệp", WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(Cancel)), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(browser, $"/api{Site}")).Status);
        Assert.Equal(["0 0"], await _slipway.ReadSqlAsync(
            $"SELECT (SELECT count(*) FROM slipway.person WHERE name = '{account}') || ' ' || (SELECT count(*) FROM slipway.session WHERE sign_in = 'companies')"));
    }

    [Fact]
    public async Task Another_claim_for_the_company_makes_everybody_sign_in_again()
    {
        using var before = await EnterAsync("first-company");

        await _slipway.RestartAsync("--signIns:companies:claims:company", "preferred_username");

        using var copy = new HttpClient(new SocketsHttpHandler { CookieContainer = before.Cookies }) { BaseAddress = _slipway.Address };
        using var refused = await copy.GetAsync($"/api{Site}", Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        using var after = await EnterAsync("first-company");
        Assert.Equal("first-company", (await after.Http.GetFromJsonAsync<JsonElement>($"/api{Site}", Cancel)).GetProperty("missing").GetProperty("code").GetString());
    }

    /// <summary>Whoever could change it would see the applications of any company.</summary>
    [Fact]
    public async Task Nobody_changes_the_code_of_the_company_in_their_own_account()
    {
        var realm = await Keycloak.CompaniesAsync();
        using var http = new HttpClient();
        using var asked = new FormUrlEncodedContent([new("grant_type", "password"), new("client_id", "own-account"), new("username", "first-company"), new("password", "first-company")]);
        using var token = await http.PostAsync($"{realm}/protocol/openid-connect/token", asked, Cancel);
        http.DefaultRequestHeaders.Authorization = new("Bearer", (await token.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("access_token").GetString());
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        object Account(string name, string code) => new { username = "first-company", email = "first-company@example.com", firstName = name, lastName = "Example", attributes = new { companyCode = new[] { code } } };

        using var renamed = await http.PostAsJsonAsync($"{realm}/account/", Account("Other", "DN-0001"), Cancel);
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        using var moved = await http.PostAsJsonAsync($"{realm}/account/", Account("First company", "DN-0002"), Cancel);

        var account = await http.GetFromJsonAsync<JsonElement>($"{realm}/account/", Cancel);
        Assert.Equal("DN-0001", account.GetProperty("attributes").GetProperty("companyCode")[0].GetString());
    }

    private async Task<Browser> EnterAsync(string account)
    {
        var browser = new Browser(_slipway.Address);
        using var page = await browser.SignInAsync(account, Site);
        Assert.Equal((HttpStatusCode.OK, Site), (page.StatusCode, page.RequestMessage!.RequestUri!.AbsolutePath));
        return browser;
    }

    private static async Task<string> AddAsync(Browser person, string entity, object entered)
    {
        using var added = await person.Http.PostAsJsonAsync($"{Office}/{entity}", entered, Cancel);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        return (await added.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("id").GetString()!;
    }

    private static async Task<(HttpStatusCode Status, string Text)> AskAsync(Browser browser, string address)
    {
        using var answer = await browser.Http.GetAsync(address, Cancel);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Cancel));
    }
}
