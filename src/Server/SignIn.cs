using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// Signs people in with OpenID Connect. That says who somebody is and, where the application asks for it, to which
/// record they belong. An application can have several sign-ins, and each has a cookie of its own, so that somebody can
/// be signed in through two of them and neither site takes them for the other. The encrypted cookie holds the id of a session, the token that signing out needs and what was asked of the
/// account. Whose session it is and what they may do is asked again for each request, so a session that is ended and a
/// role that is taken away are gone at once. A session from before something else was asked of accounts counts no more.
/// </summary>
internal static partial class SignIn
{
    private const string SessionClaim = "session";

    // Only a request has these three, and no cookie: to what somebody belongs by the sign-in.
    private const string BelongsToClaim = "belongs-to";
    private const string CodeClaim = "code";
    private const string RecordClaim = "record";

    // What the session keeps of where the browser is led when somebody signs out.
    private const string Leads = "leads";

    // What the session keeps of what was asked of the account when it began.
    private const string Required = "required";

    // In an address, that whoever opens it wants to choose the account with which they sign in.
    private const string AnotherAccount = "another-account";

    // In the address of signing out, the sign-in of the page from which somebody does that. web/src/Site.tsx says it.
    private const string OfPage = "sign-in";

    private static readonly TimeSpan _length = TimeSpan.FromHours(12);

