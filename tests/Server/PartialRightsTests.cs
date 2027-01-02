using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Slipway.Tests.Server;

/// <summary>What somebody gets to know and to do whose role lets them see only a part of the records.</summary>
public sealed class PartialRightsTests : IAsyncLifetime
{
    private const string Api = "/api/apps/permits/office/records";

    private Installation _slipway = null!;
    private string _own = "";
    private string _others = "";
    private string _company = "";
    private string _otherCompany = "";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Agents.StartAsync();
        _own = await Agents.IdAsync(_slipway, "paper", "code", "P1");
        _others = await Agents.IdAsync(_slipway, "paper", "code", "P2");
        _company = await Agents.IdAsync(_slipway, "company", "code", "A");
        _otherCompany = await Agents.IdAsync(_slipway, "company", "code", Agents.Other);
    }

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task Somebody_finds_only_what_belongs_to_their_company()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");

        Assert.Equal(("P1", 1), await ListedAsync(agent, "paper", "code"));
        Assert.Equal(("P1", 1), await ListedAsync(agent, "paper?list=to-propose/0", "code"));
        Assert.Equal(("P1", 1), await ListedAsync(agent, "paper?sort=code&descending=true", "code"));
        Assert.Equal(("GP-P1", 1), await ListedAsync(agent, "permit", "number"));
        Assert.Equal(("A", 1), await ListedAsync(agent, "company", "code"));
        var found = await agent.Http.GetFromJsonAsync<JsonElement>($"{Api}/company/choices", Cancel);
        Assert.Equal([_company], found.EnumerateArray().Select(one => one.GetProperty("id").GetString()));
        Assert.Empty((await agent.Http.GetFromJsonAsync<JsonElement>($"{Api}/company/choices?search={Agents.Other}", Cancel)).EnumerateArray());
    }

    /// <summary>A company by the sign-in is one beside those that records name.</summary>
    [Fact]
    public async Task Somebody_belongs_to_what_their_sign_in_says_and_to_what_records_say()
    {
        var (slipway, guest) = await StartWithGuestAsync();
        await using var disposed = slipway;
        using var signedIn = guest;

        Assert.Equal(["P2"], await CodesOfAsync());

        await slipway.RunSqlAsync(
            """
            INSERT INTO "app-permits".agent (_id, _version, person, company, status)
              SELECT gen_random_uuid(), 1, person.id, company._id, 'confirmed' FROM slipway.person, "app-permits".company WHERE issuer LIKE '%/guests' AND code = 'A'
            """);
        Assert.Equal(["P1", "P2"], await CodesOfAsync());

        async Task<List<string?>> CodesOfAsync() => [.. (await guest.Http.GetFromJsonAsync<JsonElement>("/api/apps/permits/shop/records/paper?sort=code", Cancel))
            .GetProperty("records").EnumerateArray().Select(paper => paper.GetProperty("values").GetProperty("code").GetString())];
    }

    /// <summary>Only there is it what they would have to choose. Elsewhere it may be one of several, or the very one that is refused.</summary>
    [Theory]
    [InlineData("belongsTo(company)", true)]
    [InlineData("code != '' and belongsTo(company)", true)]
    [InlineData("belongsTo(company) or code == 'P9'", false)]
    [InlineData("not belongsTo(company)", false)]
    public async Task A_form_begins_with_the_own_company_only_where_a_role_adds_no_record_of_another(string only, bool begins)
    {
        const string Role = "roles/agent.json";
        var role = Agents.Files.Single(file => file.File == Role).Content
            .Replace("\"create\", \"update\"], \"only\": \"belongsTo(company)\"", $"\"create\", \"update\"], \"only\": \"{only}\"", StringComparison.Ordinal);
        var (slipway, guest) = await StartWithGuestAsync((Role, role));
        await using var disposed = slipway;
        using var signedIn = guest;

        var site = await guest.Http.GetFromJsonAsync<JsonElement>("/api/apps/permits/shop", Cancel);

        var company = site.GetProperty("recordPages")[0].GetProperty("content")[0].GetProperty("fields").EnumerateArray()
            .Single(field => field.GetProperty("name").GetString() == "company");
        Assert.Equal(begins, company.GetProperty("begins").ValueKind == JsonValueKind.Object);
    }

    /// <summary>Whatever somebody tries with it, they cannot tell it from one that was never there.</summary>
    [Fact]
    public async Task What_belongs_to_others_is_as_if_it_were_not_there()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");

        foreach (var (method, address, body) in ((string, string, object?)[])[
            ("GET", "", null), ("GET", "/history", null),
            ("PATCH", "", Changed(2, ("code", "P3"))), ("PATCH", "", Changed(1, ("code", "P3"))), ("PATCH", "", Changed(2, ("code", ""))), ("PATCH", "", Changed(2)),
            ("POST", "/workflows/propose", new { version = 2, values = new { } }), ("POST", "/workflows/propose", new { version = 1, values = new { code = "x" } })])
        {
            var (there, never) = (await SendAsync(agent, method, $"paper/{_others}{address}", body), await SendAsync(agent, method, $"paper/{Guid.NewGuid()}{address}", body));

            Assert.Equal((HttpStatusCode.NotFound, never.Text), (there.Status, there.Text));
            Assert.Equal(there.Status, never.Status);
        }

        Assert.Equal(["P2 2"], await _slipway.ReadSqlAsync($"""SELECT code || ' ' || _version FROM "app-permits".paper WHERE _id = '{_others}'"""));
    }

    [Fact]
    public async Task What_a_role_does_not_name_is_in_no_answer()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");
        var officer = Assert.Single(await _slipway.ReadSqlAsync("SELECT id::text FROM slipway.person WHERE name = 'officer'"));

        foreach (var address in (string[])["paper", $"paper/{_own}", $"paper/{_own}/history", "permit", $"permit/{await Agents.IdAsync(_slipway, "permit", "number", "GP-P1")}"])
        {
            var (status, text) = await SendAsync(agent, "GET", address);
            Assert.Equal(HttpStatusCode.OK, status);
            foreach (var hidden in (string[])["proposedBy", officer, "officer", Agents.Other, "validFrom", "parts"])
            {
                Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task The_history_tells_people_only_which_changes_they_made_themselves()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");
        using var auditor = await _slipway.SignedInAsync("officer", "auditor");

        Assert.Equal(["programme-keeper", null], await PeopleAsync(agent));
        Assert.Equal(["programme-keeper", "officer"], await PeopleAsync(auditor));

        async Task<List<string?>> PeopleAsync(Browser browser) => [.. (await browser.Http.GetFromJsonAsync<JsonElement>($"{Api}/paper/{_own}/history", Cancel))
            .GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("person").GetString())];
    }

    [Fact]
    public async Task A_record_that_refers_to_one_of_others_does_not_tell_its_name()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");

        var rows = (await agent.Http.GetFromJsonAsync<JsonElement>($"{Api}/paper/{_own}", Cancel)).GetProperty("rows").GetProperty("lines").EnumerateArray().ToList();

        Assert.Equal("""{"company":"A"}""", rows[0].GetProperty("references").GetRawText());
        Assert.Equal("{}", rows[1].GetProperty("references").GetRawText());
    }

    [Fact]
    public async Task Nobody_enters_a_record_of_others()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");
        object Paper(string company, string line) => new { values = new { code = "P3", company }, rows = new { lines = new[] { new { values = new { company = line } } } } };

        Assert.Equal(HttpStatusCode.Created, (await SendAsync(agent, "POST", "paper", Paper(_company, _company))).Status);
        var others = await SendAsync(agent, "POST", "paper", Paper(_otherCompany, _otherCompany));
        var never = Guid.NewGuid().ToString();
        Assert.Equal((HttpStatusCode.UnprocessableEntity, (await SendAsync(agent, "POST", "paper", Paper(never, never))).Text), others);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(agent, "PATCH", $"paper/{_own}", Changed(2, ("company", _otherCompany)))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(agent, "PATCH", $"paper/{_own}", Changed(2, ("code", "P4")))).Status);
        Assert.Equal(["P2", "P3", "P4"], await CodesAsync());
    }

    /// <summary>A form sends all rows of a kind in which somebody changed one, also those that they did not touch.</summary>
    [Fact]
    public async Task A_row_that_refers_to_one_of_others_can_stay_as_it_is_and_cannot_be_copied()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");
        var rows = (await agent.Http.GetFromJsonAsync<JsonElement>($"{Api}/paper/{_own}", Cancel)).GetProperty("rows").GetProperty("lines").EnumerateArray()
            .Select(row => new { id = row.GetProperty("id").GetString(), values = new { company = row.GetProperty("values").GetProperty("company").GetString(), days = "8" } }).ToList();

        var copied = new { version = 2, values = new { }, rows = new { lines = new[] { new { rows[1].values } } } };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(agent, "PATCH", $"paper/{_own}", copied)).Status);
        var moved = new { version = 2, values = new { }, rows = new { lines = new[] { rows[0] with { values = rows[1].values }, rows[1] } } };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(agent, "PATCH", $"paper/{_own}", moved)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(agent, "PATCH", $"paper/{_own}", new { version = 2, values = new { }, rows = new { lines = rows } })).Status);

        Assert.Equal(["8", "8"], await _slipway.ReadSqlAsync($"""SELECT days::text FROM "app-permits"."paper.lines" WHERE _record = '{_own}'"""));
    }

    /// <summary>An auditor may see every company, so what keeps the paper where it is can only be the right to change it.</summary>
    [Fact]
    public async Task Nobody_moves_a_record_out_of_what_they_may_change()
    {
        using var both = await _slipway.SignedInAsync("programme-keeper", "agent", "auditor");

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(both, "PATCH", $"paper/{_own}", Changed(2, ("company", _otherCompany)))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(both, "POST", "paper",
            new { values = new { code = "P3", company = _otherCompany }, rows = new { lines = new[] { new { values = new { company = _company } } } } })).Status);

        Assert.Equal(["P1", "P2"], await CodesAsync());
        Assert.Equal(["A"], await _slipway.ReadSqlAsync($"""SELECT company.code FROM "app-permits".paper JOIN "app-permits".company ON company._id = paper.company WHERE paper._id = '{_own}'"""));
        Assert.Equal(["4"], await _slipway.ReadSqlAsync("SELECT count(*)::text FROM slipway.history"));
    }

    /// <summary>A reviser may change the lines of every paper, and sees those of P1 alone.</summary>
    [Fact]
    public async Task Nobody_replaces_rows_that_they_do_not_see()
    {
        using var reviser = await _slipway.SignedInAsync("programme-keeper", "reviser");
        object Lines(params object[] lines) => new { version = 2, values = new { }, rows = new { lines } };
        var line = new { values = new { company = _company } };

        // Whether a line is there already cannot be found out by entering it either.
        foreach (var entered in (object[])[Lines(line), Lines(), Lines(new { values = new { company = _otherCompany } })])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(reviser, "PATCH", $"paper/{_others}", entered)).Status);
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(reviser, "PATCH", $"paper/{_others}", Changed(2, ("code", "P3")))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(reviser, "PATCH", $"paper/{_own}", Lines(line))).Status);

        Assert.Equal(["P1 1", "P3 2"], await _slipway.ReadSqlAsync(
            """SELECT code || ' ' || (SELECT count(*) FROM "app-permits"."paper.lines" WHERE _record = paper._id) FROM "app-permits".paper ORDER BY code"""));
    }

    [Fact]
    public async Task Two_roles_together_allow_no_more_than_each()
    {
        using var both = await _slipway.SignedInAsync("programme-keeper", "agent", "auditor");

        Assert.Equal(("P1 P2", 2), await ListedAsync(both, "paper", "code"));
        var (own, others) = (await ShownAsync(_own), await ShownAsync(_others));

        Assert.Equal((true, 1), (own.GetProperty("mayUpdate").GetBoolean(), own.GetProperty("workflows").GetArrayLength()));
        Assert.Equal((false, 0), (others.GetProperty("mayUpdate").GetBoolean(), others.GetProperty("workflows").GetArrayLength()));
        Assert.Equal("officer", others.GetProperty("references").GetProperty("proposedBy").GetString());
        // They may see it, so nobody has to hide that it is there.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(both, "PATCH", $"paper/{_others}", Changed(2, ("code", "P3")))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(both, "POST", $"paper/{_others}/workflows/propose", new { version = 2, values = new { } })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(both, "POST", $"paper/{_own}/workflows/propose", new { version = 2, values = new { } })).Status);

        async Task<JsonElement> ShownAsync(string id) => await both.Http.GetFromJsonAsync<JsonElement>($"{Api}/paper/{id}", Cancel);
    }

    [Fact]
    public async Task Whoever_belongs_to_a_company_no_more_sees_nothing_of_it_from_the_next_request_on()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(agent, "GET", $"paper/{_own}")).Status);

        await _slipway.RunSqlAsync("""UPDATE "app-permits".agent SET status = 'ended'""");

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(agent, "GET", $"paper/{_own}")).Status);
        Assert.Equal(("", 0), await ListedAsync(agent, "paper", "code"));
        Assert.Equal(["P1", "P2"], await CodesAsync());
    }

    [Fact]
    public async Task A_site_shows_only_the_fields_and_lists_that_a_role_lets_somebody_see()
    {
        using var agent = await _slipway.SignedInAsync("programme-keeper", "agent");

        var site = await agent.Http.GetFromJsonAsync<JsonElement>("/api/apps/permits/office", Cancel);

        // Which papers wait for a decision would tell who proposed them.
        Assert.Equal(["to-propose", "companies", "permits"], Names(site.GetProperty("pages")));
        var (paper, permit) = (site.GetProperty("recordPages")[0].GetProperty("content")[0], site.GetProperty("recordPages")[1].GetProperty("content")[0]);
        Assert.Equal(["code", "company", "status", "reason"], Names(paper.GetProperty("fields")));
        Assert.Equal(["lines"], Names(paper.GetProperty("rows")));
        Assert.Equal(["number", "paper", "companyName", "validTo"], Names(permit.GetProperty("fields")));
        Assert.Empty(permit.GetProperty("rows").EnumerateArray());
        Assert.Equal(["code", "company", "status", "reason"], site.GetProperty("pages")[1].GetProperty("content")[0].GetProperty("columns").EnumerateArray().Select(column => column.GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(agent, "GET", "paper?list=to-decide/0")).Status);

        static IEnumerable<string?> Names(JsonElement all) => all.EnumerateArray().Select(one => one.GetProperty("name").GetString());
    }

    /// <summary>
    /// Starts it with a site for guests, who are agents there. The one who has signed in is of the other company, by what
    /// their account says.
    /// </summary>
    private static async Task<(Installation Slipway, Browser Guest)> StartWithGuestAsync(params (string File, string Content)[] more)
    {
        const string Company = "entities/company.json";
        var company = Agents.Files.Last(file => file.File == Company).Content.Replace("\"maxLength\": 9 }", "\"maxLength\": 20, \"unique\": true }", StringComparison.Ordinal);
        // Each account there says that it is of guests.example.
        var slipway = await Agents.StartAsync(
            [.. Installation.SignIn("guests", await Keycloak.GuestsAsync()), "--signIns:guests:claims:company", "hd"],
            [(Company, company),
            ("sign-ins/guests.json", """{ "label": { "vi": "Khách", "en": "Guests" }, "belongsTo": { "company": "code" }, "role": "agent" }"""),
            ("sites/shop.json", """{ "label": { "vi": "Cửa hàng", "en": "Shop" }, "signIn": "guests", "pages": ["companies"] }"""),
            .. more]);
        await slipway.RunSqlAsync($"""UPDATE "app-permits".company SET code = 'guests.example' WHERE code = '{Agents.Other}'""");
        var guest = new Browser(slipway.Address);
        (await guest.SignInAsync("officer", "/apps/permits/shop")).Dispose();
        return (slipway, guest);
    }

    private static object Changed(long version, params (string Field, string Value)[] values) => new { version, values = values.ToDictionary(value => value.Field, value => value.Value) };

    private static async Task<(HttpStatusCode Status, string Text)> SendAsync(Browser person, string method, string address, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{Api}/{address}") { Content = body is null ? null : JsonContent.Create(body) };
        using var answer = await person.Http.SendAsync(request, Cancel);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Cancel));
    }

    private static async Task<(string Values, int Total)> ListedAsync(Browser person, string address, string field)
    {
        var listed = await person.Http.GetFromJsonAsync<JsonElement>($"{Api}/{address}", Cancel);
        return (string.Join(' ', listed.GetProperty("records").EnumerateArray().Select(record => record.GetProperty("values").GetProperty(field).GetString())), listed.GetProperty("total").GetInt32());
    }

    private Task<IReadOnlyList<string>> CodesAsync() => _slipway.ReadSqlAsync("""SELECT code FROM "app-permits".paper ORDER BY code""");
}
