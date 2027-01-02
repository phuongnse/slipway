using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Slipway.Tests.Server;

/// <summary>Rows and pages of single records, as the browser asks for them.</summary>
public sealed class RowsApiTests : IAsyncLifetime
{
    private const string Records = "/api/apps/permits/office/records/permit";
    private const string Page = "/apps/permits/office/permit";

    private Installation _slipway = null!;
    private Browser _officer = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Permits.StartAsync();
        _officer = await _slipway.SignedInAsync("officer", "officer");
    }

    public async ValueTask DisposeAsync()
    {
        _officer.Dispose();
        await _slipway.DisposeAsync();
    }

    [Fact]
    public async Task A_record_is_sent_and_given_with_its_rows_and_listed_without_them()
    {
        var company = Assert.Single(await _slipway.ReadSqlAsync("""SELECT _id::text FROM "app-permits".company WHERE code = 'C1'"""));

        var (status, made) = await SendAsync(HttpMethod.Post, Records, $$"""{ "values": {}, "rows": { "lines": [{ "values": { "company": "{{company}}", "days": "7" } }] } }""");

        Assert.Equal(HttpStatusCode.Created, status);
        var id = made.GetProperty("id").GetGuid();
        var row = Assert.Single(await _slipway.ReadSqlAsync("""SELECT _id::text FROM "app-permits"."permit.lines" """));
        Assert.Equal(
            $$$$"""{"id":"{{{{id}}}}","version":1,"values":{"number":"GP-001","note":null},"references":{},"mayUpdate":true,"title":"GP-001","rows":{"lines":[{"id":"{{{{row}}}}","values":{"company":"{{{{company}}}}","days":"7"},"references":{"company":"C1"}}]},"workflows":[]}""",
            await _officer.Http.GetStringAsync($"{Records}/{id}", Cancel));
        Assert.DoesNotContain("rows", await _officer.Http.GetStringAsync(Records, Cancel), StringComparison.Ordinal);

        (status, var changed) = await SendAsync(HttpMethod.Patch, $"{Records}/{id}", $$"""{ "version": 1, "values": {}, "rows": { "lines": [{ "id": "{{row}}", "values": { "company": "{{company}}", "days": "8" } }] } }""");
        Assert.Equal((HttpStatusCode.OK, 2), (status, changed.GetProperty("version").GetInt32()));
        Assert.Equal(["C1 8"], await Permits.RowsAsync(_slipway));

        // The moment is the only thing that is not known here.
        await _slipway.RunSqlAsync("UPDATE slipway.history SET at = '2026-03-01T20:30:00Z'");
        Assert.Equal(
            $$$$$"""{"entries":[{"version":2,"person":"officer","at":"2026-03-01T20:30:00+00:00","added":false,"workflow":null,"fields":{},"rows":{"lines":[{"row":"{{{{{row}}}}}","was":"changed","changes":{"days":{"old":"7","new":"8"}},"unchanged":{"company":"{{{{{company}}}}}"}}]}},"""
            + $$$$$"""{"version":1,"person":"officer","at":"2026-03-01T20:30:00+00:00","added":true,"workflow":null,"fields":{"number":{"old":null,"new":"GP-001"}},"rows":{"lines":[{"row":"{{{{{row}}}}}","was":"added","changes":{"company":{"old":null,"new":"{{{{{company}}}}}"},"days":{"old":null,"new":"7"}},"unchanged":{}}]}}],"""
            + $$$"""
              "references":{"{{{company}}}":"C1"},"workflows":{},"total":2,"pageSize":20}
              """,
            await _officer.Http.GetStringAsync($"{Records}/{id}/history", Cancel));
    }

    [Fact]
    public async Task The_history_of_a_record_is_for_those_who_may_read_it_and_changed_by_nobody()
    {
        var permit = await Permits.AddAsync(_slipway, "C1");
        using var stranger = await _slipway.SignedInAsync("programme-keeper");

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(stranger, HttpMethod.Get, $"{permit}/history"));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(_officer, HttpMethod.Get, $"{permit}/history?page=1"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(_officer, HttpMethod.Get, $"{permit}/history?page=-1"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(_officer, HttpMethod.Get, $"{Guid.NewGuid()}/history"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await StatusAsync(_officer, HttpMethod.Delete, $"{permit}/history"));

        static async Task<HttpStatusCode> StatusAsync(Browser browser, HttpMethod method, string record)
        {
            using var request = new HttpRequestMessage(method, $"{Records}/{record}");
            using var answer = await browser.Http.SendAsync(request, Cancel);
            return answer.StatusCode;
        }
    }

    [Fact]
    public async Task What_is_wrong_in_a_row_names_the_row()
    {
        var (status, refused) = await SendAsync(HttpMethod.Post, Records, """{ "values": { "note": "Far too long" }, "rows": { "lines": [{ "values": { "company": "C1", "days": "1" } }] } }""");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(
            """[{"field":"note","code":"tooLong","row":null},{"field":"company","code":"notARecord","row":{"of":"lines","index":0}}]""",
            refused.GetProperty("problems").GetRawText());
    }

    [Theory]
    [InlineData("""{ "lines": null }""")]
    [InlineData("""{ "lines": [null] }""")]
    [InlineData("""{ "lines": [{ }] }""")]
    [InlineData("""{ "lines": [{ "id": "1", "values": { } }] }""")]
    [InlineData("""[]""")]
    public async Task Rows_that_cannot_be_read_are_refused(string rows)
    {
        // Had the first been read as no rows, it would take away all that there are.
        var permit = await Permits.AddAsync(_slipway, "C1");

        using var sent = new StringContent($$"""{ "version": 1, "values": {}, "rows": {{rows}} }""", Encoding.UTF8, "application/json");
        using var answer = await _officer.Http.PatchAsync($"{Records}/{permit}", sent, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Equal(["C1 1"], await Permits.RowsAsync(_slipway));
    }

    [Fact]
    public async Task Whoever_may_only_look_at_a_record_changes_none_of_its_rows()
    {
        var permit = await Permits.AddAsync(_slipway, "C1");
        using var keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");

        using var found = await keeper.Http.GetAsync($"{Records}/{permit}", Cancel);
        using var changed = await keeper.Http.PatchAsJsonAsync($"{Records}/{permit}", new { version = 1, values = new { }, rows = new { lines = Array.Empty<object>() } }, Cancel);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (found.StatusCode, changed.StatusCode));
        Assert.Equal(["C1 1"], await Permits.RowsAsync(_slipway));
    }

    [Theory]
    [InlineData("officer", true)]
    [InlineData("programme-keeper", false)]
    public async Task A_site_tells_the_page_of_a_record_apart_from_the_menu(string role, bool mayWrite)
    {
        using var person = await _slipway.SignedInAsync("programme-keeper", role);

        var site = await person.Http.GetFromJsonAsync<JsonElement>("/api/apps/permits/office", Cancel);

        Assert.Equal("companies", Assert.Single(site.GetProperty("pages").EnumerateArray()).GetProperty("name").GetString());
        var page = Assert.Single(site.GetProperty("recordPages").EnumerateArray());
        Assert.Equal("permit", page.GetProperty("name").GetString());
        var table = site.GetProperty("pages")[0].GetProperty("content")[0];
        var record = page.GetProperty("content")[0];
        Assert.Equal(("table", "permit", "record"), (table.GetProperty("show").GetString(), table.GetProperty("opens").GetString(), record.GetProperty("show").GetString()));
        Assert.All([table, record], part => Assert.Equal((mayWrite, mayWrite), (part.GetProperty("mayCreate").GetBoolean(), part.GetProperty("mayUpdate").GetBoolean())));
        var rows = Assert.Single(record.GetProperty("rows").EnumerateArray());
        Assert.Equal(("lines", true, 500), (rows.GetProperty("name").GetString(), rows.GetProperty("required").GetBoolean(), rows.GetProperty("most").GetInt32()));
        Assert.Equal(["company", "days"], rows.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Whoever_may_not_read_the_records_is_told_of_no_page_of_one()
    {
        using var stranger = await _slipway.SignedInAsync("programme-keeper");

        var site = await stranger.Http.GetFromJsonAsync<JsonElement>("/api/apps/permits/office", Cancel);

        Assert.Equal(0, site.GetProperty("recordPages").GetArrayLength());
    }

    [Theory]
    [InlineData($"{Page}/new", HttpStatusCode.OK)]
    [InlineData($"{Page}/0197a1b2-0000-7000-8000-000000000000", HttpStatusCode.OK)]
    [InlineData($"{Page}/0197a1b2-0000-7000-8000-000000000000/change", HttpStatusCode.OK)]
    [InlineData(Page, HttpStatusCode.NotFound)]
    [InlineData($"{Page}/first", HttpStatusCode.NotFound)]
    [InlineData($"{Page}/0197a1b2-0000-7000-8000-000000000000/other", HttpStatusCode.NotFound)]
    [InlineData("/apps/permits/office/companies/new", HttpStatusCode.NotFound)]
    [InlineData("/apps/permits/shop/permit/new", HttpStatusCode.NotFound)]
    public async Task Only_the_page_of_a_record_has_addresses_for_one(string address, HttpStatusCode expected)
    {
        using var answer = await _officer.Http.GetAsync(address, Cancel);

        Assert.Equal(expected, answer.StatusCode);
    }

    private async Task<(HttpStatusCode Status, JsonElement Answer)> SendAsync(HttpMethod method, string address, string body)
    {
        using var request = new HttpRequestMessage(method, address) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        using var answer = await _officer.Http.SendAsync(request, Cancel);
        return (answer.StatusCode, await answer.Content.ReadFromJsonAsync<JsonElement>(Cancel));
    }
}
