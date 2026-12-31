using System.Net;
using System.Text.RegularExpressions;

namespace Slipway.Tests.Server;

/// <summary>A browser that somebody opens Slipway with.</summary>
internal sealed partial class Browser : IDisposable
{
    private readonly BrowserHandler _handler = new();

    public Browser(Uri slipway) => Http = new HttpClient(_handler) { BaseAddress = slipway };

    public HttpClient Http { get; }

    public CookieContainer Cookies => _handler.Cookies;

    /// <summary>Opens an address of Slipway and fills in the page of Keycloak, to which that leads.</summary>
    /// <returns>Where that ended, which is Slipway again.</returns>
    public async Task<HttpResponseMessage> SignInAsync(string account, string address = "/")
    {
        using var asked = await Http.GetAsync(address, TestContext.Current.CancellationToken);
        var form = FormAction().Match(await asked.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(form.Success, $"{asked.RequestMessage!.RequestUri} is no page to sign in on.");
        Assert.NotEqual(Http.BaseAddress!.Authority, asked.RequestMessage!.RequestUri!.Authority);
        using var entered = new FormUrlEncodedContent([new("username", account), new("password", account)]);
        return await Http.PostAsync(WebUtility.HtmlDecode(form.Groups[1].Value), entered, TestContext.Current.CancellationToken);
    }

    public void Dispose() => Http.Dispose();

    [GeneratedRegex("<form[^>]*action=\"([^\"]+)\"")]
    private static partial Regex FormAction();
}
