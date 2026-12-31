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
                    // It goes nowhere by itself, or a sign-in that fails would go round in circles.
                    return Screen.SayAsync(context.HttpContext, StatusCodes.Status400BadRequest, words => (words.SignInFailed, words.Again));
                };
            });

    /// <summary>Leads the browser to the sign-in, and from there back to an address of Slipway.</summary>
    public static Task EnterAsync(HttpContext context, string back) =>
        GoAsync(context, () => context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = back }));

    /// <summary>
    /// Ends the session here, so that a copy of the cookie is worth nothing either, and then where people sign in, or the
    /// next click would sign the same person in again.
    /// </summary>
    public static async Task LeaveAsync(HttpContext context)
    {
        if (context.User.FindFirst(SessionClaim) is { } session)
        {
            await PeopleOf(context).EndSessionAsync(Guid.Parse(session.Value));
        }

        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await GoAsync(context, () => context.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" }));
    }

    /// <summary>Who sent a request, with the roles that they have now.</summary>
    public static Person PersonOf(ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Name)!,
        [.. principal.FindAll(ClaimTypes.Role).Select(role => role.Value)]);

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
        var person = await PeopleOf(context.HttpContext).FindAsync(Guid.Parse(session.Value));
        if (person is null)
        {
            // They have signed out, or the database was made anew. Whoever it is can sign in again.
            context.RejectPrincipal();
            return;
        }

        // Only this request sees who it is and the roles. They never get into the cookie.
        context.ReplacePrincipal(Principal([
            session,
            new Claim(ClaimTypes.NameIdentifier, person.Id.ToString()),
            new Claim(ClaimTypes.Name, person.Name),
            .. person.Roles.Select(role => new Claim(ClaimTypes.Role, role))]));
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
            await Screen.SayAsync(context, StatusCodes.Status503ServiceUnavailable, words => (words.SignInUnreachable, words.Again));
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The sign-in cannot be reached.")]
    private static partial void CannotBeReached(ILogger logger, Exception problem);
}
