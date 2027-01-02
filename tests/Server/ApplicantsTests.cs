using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Slipway.Tests.Server;

/// <summary>
/// The sample, in which companies enter and follow their applications. The first company has one that was assessed, sent back and
/// refused, the second has one that waits. Both accounts are those with which people try Slipway out.
/// </summary>
public sealed class ApplicantsTests : IAsyncLifetime
{
    private const string Site = "/apps/trade-permits/companies";
    private const string Records = $"/api{Site}/records";
    private const string Office = "/api/apps/trade-permits/office/records";

    private Installation _slipway = null!;
    private Browser _keeper = null!;
    private Browser _officer = null!;
    private string _first = "";
    private string _second = "";
    private string _firstCompany = "";
    private string _secondCompany = "";
    private string _programme = "";
    private string _product = "";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartSampleAsync();
        _keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper", "officer");
        _officer = await _slipway.SignedInAsync("officer", "officer");
        _programme = await AddAsync(_keeper, "programme", new { values = new { name = "Coffee", direction = "export", days = "90" } });
        _product = await AddAsync(_keeper, "product", new { values = new { code = "P", name = "Beans" } });
        _firstCompany = await AddAsync(_keeper, "company", new { values = new { code = "DN-0001", name = "First" } });
        _secondCompany = await AddAsync(_keeper, "company", new { values = new { code = "DN-0002", name = "Second" } });
        _first = await AddAsync(_officer, "application", Entered(_firstCompany, "5"));
        _second = await AddAsync(_officer, "application", Entered(_secondCompany, "5"));
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_officer, _first, 1, "propose", new { assessment = "HIDDEN-ASSESSMENT" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_keeper, _first, 2, "send-back", new { returnReason = "HIDDEN-RETURN" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_officer, _first, 3, "reject", new { reason = "Too late" })).Status);
    }

    public ValueTask DisposeAsync()
    {
        _keeper.Dispose();
        _officer.Dispose();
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
    public async Task A_company_enters_applications_for_itself_alone()
    {
        using var applicant = await EnterAsync("first-company");
        var site = await applicant.Http.GetFromJsonAsync<JsonElement>($"/api{Site}", Cancel);
        var begins = BeginsIn(site, "company");
        Assert.Equal((_firstCompany, "DN-0001 · First"), (begins.GetProperty("id").GetString(), begins.GetProperty("text").GetString()));
        Assert.Equal(JsonValueKind.Null, BeginsIn(site, "programme").ValueKind);

        var added = await SendAsync(applicant, "POST", "application", Entered(_firstCompany, "7"));
        var others = await SendAsync(applicant, "POST", "application", Entered(_secondCompany, "7"));
        var never = await SendAsync(applicant, "POST", "application", Entered(Guid.NewGuid().ToString(), "7"));
        var none = await SendAsync(applicant, "POST", "application", Entered(null, "7"));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity], [added.Status, others.Status, none.Status]);
        Assert.Equal(never, others);
        Assert.Equal(["DN-0001 rejected", "DN-0001 submitted", "DN-0002 submitted"], await _slipway.ReadSqlAsync(
            """SELECT code || ' ' || status FROM "app-trade-permits".application JOIN "app-trade-permits".company ON company._id = company ORDER BY 1"""));
    }

    /// <summary>Officers enter applications for every company, so none is theirs.</summary>
    [Fact]
    public async Task The_form_of_an_officer_begins_with_no_company()
    {
        var site = await _keeper.Http.GetFromJsonAsync<JsonElement>("/api/apps/trade-permits/office", Cancel);

        Assert.Equal(JsonValueKind.Null, BeginsIn(site, "company").ValueKind);
    }

    [Fact]
    public async Task A_company_completes_what_an_officer_asks_for_and_submits_it_again()
    {
        using var applicant = await EnterAsync("second-company");
        using var another = await EnterAsync("first-company");
        var address = $"application/{_second}";
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeAsync(applicant, 1, "6")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(applicant, 1, "resubmit")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await StepAsync(applicant, 1, "ask-for-more", new { missing = "x" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await StepAsync(_keeper, 1, "ask-for-more")).Status);

        Assert.Equal(HttpStatusCode.OK, (await StepAsync(_keeper, 1, "ask-for-more", new { missing = "How much is it?" })).Status);
        Assert.Equal(0, await WaitingAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await StepAsync(_keeper, 2, "propose", new { assessment = "Good" })).Status);
        var asked = JsonSerializer.Deserialize<JsonElement>((await SendAsync(applicant, "GET", address)).Text);
        Assert.Equal("How much is it?", asked.GetProperty("values").GetProperty("missing").GetString());
        Assert.True(asked.GetProperty("mayUpdate").GetBoolean());
        Assert.Equal(["resubmit"], asked.GetProperty("workflows").EnumerateArray().Select(one => one.GetString()));

        // It cannot be moved to another company, nor can another one touch it.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(applicant, "PATCH", address, new { version = 2, values = new { company = _firstCompany } })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ChangeAsync(another, 2, "6")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await StepAsync(another, 2, "resubmit")).Status);

        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(applicant, 2, "6")).Status);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(applicant, 3, "8")).Status);
        Assert.Equal(HttpStatusCode.OK, (await StepAsync(applicant, 4, "resubmit")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeAsync(applicant, 5, "9")).Status);

        // A colleague whose form is from before that hears that it has changed. Another company hears nothing of it.
        var late = await ChangeAsync(applicant, 4, "9");
        Assert.Equal((HttpStatusCode.Conflict, "changed"), (late.Status, JsonSerializer.Deserialize<JsonElement>(late.Text).GetProperty("refusal").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await ChangeAsync(another, 4, "9")).Status);
        Assert.Equal(1, await WaitingAsync());

        // Whoever assesses it again sees what was missing, until it goes on.
        Assert.Equal(["submitted How much is it? 8"], await StateAsync());
        Assert.Equal(HttpStatusCode.OK, (await StepAsync(_keeper, 5, "propose", new { assessment = "Good" })).Status);
        Assert.Equal(["proposed - 8"], await StateAsync());

        Task<(HttpStatusCode Status, string Text)> ChangeAsync(Browser person, int version, string quantity) =>
            SendAsync(person, "PATCH", address, new { version, values = new { }, rows = new { lines = new[] { new { values = new { product = _product, quantity } } } } });

        Task<(HttpStatusCode Status, string Text)> StepAsync(Browser person, int version, string workflow, object? values = null) => RunAsync(person, _second, version, workflow, values);

        async Task<int> WaitingAsync() =>
            (await _keeper.Http.GetFromJsonAsync<JsonElement>($"{Office}/application?list=to-assess/0", Cancel)).GetProperty("total").GetInt32();

        Task<IReadOnlyList<string>> StateAsync() => _slipway.ReadSqlAsync(
            $"""SELECT status || ' ' || coalesce(missing, '-') || ' ' || quantity FROM "app-trade-permits".application JOIN "app-trade-permits"."application.lines" ON _record = application._id WHERE application._id = '{_second}'""");
    }

    /// <summary>Some applications come on paper, and some companies never answer.</summary>
    [Fact]
    public async Task Officers_complete_an_application_themselves_or_refuse_it()
    {
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_keeper, _second, 1, "ask-for-more", new { missing = "x" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(_keeper, "PATCH", $"application/{_second}", new { version = 2, values = new { company = _firstCompany } })).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_keeper, _second, 3, "resubmit")).Status);

        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_keeper, _second, 4, "ask-for-more", new { missing = "y" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_keeper, _second, 5, "reject", new { reason = "No answer" })).Status);
    }

    [Fact]
    public async Task An_applicant_does_nothing_that_is_for_officers()
    {
        using var applicant = await EnterAsync("second-company");

        foreach (var (method, address, body) in ((string, string, object)[])
        [
            ("POST", $"application/{_second}/workflows/propose", new { version = 1, values = new { assessment = "x" } }),
            ("POST", $"application/{_second}/workflows/reject", new { version = 1, values = new { reason = "x" } }),
            ("POST", "company", new { values = new { code = "DN-0003", name = "Third" } }),
            ("POST", "programme", new { values = new { name = "Tea", direction = "export", days = "90" } }),
            ("POST", "permit", new { values = new { } }),
        ])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(applicant, method, address, body)).Status);
        }
    }

    [Fact]
    public async Task A_company_finds_its_own_permits_and_none_of_others()
    {
        var permit = await IssueAsync();
        using var own = await EnterAsync("second-company");
        using var another = await EnterAsync("first-company");

        var listed = JsonSerializer.Deserialize<JsonElement>((await SendAsync(own, "GET", "permit")).Text);
        Assert.Equal((1, permit), (listed.GetProperty("total").GetInt32(), listed.GetProperty("records")[0].GetProperty("id").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(own, "GET", $"permit/{permit}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(own, "PATCH", $"permit/{permit}", new { version = 1, values = new { } })).Status);
        Assert.Equal(0, JsonSerializer.Deserialize<JsonElement>((await SendAsync(another, "GET", "permit")).Text).GetProperty("total").GetInt32());
        foreach (var address in (string[])["", "/history"])
        {
            Assert.Equal(await SendAsync(another, "GET", $"permit/{Guid.NewGuid()}{address}"), await SendAsync(another, "GET", $"permit/{permit}{address}"));
        }
    }

    [Fact]
    public async Task What_officers_write_for_each_other_and_who_they_are_is_in_no_answer()
    {
        var permit = await IssueAsync();
        using var first = await EnterAsync("first-company");
        using var second = await EnterAsync("second-company");
        var officers = await _slipway.ReadSqlAsync("SELECT id::text FROM slipway.person WHERE name IN ('officer', 'programme-keeper')");
        Assert.Equal(2, officers.Count);

        foreach (var (applicant, address) in ((Browser, string)[])
        [
            (first, ""), (first, "/records/application"), (first, $"/records/application/{_first}"), (first, $"/records/application/{_first}/history"),
            (second, $"/records/application/{_second}"), (second, $"/records/application/{_second}/history"),
            (second, "/records/permit"), (second, $"/records/permit/{permit}"), (second, $"/records/permit/{permit}/history"),
        ])
        {
            var (status, text) = await AskAsync(applicant, $"/api{Site}{address}");
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.All([.. officers, "HIDDEN", "\"assessment\"", "assessedBy", "decidedBy", "returnReason", "\"officer\"", "programme-keeper"], hidden => Assert.DoesNotContain(hidden, text, StringComparison.Ordinal));
        }

        Assert.Contains("Too late", (await AskAsync(first, $"{Records}/application/{_first}")).Text, StringComparison.Ordinal);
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
        Assert.Equal((2, JsonValueKind.Null), (site.GetProperty("pages").GetArrayLength(), site.GetProperty("missing").ValueKind));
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

    private object Entered(string? company, string quantity) =>
        new { values = new { company, programme = _programme }, rows = new { lines = new[] { new { values = new { product = _product, quantity } } } } };

    /// <summary>Has a permit issued for the second company.</summary>
    /// <returns>Its id.</returns>
    private async Task<string> IssueAsync()
    {
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_officer, _second, 1, "propose", new { assessment = "HIDDEN-ASSESSMENT" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await RunAsync(_keeper, _second, 2, "issue")).Status);
        return Assert.Single(await _slipway.ReadSqlAsync("""SELECT _id::text FROM "app-trade-permits".permit"""));
    }

    /// <returns>With what the form for a new application begins in a field.</returns>
    private static JsonElement BeginsIn(JsonElement site, string field) => site.GetProperty("recordPages")[0].GetProperty("content")[0].GetProperty("fields").EnumerateArray()
        .Single(one => one.GetProperty("name").GetString() == field).GetProperty("begins");

    /// <summary>Lets an application take a step, at the site from which the person has come.</summary>
    private Task<(HttpStatusCode Status, string Text)> RunAsync(Browser person, string application, int version, string workflow, object? values = null) =>
        SendAsync(person, "POST", $"application/{application}/workflows/{workflow}", new { version, values = values ?? new { } });

    /// <summary>Asks for something of the records, at the site from which the person has come.</summary>
    private async Task<(HttpStatusCode Status, string Text)> SendAsync(Browser person, string method, string address, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{(person == _keeper || person == _officer ? Office : Records)}/{address}") { Content = body is null ? null : JsonContent.Create(body) };
        using var answer = await person.Http.SendAsync(request, Cancel);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Cancel));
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
