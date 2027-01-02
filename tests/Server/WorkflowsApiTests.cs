using System.Net;
using System.Text;
using System.Text.Json;

namespace Slipway.Tests.Server;

/// <summary>The steps of a record, as the browser asks for them.</summary>
public sealed class WorkflowsApiTests : IAsyncLifetime
{
    private const string Records = "/api/apps/permits/office/records/permit";

    private Installation _slipway = null!;
    private Browser _officer = null!;
    private Guid _permit;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Steps.StartAsync();
        _officer = await _slipway.SignedInAsync("officer", "officer");
        _officer.Http.DefaultRequestHeaders.Add("Accept-Language", "en");
        _permit = await Steps.AddAsync(_slipway);
    }

    public async ValueTask DisposeAsync()
    {
        _officer.Dispose();
        await _slipway.DisposeAsync();
    }

    [Fact]
    public async Task A_step_is_run_on_the_version_that_was_seen_and_named_in_the_history()
    {
        var (status, made) = await RunAsync(_officer, "refuse", """{ "version": 1, "values": { "reason": "No" } }""");

        Assert.Equal((HttpStatusCode.OK, 2), (status, made.GetProperty("version").GetInt32()));
        var permit = await GetAsync(_officer, $"{Records}/{_permit}");
        Assert.Equal("refused", permit.GetProperty("values").GetProperty("status").GetString());
        Assert.Equal("""{"decidedBy":"officer"}""", permit.GetProperty("references").GetRawText());
        Assert.Equal("""{"refuse":"Refuse"}""", (await GetAsync(_officer, $"{Records}/{_permit}/history")).GetProperty("workflows").GetRawText());

        Assert.Equal((HttpStatusCode.Conflict, "changed"), await RefusedAsync(_officer, "refuse", """{ "version": 1, "values": { "reason": "No" } }"""));
        Assert.Equal((HttpStatusCode.Conflict, "notNow"), await RefusedAsync(_officer, "refuse", """{ "version": 2, "values": { "reason": "No" } }"""));
        Assert.Equal((HttpStatusCode.Forbidden, "notAllowed"), await RefusedAsync(_officer, "issue", """{ "version": 2, "values": { } }"""));
    }

    [Fact]
    public async Task What_is_sent_without_a_version_is_not_understood()
    {
        var (status, _) = await RunAsync(_officer, "refuse", """{ "values": { "reason": "No" } }""");

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Somebody_is_offered_just_the_steps_that_they_may_run_and_a_record_says_which_of_them_now()
    {
        using var keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");

        Assert.Equal(["Refuse: reason required", "Propose: "], await OfferedAsync(_officer));
        Assert.Empty(await OfferedAsync(keeper));
        Assert.Equal((true, """["propose","refuse"]"""), await NowAsync(_officer));
        Assert.Equal((false, "[]"), await NowAsync(keeper));
        Assert.Equal((HttpStatusCode.Forbidden, "notAllowed"), await RefusedAsync(keeper, "propose", """{ "version": 1, "values": { } }"""));

        await RunAsync(_officer, "propose", """{ "version": 1, "values": { } }""");
        Assert.Equal((false, """["refuse"]"""), await NowAsync(_officer));

        async Task<IEnumerable<string>> OfferedAsync(Browser person)
        {
            var site = await GetAsync(person, "/api/apps/permits/office");
            return site.GetProperty("recordPages")[0].GetProperty("content")[0].GetProperty("workflows").EnumerateArray().Select(workflow =>
                $"{workflow.GetProperty("label").GetString()}: {string.Join(", ", workflow.GetProperty("asks").EnumerateArray().Select(field =>
                    $"{field.GetProperty("name").GetString()}{(field.GetProperty("required").GetBoolean() ? " required" : "")}"))}").ToList();
        }

        async Task<(bool MayUpdate, string Workflows)> NowAsync(Browser person)
        {
            var permit = await GetAsync(person, $"{Records}/{_permit}");
            return (permit.GetProperty("mayUpdate").GetBoolean(), permit.GetProperty("workflows").GetRawText());
        }
    }

    private static async Task<JsonElement> GetAsync(Browser person, string address) => JsonDocument.Parse(await person.Http.GetStringAsync(address, Cancel)).RootElement;

    private async Task<(HttpStatusCode Status, string? Refusal)> RefusedAsync(Browser person, string workflow, string body)
    {
        var (status, answer) = await RunAsync(person, workflow, body);
        return (status, answer.GetProperty("refusal").GetString());
    }

    private async Task<(HttpStatusCode Status, JsonElement Answer)> RunAsync(Browser person, string workflow, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var answer = await person.Http.PostAsync($"{Records}/{_permit}/workflows/{workflow}", content, Cancel);
        var said = await answer.Content.ReadAsStringAsync(Cancel);
        return (answer.StatusCode, said.StartsWith('{') ? JsonDocument.Parse(said).RootElement : default);
    }
}