    /// <summary>Whoever asks as somebody names the sign-in, whose cookie has its name. Nobody is known without that.</summary>
    public static void AddSignIns(this IServiceCollection services, Application application, IReadOnlyDictionary<string, SignInSettings> signIns)
    {
        var ways = services.AddAuthentication();
        foreach (var (name, settings) in signIns)
        {
            var asked = AskedOf(settings, application.SignIns[name].BelongsTo);
            ways.Services.AddOptions<CookieAuthenticationOptions>(name).Configure<IDataProtectionProvider>((options, keys) => options.TicketDataFormat = TicketsOf(keys, name));
            ways.AddCookie(name, options =>
            {
                options.Cookie.Name = CookieOf(application, name);
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.ExpireTimeSpan = _length;
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = context => KnowAgainAsync(context, name, asked);
                // Only the page leads people to the sign-in. Whoever asks for something else gets a plain answer.
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            });
            ways.AddOpenIdConnect(ProviderOf(name), options =>
            {
                options.Authority = settings.Address.ToString();
                // The settings allow an address without encryption only on this machine.
                options.RequireHttpsMetadata = settings.Address.Scheme == Uri.UriSchemeHttps;
                options.ClientId = settings.Client;
                options.ClientSecret = settings.Secret;
                options.SignInScheme = name;
                // Each has an address of its own for the way back, by which the answer finds the sign-in that asked.
                options.CallbackPath = $"/signin-{name}";
                options.SignedOutCallbackPath = $"/signout-callback-{name}";
                options.RemoteSignOutPath = PathString.Empty;
                options.ResponseType = OpenIdConnectResponseType.Code;
                // The browser comes back with a link, so no cookie has to travel with a form of another site.
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.CorrelationCookie.SameSite = options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.MapInboundClaims = false;
                options.Events.OnTokenValidated = context => MeetAsync(context, name, settings, asked);
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    // It goes nowhere by itself, or a sign-in that fails would go round in circles.
                    return Screen.SayAsync(context.HttpContext, StatusCodes.Status400BadRequest, words => (words.SignInFailed(LabelOf(context.HttpContext, name)), words.Again));
                };
            });
        }
    }

    /// <summary>Leads the browser to the sign-in, and from there back to an address of Slipway.</summary>
    public static Task EnterAsync(HttpContext context, string signIn, string back)
    {
        var properties = new OpenIdConnectChallengeProperties { RedirectUri = back };
        if (context.Request.Query.ContainsKey(AnotherAccount))
        {
            // Or whoever vouches for people may name the account that the browser is signed in with, without asking.
            properties.Prompt = "select_account";
        }

        return GoAsync(context, signIn, () => context.ChallengeAsync(ProviderOf(signIn), properties));
    }

    /// <returns>Who has come through this sign-in, and where signing out leads from there, or null when nobody has.</returns>
    public static async Task<(Person Person, IReadOnlyList<string> LeadsTo)?> KnowAsync(HttpContext context, string signIn) =>
        await context.AuthenticateAsync(signIn) is { Succeeded: true } known
            ? (PersonOf(known.Principal), known.Properties.Items.TryGetValue(Leads, out var leads) ? leads!.Split(' ') : [])
            : null;

    /// <summary>
    /// Ends the session here, so that a copy of the cookie is worth nothing either, and then where people sign in, or the
    /// next click would sign the same person in again. Not everybody who vouches for people lets them sign out from
    /// elsewhere. Google does not, and then Slipway says that only the session here has ended.
    /// <para>It asks nothing of a release, since the cookie itself says which session it is. So it works also when the
    /// newest release cannot be used, no longer has the site of the page, or gives that another sign-in.</para>
    /// </summary>
    /// <param name="ofSite">The sign-in that the release which runs gives the site, or null when it cannot say.</param>
    public static async Task LeaveAsync(HttpContext context, string? ofSite)
    {
        var application = context.RequestServices.GetRequiredService<Application>();
        // The page says by which one it knows the person, since the site can have another by now.
        var named = context.Request.Query[OfPage] is [{ Length: > 0 } ofPage] ? ofPage : ofSite;
        // When neither says it, every session that the browser shows ends: rather one too many than that the one stays.
        var ended = new List<(string SignIn, string? IdToken)>();
        foreach (var signIn in named is null ? CarriedBy(context, application) : [named])
        {
            if (await EndAsync(context, application, signIn) is { } one)
            {
                ended.Add(one);
            }
        }

        var left = named ?? (ended is [var only] ? only.SignIn : null);
        if (left is null || !application.SignIns.ContainsKey(left))
        {
            // There is nowhere to go on to from here.
            await Screen.SayAsync(context, StatusCodes.Status200OK, words => (words.SignedOut, words.ToFirstPage));
            return;
        }

        await GoAsync(context, left, async () =>
        {
            if ((await ProviderAsync(context, left)).EndSessionEndpoint is { Length: > 0 } end)
            {
                var options = context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(ProviderOf(left));
                context.Response.Redirect(SignOutThereAt(context, options, end, ended.Find(one => one.SignIn == left).IdToken));
            }
            else
            {
                await Screen.SayAsync(context, StatusCodes.Status200OK, words => (words.SignedOutHere(LabelOf(context, left)), words.ToFirstPage));
            }
        });
    }

    /// <summary>Who sent a request, with the roles that they have now.</summary>
    public static Person PersonOf(ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Name)!,
        [.. principal.FindAll(ClaimTypes.Role).Select(role => role.Value)])
    {
        Belongs = principal.FindFirstValue(BelongsToClaim) is { } entity
            ? new Belonging(entity, principal.FindFirstValue(CodeClaim)!, principal.FindFirstValue(RecordClaim) is { } record ? Guid.Parse(record) : null)
            : null,
    };

    private static async Task MeetAsync(TokenValidatedContext context, string signIn, SignInSettings settings, string asked)
    {
        var token = context.SecurityToken;
        var provider = await ProviderAsync(context.HttpContext, signIn);
        var idToken = context.TokenEndpointResponse!.IdToken;
        if (!settings.Requires.All(required => token.Claims.Any(claim => claim.Type == required.Key && claim.Value == required.Value)))
        {
            // Before anything is kept of somebody who has no business here.
            context.HandleResponse();
            await RefuseAsync(context, signIn, provider, idToken, words => words.NotThisAccount(LabelOf(context.HttpContext, signIn)));
            return;
        }

        string? code = null;
        if (settings.Code is { } claim)
        {
            // What names two stands for neither. Whoever is from several says at the sign-in from which they come now.
            var codes = token.Claims.Where(one => one.Type == claim).Select(one => Entry.Kept(one.Value)).Distinct().ToList();
            if (codes is not [{ Length: > 0 } one])
            {
                context.HandleResponse();
                NotOneCode(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignIn)), signIn, codes.Count, claim);
                await RefuseAsync(context, signIn, provider, idToken, words => words.BelongsToNotOne(BelongsToLabelOf(context.HttpContext, signIn)));
                return;
            }

            code = one;
        }

        var name = context.Principal!.FindFirstValue("preferred_username") ?? context.Principal!.FindFirstValue("name") ?? token.Subject;
        var people = PeopleOf(context.HttpContext);
        var person = await people.MeetAsync(token.Issuer, token.Subject, name, context.HttpContext.RequestAborted);
        var session = await people.StartSessionAsync(person, signIn, code, _length, context.HttpContext.RequestAborted);
        context.Principal = Principal(new Claim(SessionClaim, session.ToString()));
        // Signing out there goes without another question only for whoever shows this.
        context.Properties!.StoreTokens([new AuthenticationToken { Name = OpenIdConnectParameterNames.IdToken, Value = idToken }]);
        // It leads to where people sign out there, and then it may be to where they sign in.
        context.Properties!.Items[Leads] = string.Join(' ', new[] { provider.EndSessionEndpoint, provider.AuthorizationEndpoint }
            .Where(address => !string.IsNullOrEmpty(address)).Select(address => new Uri(address).GetLeftPart(UriPartial.Authority)).Distinct());
        context.Properties!.Items[Required] = asked;
    }

    /// <summary>All that is asked of an account. When it changes, only signing in again shows what the account says to it.</summary>
    private static string AskedOf(SignInSettings settings, BelongsTo? belongsTo) => JsonSerializer.Serialize(
        settings.Requires.OrderBy(required => required.Key, StringComparer.Ordinal).Select(required => (string[])[required.Key, required.Value])
            .Concat(belongsTo is null ? [] : (string[][])[[belongsTo.Entity, belongsTo.Field, settings.Code!]]));

    /// <summary>
    /// Says that an account cannot be used. Whoever vouches for it still knows the browser and could name the same one
    /// again, so the way to another leads through signing out there. Where that cannot be done from here, it leads back
    /// to where the person was going, and asks there to let them choose the account.
    /// </summary>
    private static Task RefuseAsync(TokenValidatedContext context, string signIn, OpenIdConnectConfiguration provider, string idToken, Func<Words, string> why)
    {
        // The way back from signing out is the same as for whoever signs out, so that one address is registered for both.
        var another = provider.EndSessionEndpoint is { Length: > 0 } end
            ? SignOutThereAt(context.HttpContext, context.Options, end, idToken)
            : $"{context.Properties!.RedirectUri}?{AnotherAccount}";
        return Screen.SayAsync(context.HttpContext, StatusCodes.Status403Forbidden, words => (why(words), [(words.AnotherAccount, another)]));
    }

    /// <returns>The address that signs somebody out where they sign in, and leads from there to the beginning of Slipway.</returns>
    private static string SignOutThereAt(HttpContext context, OpenIdConnectOptions options, string end, string? idToken) => new OpenIdConnectMessage
    {
        IssuerAddress = end,
        IdTokenHint = idToken,
        PostLogoutRedirectUri = $"{context.Request.Scheme}://{context.Request.Host}{options.SignedOutCallbackPath}",
        // It says where that way goes on to.
        State = options.StateDataFormat.Protect(new AuthenticationProperties { RedirectUri = "/" }),
    }.CreateLogoutRequestUrl();

    /// <summary>Ends the session of one sign-in and takes its cookie from the browser, whether or not the release has that sign-in.</summary>
    /// <returns>The sign-in with the token that signing out there needs, or null when the browser shows no session of it.</returns>
    private static async Task<(string SignIn, string? IdToken)?> EndAsync(HttpContext context, Application application, string signIn)
    {
        var cookie = CookieOf(application, signIn);
        var cookies = application.SignIns.ContainsKey(signIn)
            ? context.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(signIn).CookieManager
            : new ChunkingCookieManager();
        if (cookies.GetRequestCookie(context, cookie) is not { } kept)
        {
            return null;
        }

        // With the same rules as the one that gave it.
        cookies.DeleteCookie(context, cookie, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps });
        if (TicketsOf(context.RequestServices.GetRequiredService<IDataProtectionProvider>(), signIn).Unprotect(kept) is not { } ticket
            || ticket.Principal.FindFirst(SessionClaim) is not { } session)
        {
            return null;
        }

        await PeopleOf(context).EndSessionAsync(Guid.Parse(session.Value));
        return (signIn, ticket.Properties.GetTokenValue(OpenIdConnectParameterNames.IdToken));
    }

    private static string CookieOf(Application application, string signIn) => $"slipway.{application.Name}.{signIn}";

    /// <returns>What may be a sign-in of which the browser has a cookie, also one that the release does not have.</returns>
    private static IEnumerable<string> CarriedBy(HttpContext context, Application application)
    {
        var begin = CookieOf(application, "");
        return context.Request.Cookies.Keys.Where(cookie => cookie.StartsWith(begin, StringComparison.Ordinal)).Select(cookie => cookie[begin.Length..]);
    }

    /// <summary>How a session stands in its cookie. Any release can read that of any sign-in, whose cookie no other one can be taken for.</summary>
    private static TicketDataFormat TicketsOf(IDataProtectionProvider keys, string signIn) => new(keys.CreateProtector("Slipway.Session", signIn));

    private static async Task KnowAgainAsync(CookieValidatePrincipalContext context, string signIn, string asked)
    {
        if (!context.Properties.Items.TryGetValue(Required, out var required) || required != asked)
        {
            // Only signing in again shows whether the account has what is asked for now.
            context.RejectPrincipal();
            return;
        }

        var session = context.Principal!.FindFirst(SessionClaim)!;
        var person = await PeopleOf(context.HttpContext).FindAsync(Guid.Parse(session.Value), signIn, context.HttpContext.RequestAborted);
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
            .. person.Roles.Select(role => new Claim(ClaimTypes.Role, role)),
            .. person.Belongs is { } belongs ? (Claim[])[new(BelongsToClaim, belongs.Entity), new(CodeClaim, belongs.Code)] : [],
            .. person.Belongs?.Record is { } record ? (Claim[])[new(RecordClaim, record.ToString())] : []]));
    }

    /// <summary>What goes to whoever vouches for people, beside the cookie. No name of a sign-in has such a letter.</summary>
    private static string ProviderOf(string signIn) => $"{signIn}:provider";

    /// <returns>What whoever vouches for people says of themselves. It is asked for once, and again now and then.</returns>
    private static Task<OpenIdConnectConfiguration> ProviderAsync(HttpContext context, string signIn) =>
        context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(ProviderOf(signIn)).ConfigurationManager!.GetConfigurationAsync(CancellationToken.None);

    private static string LabelOf(HttpContext context, string signIn)
    {
        var application = context.RequestServices.GetRequiredService<Application>();
        return application.SignIns[signIn].Label[BrowserLanguage.Of(context.Request, application)];
    }

    private static string BelongsToLabelOf(HttpContext context, string signIn)
    {
        var application = context.RequestServices.GetRequiredService<Application>();
        return application.Entities[application.SignIns[signIn].BelongsTo!.Entity].Label[BrowserLanguage.Of(context.Request, application)];
    }

    private static People PeopleOf(HttpContext context) => context.RequestServices.GetRequiredService<People>();

    private static ClaimsPrincipal Principal(params IEnumerable<Claim> claims) => new(new ClaimsIdentity(claims, "slipway"));

    private static async Task GoAsync(HttpContext context, string signIn, Func<Task> go)
    {
        try
        {
            await go();
        }
        catch (InvalidOperationException problem) when (problem.InnerException is not null)
        {
            // Its description could not be read, so there is no address to go to.
            CannotBeReached(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignIn)), signIn, problem);
            await Screen.SayAsync(context, StatusCodes.Status503ServiceUnavailable, words => (words.SignInUnreachable(LabelOf(context, signIn)), words.Again));
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The sign-in {SignIn} cannot be reached.")]
    private static partial void CannotBeReached(ILogger logger, string signIn, Exception problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An account that came through the sign-in {SignIn} was refused: its ID token has {Count} values in the claim {Claim}, and has to have one that is not empty.")]
    private static partial void NotOneCode(ILogger logger, string signIn, int count, string claim);
}
