using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Slipway.Tests.Server;

public sealed class RecordsApiTests : IAsyncLifetime
{
    private const string Companies = "/api/apps/permits/office/records/company";

    private Installation _slipway = null!;
    private Browser _keeper = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartAsync();
        _keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");
    }

    public async ValueTask DisposeAsync()
    {
        _keeper.Dispose();
        await _slipway.DisposeAsync();
    }

    [Fact]
    public async Task A_company_is_added_changed_and_listed()
    {
        var (status, made) = await SendAsync(HttpMethod.Post, Companies, """{ "values": { "code": "A1", "name": "First" } }""");
        Assert.Equal(HttpStatusCode.Created, status);
        var id = made.GetProperty("id").GetGuid();

        (status, var changed) = await SendAsync(HttpMethod.Patch, $"{Companies}/{id}", """{ "version": 1, "values": { "name": "Second" } }""");
        Assert.Equal((HttpStatusCode.OK, 2), (status, changed.GetProperty("version").GetInt32()));
        Assert.Equal($$$"""{"id":"{{{id}}}","version":2,"values":{"code":"A1","name":"Second"},"references":{},"mayUpdate":true,"title":"","rows":{},"workflows":[]}""", await _keeper.Http.GetStringAsync($"{Companies}/{id}", Cancel));

        var listed = await _keeper.Http.GetStringAsync(Companies, Cancel);
        Assert.Equal($$$"""{"records":[{"id":"{{{id}}}","version":2,"values":{"code":"A1","name":"Second"},"references":{},"mayUpdate":true}],"total":1,"pageSize":50}""", listed);
        Assert.Equal("""{"records":[],"total":1,"pageSize":50}""", await _keeper.Http.GetStringAsync($"{Companies}?page=1", Cancel));
    }

    [Fact]
    public async Task What_somebody_changes_is_remembered_under_their_name()
    {
        await SendAsync(HttpMethod.Post, Companies, """{ "values": { "code": "A1", "name": "First" } }""");

        Assert.Equal(
            ["programme-keeper 1 permits company"],
            await _slipway.ReadSqlAsync("SELECT concat_ws(' ', name, version, application, entity) FROM slipway.history JOIN slipway.person ON person = id"));
    }

    [Theory]
    [InlineData("", "A1 B2")]
    [InlineData("?descending=true", "B2 A1")]
    [InlineData("?sort=name", "B2 A1")]
    [InlineData("?sort=name&descending=true", "A1 B2")]
    public async Task Companies_are_listed_in_the_order_that_is_asked_for(string order, string expected)
    {
        await SendAsync(HttpMethod.Post, Companies, """{ "values": { "code": "B2", "name": "First" } }""");
        await SendAsync(HttpMethod.Post, Companies, """{ "values": { "code": "A1", "name": "Second" } }""");

        var listed = await _keeper.Http.GetFromJsonAsync<JsonElement>($"{Companies}{order}", Cancel);

        Assert.Equal(expected, string.Join(' ', listed.GetProperty("records").EnumerateArray().Select(record => record.GetProperty("values").GetProperty("code"))));
    }

    [Fact]
    public async Task An_officer_sees_companies_and_changes_none()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        using var listed = await officer.Http.GetAsync(Companies, Cancel);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using var added = await officer.Http.PostAsJsonAsync(Companies, new { values = new { code = "A1", name = "First" } }, Cancel);
        Assert.Equal(HttpStatusCode.Forbidden, added.StatusCode);
        Assert.Equal("""{"refusal":"notAllowed","problems":[]}""", await added.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task What_is_refused_says_why()
    {
        var (_, made) = await SendAsync(HttpMethod.Post, Companies, """{ "values": { "code": "A1", "name": "First" } }""");
        var address = $"{Companies}/{made.GetProperty("id").GetGuid()}";
        await SendAsync(HttpMethod.Patch, address, """{ "version": 1, "values": { "name": "Second" } }""");

        var (status, wrong) = await SendAsync(HttpMethod.Post, Companies, """{ "values": { "code": "A1", "colour": "red" } }""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(
            ["code taken", "colour unknown", "name missing"],
            wrong.GetProperty("problems").EnumerateArray().Select(problem => $"{problem.GetProperty("field")} {problem.GetProperty("code")}").Order(StringComparer.Ordinal));

        (status, var late) = await SendAsync(HttpMethod.Patch, address, """{ "version": 1, "values": { "name": "Third" } }""");
        Assert.Equal((HttpStatusCode.Conflict, "changed"), (status, late.GetProperty("refusal").GetString()));
        (status, var gone) = await SendAsync(HttpMethod.Patch, $"{Companies}/{Guid.NewGuid()}", """{ "version": 1, "values": { "name": "Third" } }""");
        Assert.Equal((HttpStatusCode.NotFound, "notFound"), (status, gone.GetProperty("refusal").GetString()));
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("""{ "values": null }""")]
    [InlineData("""{ "values": { "code": 1 } }""")]
    [InlineData("no JSON")]
    public async Task What_cannot_be_read_is_refused(string body)
    {
        using var sent = new StringContent(body, Encoding.UTF8, "application/json");
        using var answer = await _keeper.Http.PostAsync(Companies, sent, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
    }

    [Fact]
    public async Task A_form_of_another_site_adds_nothing()
    {
        using var form = new StringContent("""{ "values": { "code": "A1", "name": "First" } }""", Encoding.UTF8, "text/plain");
        using var answer = await _keeper.Http.PostAsync(Companies, form, Cancel);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, answer.StatusCode);
    }

    [Theory]
    [InlineData("/api/apps/other/office/records/company", HttpStatusCode.NotFound)]
    [InlineData("/api/apps/permits/office/records/product", HttpStatusCode.Forbidden)]
    [InlineData("/api/apps/permits/office/records/company?page=-1", HttpStatusCode.BadRequest)]
    [InlineData("/api/apps/permits/office/records/company?sort=colour", HttpStatusCode.UnprocessableEntity)]
    [InlineData("/api/apps/permits/office/records/company/00000000-0000-0000-0000-000000000000", HttpStatusCode.NotFound)]
    [InlineData("/api/apps/permits/shop", HttpStatusCode.NotFound)]
    public async Task An_address_with_a_mistake_gives_nothing(string address, HttpStatusCode expected)
    {
        using var answer = await _keeper.Http.GetAsync(address, Cancel);

        Assert.Equal(expected, answer.StatusCode);
    }

    private async Task<(HttpStatusCode Status, JsonElement Answer)> SendAsync(HttpMethod method, string address, string body)
    {
        using var request = new HttpRequestMessage(method, address) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        using var answer = await _keeper.Http.SendAsync(request, Cancel);
        return (answer.StatusCode, await answer.Content.ReadFromJsonAsync<JsonElement>(Cancel));
    }
}
