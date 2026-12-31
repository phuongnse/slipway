using System.Net;

namespace Slipway.Tests.Server;

/// <summary>
/// Follows links and keeps cookies as a browser does. A browser trusts its own machine, so it sends a secure cookie
/// there without encryption, which .NET does not.
/// </summary>
internal sealed class BrowserHandler() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
{
    public CookieContainer Cookies { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        while (true)
        {
            var address = request.RequestUri!;
            request.Headers.Remove("Cookie");
            if (Cookies.GetCookieHeader(address) is { Length: > 0 } cookies)
            {
                request.Headers.Add("Cookie", cookies);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var given))
            {
                foreach (var cookie in given)
                {
                    Cookies.SetCookies(address, cookie);
                }

                foreach (Cookie cookie in Cookies.GetAllCookies())
                {
                    cookie.Secure = false;
                }
            }

            if (response.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.SeeOther) || response.Headers.Location is not { } next)
            {
                return response;
            }

            response.Dispose();
            request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, next));
        }
    }
}
