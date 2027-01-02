using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;

namespace Slipway.Tests.Server;

/// <summary>A server takes up what is released while people use it.</summary>
public sealed class RunningReleasesTests : IAsyncLifetime
{
    private const string Site = "/api/apps/permits/office";
    private const string Companies = $"{Site}/records/company";

    private static readonly (string, string)[] _guests =
    [
        ("sign-ins/guests.json", """{ "label": { "vi": "Khách", "en": "Guests" } }"""),
        ("sites/guests.json", """{ "label": { "vi": "Khách", "en": "Guests" }, "signIn": "guests", "pages": ["companies"] }"""),
    ];

    private Installation _slipway = null!;
    private Browser _keeper = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _slipway = await Installation.StartAsync();
        _keeper = await _slipway.SignedInAsync("programme-keeper", "programme-keeper");
        _keeper.Http.DefaultRequestHeaders.Add("Accept-Language", "en");
    }

    public async ValueTask DisposeAsync()
    {
        _keeper.Dispose();
        await _slipway.DisposeAsync();
    }

    [Fact]
    public async Task Whoever_is_signed_in_stays_so_and_gets_the_new_release_at_once()
    {
        Assert.Equal((1, "Office"), await SeenAsync(_keeper.Http));

        await _slipway.ChangeAsync(Called("Second"));

        Assert.Equal((2, "Second"), await SeenAsync(_keeper.Http));
        using var page = await _keeper.Http.GetAsync("/apps/permits/office/companies", Cancel);
        Assert.Equal((HttpStatusCode.OK, _slipway.Address.Authority), (page.StatusCode, page.RequestMessage!.RequestUri!.Authority));
    }

    [Fact]
    public async Task A_page_from_the_release_before_is_told_to_load_again_and_nothing_is_done()
    {
        await _slipway.ChangeAsync(Called("Second"));

        foreach (var request in (HttpRequestMessage[])[new(HttpMethod.Get, Companies), Adding("A1")])
        {
            request.Headers.Add("Slipway-Release", "1");
            await IsOutOfDateAsync(await _keeper.Http.SendAsync(request, Cancel));
        }

        Assert.Equal(["0"], await CountAsync());

        // With the number of the new one it is done, and for whoever shows no site also without any.
        using var adding = Adding("A1");
        adding.Headers.Add("Slipway-Release", "2");
        Assert.Equal(HttpStatusCode.Created, (await _keeper.Http.SendAsync(adding, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _keeper.Http.SendAsync(Adding("B2"), Cancel)).StatusCode);
    }

    [Fact]
    public async Task What_is_entered_while_a_release_is_being_made_is_not_kept_by_the_rules_of_the_one_before()
    {
        await using var source = Npgsql.NpgsqlDataSource.Create(_slipway.Database);
        await using var releasing = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await releasing.BeginTransactionAsync(Cancel);
        await RunAsync("SELECT pg_advisory_xact_lock(1397508433, hashtext('permits'))");

        var adding = _keeper.Http.SendAsync(Adding("A1"), Cancel);
        while ((await _slipway.ReadSqlAsync("SELECT count(*)::text FROM pg_locks WHERE NOT granted")) is ["0"])
        {
            await Task.Delay(10, Cancel);
        }

        await RunAsync("INSERT INTO slipway.release (application, number, files) SELECT application, 2, files FROM slipway.release");
        await transaction.CommitAsync(Cancel);

        await IsOutOfDateAsync(await adding);
        Assert.Equal(["0"], await CountAsync());

        async Task RunAsync(string sql)
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, releasing);
            await command.ExecuteNonQueryAsync(Cancel);
        }
    }

    [Fact]
    public async Task Every_answer_is_of_one_release_while_others_come_and_no_answer_is_lost()
    {
        using var done = new CancellationTokenSource();
        var asking = Enumerable.Range(0, 4).Select(async _ =>
        {
            var seen = new List<(int Release, string Label)>();
            while (!done.IsCancellationRequested)
            {
                seen.Add(await SeenAsync(_keeper.Http));
            }

            return seen;
        }).ToList();

        for (var number = 2; number <= 8; number++)
        {
            await _slipway.ChangeAsync(Called($"{number}"));
            // Whatever is asked from here on is of this release or a later one, which there is not yet.
            Assert.Equal((number, $"{number}"), await SeenAsync(_keeper.Http));
        }

        await done.CancelAsync();
        foreach (var seen in await Task.WhenAll(asking))
        {
            Assert.All(seen, one => Assert.Equal(one.Release == 1 ? "Office" : $"{one.Release}", one.Label));
            Assert.Equal(seen.Select(one => one.Release).Order(), seen.Select(one => one.Release));
        }
    }

    [Fact]
    public async Task All_servers_give_the_same_from_the_moment_of_the_release()
    {
        await using var other = await _slipway.AnotherServerAsync();
        using var there = Copy(other);
        Assert.Equal((1, "Office"), await SeenAsync(there));

        await _slipway.ChangeAsync(Called("Second"));

        Assert.Equal((2, "Second"), await SeenAsync(there));
        Assert.Equal((2, "Second"), await SeenAsync(_keeper.Http));
    }

    [Fact]
    public async Task Somebody_who_is_signing_in_while_a_release_comes_gets_in()
    {
        using var browser = new Browser(_slipway.Address);

        using var page = await browser.SignInAsync("officer", meanwhile: () => _slipway.ChangeAsync(Called("Second")));

        Assert.Equal((HttpStatusCode.OK, _slipway.Address.Authority), (page.StatusCode, page.RequestMessage!.RequestUri!.Authority));
        Assert.Equal((2, "Second"), await SeenAsync(browser.Http));
    }

    [Fact]
    public async Task Whoever_signs_out_of_a_page_from_the_release_before_is_signed_out()
    {
        using var copy = Copy(null);
        await _slipway.ChangeAsync(Called("Second"));

        using var left = await _keeper.Http.PostAsync("/apps/permits/office/sign-out", null, Cancel);

        using var asked = await copy.GetAsync(Site, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
    }

    [Fact]
    public async Task Whoever_signs_out_while_the_release_cannot_be_used_here_is_signed_out()
    {
        using var copy = Copy(null);
        // This server was started without the settings of another sign-in.
        await _slipway.ChangeAsync(_guests);

        using var left = await _keeper.Http.PostAsync("/apps/permits/office/sign-out", null, Cancel);

        Assert.Empty(_keeper.Cookies.GetCookies(_slipway.Address));
        await _slipway.ChangeAsync();
        // Also where they sign in, or the next one at this browser would get in without a password.
        using var again = await _keeper.Http.GetAsync("/apps/permits/office/companies", Cancel);
        Assert.Contains("type=\"password\"", await again.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
        using var asked = await copy.GetAsync(Site, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
    }

    [Theory]
    // A page says which sign-in it knows the person by. Where nothing says it, every session of the browser ends.
    [InlineData(true, "?sign-in=officers")]
    [InlineData(false, "?sign-in=officers")]
    [InlineData(true, "")]
    public async Task Whoever_signs_out_of_a_page_whose_site_is_gone_or_has_another_sign_in_is_signed_out(bool isGone, string said)
    {
        await _slipway.RestartAsync(Installation.SignIn("guests", await Keycloak.GuestsAsync()));
        using var browser = Copy(null);
        var folder = WithoutTheOfficeAsItWas(isGone);
        Assert.Equal(0, (await _slipway.CommandWithSettingsAsync(["release", folder, .. Installation.SignIn("guests", await Keycloak.GuestsAsync())])).Code);
        Directory.Delete(folder, recursive: true);
        using (var before = await browser.GetAsync("/api/apps/permits/branch", Cancel))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        // The browser keeps sending the cookie, as a copy of it would.
        using var left = await browser.PostAsync($"/apps/permits/office/sign-out{said}", null, Cancel);

        using var asked = await browser.GetAsync("/api/apps/permits/branch", Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.NotFound)]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    public async Task A_request_that_a_release_overtakes_is_led_by_the_addresses_and_sign_in_of_the_new_one(bool isGone, HttpStatusCode answered)
    {
        await _slipway.RestartAsync(Installation.SignIn("guests", await Keycloak.GuestsAsync()));
        using var browser = Copy(null);
        Assert.Equal((1, "Office"), await SeenAsync(browser));
        var folder = WithoutTheOfficeAsItWas(isGone);
        var (_, files, problems) = Slipway.Model.ApplicationFolder.Read(folder);
        Directory.Delete(folder, recursive: true);
        Assert.Empty(problems);

        // The request waits for its session, which it asks for after it has found its address.
        await using var source = Npgsql.NpgsqlDataSource.Create(_slipway.Database);
        await using var releasing = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await releasing.BeginTransactionAsync(Cancel);
        await using (var hold = new Npgsql.NpgsqlCommand("LOCK TABLE slipway.session IN ACCESS EXCLUSIVE MODE", releasing))
        {
            await hold.ExecuteNonQueryAsync(Cancel);
        }

        var asking = browser.GetAsync(Site, Cancel);
        while ((await _slipway.ReadSqlAsync("SELECT count(*)::text FROM pg_locks WHERE NOT granted")) is ["0"])
        {
            await Task.Delay(10, Cancel);
        }

        await using (var release = new Npgsql.NpgsqlCommand("INSERT INTO slipway.release (application, number, files) VALUES ('permits', 2, $1::jsonb)", releasing)
        {
            Parameters = { new() { Value = JsonSerializer.Serialize(files) } },
        })
        {
            await release.ExecuteNonQueryAsync(Cancel);
        }

        await transaction.CommitAsync(Cancel);

        using var answer = await asking;
        Assert.Equal(answered, answer.StatusCode);
    }

    [Fact]
    public async Task A_page_of_a_site_that_is_gone_is_told_to_load_again()
    {
        var folder = WithoutTheOfficeAsItWas(isGone: true);
        Assert.Equal(0, (await _slipway.ReleaseAsync(folder)).Code);
        Directory.Delete(folder, recursive: true);

        foreach (var request in (HttpRequestMessage[])[new(HttpMethod.Get, Site), new(HttpMethod.Get, Companies), Adding("A1")])
        {
            request.Headers.Add("Slipway-Release", "1");
            await IsOutOfDateAsync(await _keeper.Http.SendAsync(request, Cancel));
        }
    }

    [Fact]
    public async Task A_release_that_cannot_be_used_here_is_told_to_everybody_until_one_comes_that_can()
    {
        // This server was started without the settings of another sign-in.
        await _slipway.ChangeAsync(_guests);

        for (var time = 0; time < 2; time++)
        {
            using var page = await _keeper.Http.GetAsync("/apps/permits/office/companies", Cancel);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
            Assert.Contains("cannot be used at the moment", await page.Content.ReadAsStringAsync(Cancel), StringComparison.Ordinal);
            using var asked = await _keeper.Http.SendAsync(Adding("A1"), Cancel);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, asked.StatusCode);
        }

        Assert.Equal(["0"], await CountAsync());

        await _slipway.ChangeAsync(Called("Third"));
        Assert.Equal((3, "Third"), await SeenAsync(_keeper.Http));
    }

    [Fact]
    public async Task A_database_that_was_brought_back_from_before_counts_as_it_is()
    {
        await _slipway.ChangeAsync(Called("Second"));
        Assert.Equal((2, "Second"), await SeenAsync(_keeper.Http));

        await _slipway.RunSqlAsync("DELETE FROM slipway.release WHERE number = 2");

        Assert.Equal((1, "Office"), await SeenAsync(_keeper.Http));

        // The next one gets the number that another one has had, and counts all the same, also before anything else was asked.
        await _slipway.ChangeAsync(Called("Second"));
        Assert.Equal((2, "Second"), await SeenAsync(_keeper.Http));
        await _slipway.RunSqlAsync("DELETE FROM slipway.release WHERE number = 2");
        await _slipway.ChangeAsync(Called("Other"));
        Assert.Equal((2, "Other"), await SeenAsync(_keeper.Http));
    }

    [Fact]
    public async Task With_the_settings_of_a_sign_in_that_is_still_to_come_a_server_takes_up_its_release_and_the_way_back()
    {
        await _slipway.RestartAsync(Installation.SignIn("guests", await Keycloak.GuestsAsync()));
        using var browser = Copy(null);
        Assert.Equal((1, "Office"), await SeenAsync(browser));

        await _slipway.ChangeAsync(_guests);
        Assert.Equal((2, "Office"), await SeenAsync(browser));
        using var guest = new Browser(_slipway.Address);
        guest.Http.DefaultRequestHeaders.Add("Accept-Language", "en");
        using (await guest.SignInAsync("officer", "/apps/permits/guests"))
        {
        }

        using var seen = JsonDocument.Parse(await guest.Http.GetStringAsync("/api/apps/permits/guests", Cancel));
        Assert.Equal("Guests", seen.RootElement.GetProperty("label").GetString());

        await _slipway.ChangeAsync();
        Assert.Equal((3, "Office"), await SeenAsync(browser));
    }

    private static (string, string) Called(string label) =>
        ("sites/office.json", $$"""{ "label": { "vi": "{{label}}", "en": "{{label}}" }, "signIn": "officers", "pages": ["companies"] }""");

    /// <returns>A folder in which the office is gone, or knows people by another sign-in. The officers have another site, the branch.</returns>
    private static string WithoutTheOfficeAsItWas(bool isGone)
    {
        var branch = ("sites/branch.json", """{ "label": { "vi": "Chi nhánh", "en": "Branch" }, "signIn": "officers", "pages": ["companies"] }""");
        var folder = Installation.CopyWith(isGone ? [branch] : [.. _guests, branch, ("sites/office.json", _guests[1].Item2)]);
        if (isGone)
        {
            File.Delete(Path.Combine(folder, "sites/office.json"));
        }

        return folder;
    }

    private static HttpRequestMessage Adding(string code) =>
        new(HttpMethod.Post, Companies) { Content = JsonContent.Create(new { values = new { code, name = "First" } }) };

    private static async Task<(int Release, string Label)> SeenAsync(HttpClient browser)
    {
        using var site = JsonDocument.Parse(await browser.GetStringAsync(Site, Cancel));
        return (site.RootElement.GetProperty("release").GetInt32(), site.RootElement.GetProperty("label").GetString()!);
    }

    private static async Task IsOutOfDateAsync(HttpResponseMessage answer)
    {
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Equal("""{"refusal":"newRelease","problems":[]}""", await answer.Content.ReadAsStringAsync(Cancel));
    }

    private Task<IReadOnlyList<string>> CountAsync() => _slipway.ReadSqlAsync("""SELECT count(*)::text FROM "app-permits".company""");

    /// <returns>Another browser with the cookies of the programme keeper, at this server or at the first one.</returns>
    private HttpClient Copy(WebApplication? at)
    {
        var copy = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = at is null ? _slipway.Address : new Uri(at.Urls.Single()) };
        copy.DefaultRequestHeaders.Add("Cookie", _keeper.Cookies.GetCookieHeader(_slipway.Address));
        copy.DefaultRequestHeaders.Add("Accept-Language", "en");
        return copy;
    }
}
