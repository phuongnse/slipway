using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server;

public sealed partial class PageTests : IAsyncLifetime
{
    private readonly HttpClient _client = new();
    private WebApplication _app = null!;

    public async ValueTask InitializeAsync()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");
        _app = await SlipwayServer.BuildAsync(["--urls", "http://127.0.0.1:0", "--application", sample, "--database", await Postgres.NewDatabaseAsync()]);
        await _app.StartAsync();
        _client.BaseAddress = new Uri(_app.Urls.Single());
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task The_page_and_all_that_it_loads_come_from_the_server()
    {
        var page = await _client.GetStringAsync("/", TestContext.Current.CancellationToken);

        var loaded = Loaded().Matches(page).Select(match => match.Groups[1].Value).ToList();
        Assert.Contains(loaded, file => file.EndsWith(".js", StringComparison.Ordinal));
        foreach (var file in loaded)
        {
            Assert.Equal(HttpStatusCode.OK, await AskAsync(file));
        }
    }

    [Fact]
    public async Task A_browser_asks_for_the_page_each_time_so_that_it_never_loads_files_that_are_gone()
    {
        using var answer = await _client.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.True(answer.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task An_address_that_does_not_exist_is_not_found() =>
        Assert.Equal(HttpStatusCode.NotFound, await AskAsync("/nothing-here"));

    [Fact]
    public async Task The_records_of_the_application_can_be_kept() =>
        Assert.Equal(0, (await _app.Services.GetRequiredService<Records>().ListAsync(["officer"], "company", cancel: TestContext.Current.CancellationToken)).Total);

    private async Task<HttpStatusCode> AskAsync(string address)
    {
        using var answer = await _client.GetAsync(address, TestContext.Current.CancellationToken);
        return answer.StatusCode;
    }

    [GeneratedRegex("(?:src|href)=\"([^\"]+)\"")]
    private static partial Regex Loaded();
}
