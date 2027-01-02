using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Slipway.Tests.Server;

/// <summary>Lists of what waits, as the browser is told of them and asks for them.</summary>
public sealed class ListsApiTests : IAsyncLifetime
{
    private const string Papers = "/api/apps/permits/office/records/paper";

    private Installation _slipway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartAsync(changes: Issuing.Files);
        await _slipway.RunSqlAsync(
            """
            INSERT INTO "app-permits".company (_id, _version, code, name, days) VALUES (gen_random_uuid(), 1, 'A', 'Acme', 90);
            INSERT INTO "app-permits".paper (_id, _version, code, company, status)
              SELECT gen_random_uuid(), 1, paper.code, company._id, paper.status FROM "app-permits".company, (VALUES ('P1', 'submitted'), ('P2', 'proposed'), ('P3', 'issued')) AS paper (code, status)
            """);
    }

    public ValueTask DisposeAsync() => _slipway.DisposeAsync();

    [Fact]
    public async Task A_list_is_asked_for_by_the_name_that_the_site_gives_it()
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        var site = await officer.Http.GetFromJsonAsync<JsonElement>("/api/apps/permits/office", Cancel);

        var tables = site.GetProperty("pages").EnumerateArray().Select(page => page.GetProperty("content")[0]).ToList();
        Assert.Equal(["to-propose/0", "to-decide/0", null, null], tables.Select(table => table.GetProperty("list").GetString()));
        // One that is added could be in none of the lists that have only some.
        Assert.Equal([false, false, true, false], tables.Select(table => table.GetProperty("mayCreate").GetBoolean()));
        Assert.Equal("P1", await CodesAsync(officer, "?list=to-propose/0"));
        Assert.Equal("P2", await CodesAsync(officer, "?list=to-decide/0&sort=code&descending=true"));
        Assert.Equal("P1 P2 P3", await CodesAsync(officer, ""));
    }

    [Theory]
    [InlineData("paper?list=to-decide/1")]
    [InlineData("paper?list=to-decide")]
    [InlineData("paper?list=")]
    // This one shows all papers, and is asked for without a name.
    [InlineData("paper?list=companies/0")]
    [InlineData("company?list=to-decide/0")]
    public async Task A_list_that_is_not_there_is_not_found(string address)
    {
        using var officer = await _slipway.SignedInAsync("officer", "officer");

        Assert.Equal(HttpStatusCode.NotFound, (await officer.Http.GetAsync($"/api/apps/permits/office/records/{address}", Cancel)).StatusCode);
    }

    [Fact]
    public async Task A_list_gives_nothing_to_somebody_who_may_not_read_its_records()
    {
        using var nobody = await _slipway.SignedInAsync("officer");

        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Http.GetAsync($"{Papers}?list=to-propose/0", Cancel)).StatusCode);
    }

    private static async Task<string> CodesAsync(Browser person, string asked) => string.Join(' ', (await person.Http.GetFromJsonAsync<JsonElement>($"{Papers}{asked}", Cancel))
        .GetProperty("records").EnumerateArray().Select(record => record.GetProperty("values").GetProperty("code").GetString()));
}
