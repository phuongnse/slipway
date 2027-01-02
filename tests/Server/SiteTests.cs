using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Server;

public sealed partial class SiteTests : IAsyncLifetime
{
    private const string Office = "/api/apps/permits/office";
    private const string Companies = "/apps/permits/office/companies";

    private Installation _slipway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _slipway = await Installation.StartAsync();

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Theory]
    [InlineData("programme-keeper", true)]
    [InlineData("officer", false)]
    public async Task A_site_offers_what_the_roles_of_a_person_allow(string role, bool mayWrite)
    {
        using var person = await _slipway.SignedInAsync("officer", role);

        var site = await person.Http.GetFromJsonAsync<JsonElement>(Office, Cancel);

        var page = Assert.Single(site.GetProperty("pages").EnumerateArray());
        Assert.Equal("companies", page.GetProperty("name").GetString());
        var table = Assert.Single(page.GetProperty("content").EnumerateArray());
        Assert.Equal((mayWrite, mayWrite), (table.GetProperty("mayCreate").GetBoolean(), table.GetProperty("mayUpdate").GetBoolean()));
        Assert.Equal(["code", "name"], table.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("name").GetString()));
        Assert.Equal(["code", "name"], table.GetProperty("sortedBy").EnumerateArray().Select(field => field.GetString()));
        Assert.Equal("Asia/Ho_Chi_Minh", site.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task A_page_without_actions_offers_none_to_somebody_who_may_do_them_elsewhere()
    {
        await using var slipway = await Installation.StartAsync(changes: ("pages/companies.json",
            """{ "label": { "vi": "A", "en": "A" }, "content": [{ "show": "table", "of": "company" }] }"""));
        using var keeper = await slipway.SignedInAsync("programme-keeper", "programme-keeper");

        var site = await keeper.Http.GetFromJsonAsync<JsonElement>(Office, Cancel);

        var table = site.GetProperty("pages")[0].GetProperty("content")[0];
        Assert.Equal((false, false), (table.GetProperty("mayCreate").GetBoolean(), table.GetProperty("mayUpdate").GetBoolean()));
    }

    [Fact]
    public async Task A_field_says_what_can_be_entered_in_the_language_of_the_browser()
    {
        await using var slipway = await Installation.StartAsync(changes: ("entities/company.json",
            """
            { "label": { "vi": "A", "en": "A" }, "fields": [
              { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": -1, "max": 90 },
              { "name": "direction", "label": { "vi": "Chiều", "en": "Direction" }, "type": "choice", "required": true, "choices": [
                { "name": "import", "label": { "vi": "Nhập khẩu", "en": "Import" } }, { "name": "export", "label": { "vi": "Xuất khẩu", "en": "Export" } }] }] }
            """));
        using var keeper = await slipway.SignedInAsync("programme-keeper", "programme-keeper");
        keeper.Http.DefaultRequestHeaders.Add("Accept-Language", "en");

        var site = await keeper.Http.GetFromJsonAsync<JsonElement>(Office, Cancel);

        Assert.Equal(
            [
                """{"name":"days","label":"Days","type":"integer","added":true,"changed":true,"required":false,"maxLength":null,"multiline":false,"min":-1,"max":90,"choices":[],"to":null,"begins":null}""",
                """{"name":"direction","label":"Direction","type":"choice","added":true,"changed":true,"required":true,"maxLength":null,"multiline":false,"min":null,"max":null,"choices":[{"name":"import","label":"Import"},{"name":"export","label":"Export"}],"to":null,"begins":null}""",
            ],
            site.GetProperty("pages")[0].GetProperty("content")[0].GetProperty("fields").EnumerateArray().Select(field => field.GetRawText()));
    }

    [Fact]
    public async Task Somebody_without_a_role_is_told_of_no_page()
    {
        using var person = await _slipway.SignedInAsync("officer");

        var site = await person.Http.GetFromJsonAsync<JsonElement>(Office, Cancel);

        Assert.Equal(0, site.GetProperty("pages").GetArrayLength());
        // The first address leads to the site all the same, which says so.
        using var page = await person.Http.GetAsync("/", Cancel);
        Assert.Equal((HttpStatusCode.OK, "/apps/permits/office"), (page.StatusCode, page.RequestMessage!.RequestUri!.AbsolutePath));
    }

    [Theory]
    [InlineData("en-GB,en;q=0.9,vi;q=0.8", "en", "Office")]
    [InlineData("vi-VN", "vi", "Văn phòng")]
    [InlineData("vi;q=0.5, fr, en;q=0.8", "en", "Office")]
    [InlineData("fr", "vi", "Văn phòng")]
    [InlineData(null, "vi", "Văn phòng")]
    public async Task A_site_speaks_the_language_of_the_browser_or_else_its_own_first(string? wanted, string language, string label)
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");
        officer.Http.DefaultRequestHeaders.Add("Accept-Language", wanted);

        var site = await officer.Http.GetFromJsonAsync<JsonElement>(Office, Cancel);

        Assert.Equal((language, label), (site.GetProperty("language").GetString(), site.GetProperty("label").GetString()));
    }

    [Fact]
    public async Task Signing_in_leads_back_to_the_address_that_was_asked_for()
    {
        using var browser = new Browser(_slipway.Address);

        using var page = await browser.SignInAsync("officer", Companies);

        Assert.Equal(new Uri(_slipway.Address, Companies), page.RequestMessage!.RequestUri);
    }

    [Fact]
    public async Task The_first_address_leads_to_the_first_page_of_a_person()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        using var page = await officer.Http.GetAsync("/", Cancel);

        Assert.Equal(new Uri(_slipway.Address, Companies), page.RequestMessage!.RequestUri);
    }

    [Theory]
    [InlineData("/apps/permits/shop")]
    [InlineData("/apps/permits/office/products")]
    [InlineData("/apps/other/office/companies")]
    public async Task A_page_that_does_not_exist_is_not_found(string address)
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        using var page = await officer.Http.GetAsync(address, Cancel);

        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData(Companies)]
    [InlineData(Office)]
    [InlineData("/nowhere")]
    public async Task Every_answer_forbids_what_is_from_elsewhere_and_frames_of_other_sites(string address)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = _slipway.Address };

        using var answer = await client.GetAsync(address, Cancel);

        var policy = Assert.Single(answer.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'self';", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe", policy, StringComparison.Ordinal);
        Assert.Equal("nosniff", Assert.Single(answer.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task Each_page_has_a_code_of_its_own_for_its_styles()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        var first = await CodeAsync();
        Assert.NotEqual(first, await CodeAsync());

        async Task<string> CodeAsync()
        {
            using var page = await officer.Http.GetAsync(Companies, Cancel);
            var code = StyleCode().Match(Assert.Single(page.Headers.GetValues("Content-Security-Policy"))).Groups[1].Value;
            Assert.Contains($"nonce=\"{code}\"", await page.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
            return code;
        }
    }

    [GeneratedRegex("style-src 'self' 'nonce-([^']+)'")]
    private static partial Regex StyleCode();
}
