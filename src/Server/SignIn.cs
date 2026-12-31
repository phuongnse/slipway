using System.Net.Mime;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// Signs people in with OpenID Connect. That says only who somebody is. The encrypted cookie of the browser holds the
/// id of a session, and the token that signing out needs. Whose session it is and what they may do is asked again for
/// each request, so a session that is ended and a role that is taken away are gone at once.
/// </summary>
internal static partial class SignIn
{
    private const string SessionClaim = "session";

    private static readonly TimeSpan _length = TimeSpan.FromHours(12);

    public static void AddSignIn(this IServiceCollection services, SignInSettings settings) =>
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "slipway";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.ExpireTimeSpan = _length;
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = KnowAgainAsync;
                // Only the page leads people to the sign-in. Whoever asks for something else gets a plain answer.
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            })
            .AddOpenIdConnect(options =>
            {
                options.Authority = settings.Address.ToString();
                // The settings allow an address without encryption only on this machine.
                options.RequireHttpsMetadata = settings.Address.Scheme == Uri.UriSchemeHttps;
                options.ClientId = settings.Client;
                options.ClientSecret = settings.Secret;
                options.ResponseType = OpenIdConnectResponseType.Code;
                // The browser comes back with a link, so no cookie has to travel with a form of another site.
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.CorrelationCookie.SameSite = options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.MapInboundClaims = false;
                options.Events.OnTokenValidated = MeetAsync;
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    return SayAsync(context.HttpContext, StatusCodes.Status400BadRequest, "Signing in did not work.");
                };
            });

    /// <summary>Leads the browser to the sign-in, and from there back to the page.</summary>
    public static Task EnterAsync(HttpContext context) =>
        GoAsync(context, () => context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" }));

    /// <summary>
    /// Ends the session here, so that a copy of the cookie is worth nothing either, and then where people sign in, or the
    /// next click would sign the same person in again.
    /// </summary>
    public static async Task LeaveAsync(HttpContext context)
    {
        if (context.User.FindFirst(SessionClaim) is { } session)
        {
            await PeopleOf(context).EndSessionAsync(Guid.Parse(session.Value), context.RequestAborted);
        }

        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await GoAsync(context, () => context.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" }));
    }

    public static IReadOnlyList<string> RolesOf(ClaimsPrincipal person) => [.. person.FindAll(ClaimTypes.Role).Select(role => role.Value)];

    private static async Task MeetAsync(TokenValidatedContext context)
    {
        var token = context.SecurityToken;
        var name = context.Principal!.FindFirstValue("preferred_username") ?? context.Principal!.FindFirstValue("name") ?? token.Subject;
        var people = PeopleOf(context.HttpContext);
        var person = await people.MeetAsync(token.Issuer, token.Subject, name, context.HttpContext.RequestAborted);
        var session = await people.StartSessionAsync(person, _length, context.HttpContext.RequestAborted);
        context.Principal = Principal(new Claim(SessionClaim, session.ToString()));
        // Signing out there goes without another question only for whoever shows this.
        context.Properties!.StoreTokens([new AuthenticationToken { Name = OpenIdConnectParameterNames.IdToken, Value = context.TokenEndpointResponse!.IdToken }]);
    }

    private static async Task KnowAgainAsync(CookieValidatePrincipalContext context)
    {
        var session = context.Principal!.FindFirst(SessionClaim)!;
        var person = await PeopleOf(context.HttpContext).FindAsync(Guid.Parse(session.Value), context.HttpContext.RequestAborted);
        if (person is null)
        {
            // They have signed out, or the database was made anew. Whoever it is can sign in again.
            context.RejectPrincipal();
            return;
        }

        // Only this request sees the roles. They never get into the cookie.
        context.ReplacePrincipal(Principal([session, .. person.Roles.Select(role => new Claim(ClaimTypes.Role, role))]));
    }

    private static People PeopleOf(HttpContext context) => context.RequestServices.GetRequiredService<People>();

    private static ClaimsPrincipal Principal(params IEnumerable<Claim> claims) => new(new ClaimsIdentity(claims, "slipway"));

    private static async Task GoAsync(HttpContext context, Func<Task> go)
    {
        try
        {
            await go();
        }
        catch (InvalidOperationException problem) when (problem.InnerException is not null)
        {
            // Its description could not be read, so there is no address to go to.
            CannotBeReached(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignIn)), problem);
            await SayAsync(context, StatusCodes.Status503ServiceUnavailable, "The sign-in cannot be reached.");
        }
    }

    /// <summary>A page that goes nowhere by itself, so that a sign-in that fails does not go round in circles.</summary>
    private static Task SayAsync(HttpContext context, int status, string what)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = $"{MediaTypeNames.Text.Html}; charset=utf-8";
        return context.Response.WriteAsync($"""<!doctype html><html lang="en"><title>Slipway</title><h1>{what}</h1><p><a href="/">Try again</a></p></html>""", context.RequestAborted);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The sign-in cannot be reached.")]
    private static partial void CannotBeReached(ILogger logger, Exception problem);
}
