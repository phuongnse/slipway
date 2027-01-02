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
/// record they belong. An application can have several sign-ins, and Studio has one of its own. Each has its own cookie,
/// so that somebody can be signed in through two of them and neither takes them for the other. The encrypted cookie holds
/// the id of a session, the token that signing out needs and what was asked of the account. Whose session it is and what
/// they may do is asked again for each request, so a session that is ended and a role that is taken away are gone at
/// once. A session from before something else was asked of accounts counts no more.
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

    /// <summary>The sign-ins of an application. Whoever asks as somebody names the sign-in. Nobody is known without that.</summary>
    public static void AddSignIns(this IServiceCollection services, Application application, IReadOnlyDictionary<string, SignInSettings> signIns)
    {
        // Also when there are none.
        services.AddAuthentication();
        foreach (var (name, settings) in signIns)
        {
            var belongsTo = application.SignIns[name].BelongsTo;
            services.AddSignIn(new SignInWay(name, settings)
            {
                Application = application.Name,
                Cookie = CookieOf(application, name),
                // Each has an address of its own for the way back, by which the answer finds the sign-in that asked.
                Back = $"/signin-{name}",
                SignedOutBack = $"/signout-callback-{name}",
                BelongsTo = belongsTo,
                Label = request => application.SignIns[name].Label[BrowserLanguage.Of(request, application)],
                BelongsToLabel = request => application.Entities[belongsTo!.Entity].Label[BrowserLanguage.Of(request, application)],
                FindAsync = async (context, session) =>
                    await context.RequestServices.GetRequiredService<People>().FindAsync(session, name, context.RequestAborted) is { } person ? ClaimsOf(person) : null,
            });
        }
    }

    /// <summary>One sign-in. Its cookie is known by its name.</summary>
    public static void AddSignIn(this IServiceCollection services, SignInWay way)
    {
        var settings = way.Settings;
        services.AddSingleton(way);
        services.AddOptions<CookieAuthenticationOptions>(way.Name).Configure<IDataProtectionProvider>((options, keys) => options.TicketDataFormat = TicketsOf(keys, way.Name));
        var ways = services.AddAuthentication();
        ways.AddCookie(way.Name, options =>
        {
            options.Cookie.Name = way.Cookie;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = _length;
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = context => KnowAgainAsync(context, way);
            // Only the page leads people to the sign-in. Whoever asks for something else gets a plain answer.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
        });
        ways.AddOpenIdConnect(ProviderOf(way.Name), options =>
        {
            options.Authority = settings.Address.ToString();
            // The settings allow an address without encryption only on this machine.
            options.RequireHttpsMetadata = settings.Address.Scheme == Uri.UriSchemeHttps;
            options.ClientId = settings.Client;
            options.ClientSecret = settings.Secret;
            options.SignInScheme = way.Name;
            options.CallbackPath = way.Back;
            options.SignedOutCallbackPath = way.SignedOutBack;
            options.RemoteSignOutPath = PathString.Empty;
            options.ResponseType = OpenIdConnectResponseType.Code;
            // The browser comes back with a link, so no cookie has to travel with a form of another site.
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.CorrelationCookie.SameSite = options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.MapInboundClaims = false;
            options.Events.OnTokenValidated = context => MeetAsync(context, way);
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                // It goes nowhere by itself, or a sign-in that fails would go round in circles.
                return Screen.SayAsync(context.HttpContext, StatusCodes.Status400BadRequest, words => (words.SignInFailed(way.Label(context.Request)), words.Again));
            };
        });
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

        return GoAsync(context, WayOf(context, signIn)!, () => context.ChallengeAsync(ProviderOf(signIn), properties));
    }

    /// <returns>Who has come through this sign-in, and where signing out leads from there, or null when nobody has.</returns>
    public static async Task<(ClaimsPrincipal Person, IReadOnlyList<string> LeadsTo)?> KnowAsync(HttpContext context, string signIn) =>
        await context.AuthenticateAsync(signIn) is { Succeeded: true } known
            ? (known.Principal, known.Properties.Items.TryGetValue(Leads, out var leads) ? leads!.Split(' ') : [])
            : null;

    /// <summary>
    /// Signs somebody out of an application. It ends the session here, so that a copy of the cookie is worth nothing
    /// either, and then where people sign in, or the next click would sign the same person in again. Not everybody who
    /// vouches for people lets them sign out from elsewhere. Google does not, and then Slipway says that only the session
    /// here has ended.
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
            if (await EndAsync(context, CookieOf(application, signIn), signIn) is { } one)
            {
                ended.Add(one);
            }
        }

        var left = named ?? (ended is [var only] ? only.SignIn : null);
        if (left is null || WayOf(context, left) is not { } way)
        {
            // There is nowhere to go on to from here.
            await Screen.SayAsync(context, StatusCodes.Status200OK, words => (words.SignedOut, words.ToFirstPage));
            return;
        }

        await GoOutAsync(context, way, ended.Find(one => one.SignIn == left).IdToken);
    }

    /// <summary>The same where there is only one sign-in, which is always there.</summary>
    public static async Task LeaveAsync(HttpContext context, SignInWay way) =>
        await GoOutAsync(context, way, (await EndAsync(context, way.Cookie, way.Name))?.IdToken);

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

    private static List<Claim> ClaimsOf(Person person) =>
    [
        new(ClaimTypes.NameIdentifier, person.Id.ToString()),
        new(ClaimTypes.Name, person.Name),
        .. person.Roles.Select(role => new Claim(ClaimTypes.Role, role)),
        .. person.Belongs is { } belongs ? (Claim[])[new(BelongsToClaim, belongs.Entity), new(CodeClaim, belongs.Code)] : [],
        .. person.Belongs?.Record is { } record ? (Claim[])[new(RecordClaim, record.ToString())] : [],
    ];

    private static async Task MeetAsync(TokenValidatedContext context, SignInWay way)
    {
        var settings = way.Settings;
        var token = context.SecurityToken;
        var provider = await ProviderAsync(context.HttpContext, way.Name);
        var idToken = context.TokenEndpointResponse!.IdToken;
        if (!settings.Requires.All(required => token.Claims.Any(claim => claim.Type == required.Key && claim.Value == required.Value)))
        {
            // Before anything is kept of somebody who has no business here.
            context.HandleResponse();
            await RefuseAsync(context, provider, idToken, words => words.NotThisAccount(way.Label(context.Request)));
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
                NotOneCode(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignIn)), way.Name, codes.Count, claim);
                await RefuseAsync(context, provider, idToken, words => words.BelongsToNotOne(way.BelongsToLabel!(context.Request)));
                return;
            }

            code = one;
        }

        var name = context.Principal!.FindFirstValue("preferred_username") ?? context.Principal!.FindFirstValue("name") ?? token.Subject;
        var accounts = context.HttpContext.RequestServices.GetRequiredService<Accounts>();
        var person = await accounts.MeetAsync(token.Issuer, token.Subject, name, context.HttpContext.RequestAborted);
        var session = await accounts.StartSessionAsync(person, way.Application, way.Name, code, _length, context.HttpContext.RequestAborted);
        context.Principal = Principal(new Claim(SessionClaim, session.ToString()));
        // Signing out there goes without another question only for whoever shows this.
        context.Properties!.StoreTokens([new AuthenticationToken { Name = OpenIdConnectParameterNames.IdToken, Value = idToken }]);
        // It leads to where people sign out there, and then it may be to where they sign in.
        context.Properties!.Items[Leads] = string.Join(' ', new[] { provider.EndSessionEndpoint, provider.AuthorizationEndpoint }
            .Where(address => !string.IsNullOrEmpty(address)).Select(address => new Uri(address).GetLeftPart(UriPartial.Authority)).Distinct());
        context.Properties!.Items[Required] = AskedOf(way);
    }

    /// <summary>All that is asked of an account. When it changes, only signing in again shows what the account says to it.</summary>
    private static string AskedOf(SignInWay way) => JsonSerializer.Serialize(
        way.Settings.Requires.OrderBy(required => required.Key, StringComparer.Ordinal).Select(required => (string[])[required.Key, required.Value])
            .Concat(way.BelongsTo is not { } to ? [] : (string[][])[[to.Entity, to.Field, way.Settings.Code!]]));

    /// <summary>
    /// Says that an account cannot be used. Whoever vouches for it still knows the browser and could name the same one
    /// again, so the way to another leads through signing out there. Where that cannot be done from here, it leads back
    /// to where the person was going, and asks there to let them choose the account.
    /// </summary>
    private static Task RefuseAsync(TokenValidatedContext context, OpenIdConnectConfiguration provider, string idToken, Func<Words, string> why)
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
        State = options.StateDataFormat.Protect(new AuthenticationProperties { RedirectUri = Screen.BeginningOf(context) }),
    }.CreateLogoutRequestUrl();

    /// <summary>Ends the session of one sign-in and takes its cookie from the browser, whether or not the release has that sign-in.</summary>
    /// <returns>The sign-in with the token that signing out there needs, or null when the browser shows no session of it.</returns>
    private static async Task<(string SignIn, string? IdToken)?> EndAsync(HttpContext context, string cookie, string signIn)
    {
        var cookies = WayOf(context, signIn) is not null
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

        await context.RequestServices.GetRequiredService<Accounts>().EndSessionAsync(Guid.Parse(session.Value));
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

    private static async Task KnowAgainAsync(CookieValidatePrincipalContext context, SignInWay way)
    {
        if (!context.Properties.Items.TryGetValue(Required, out var required) || required != AskedOf(way))
        {
            // Only signing in again shows whether the account has what is asked for now.
            context.RejectPrincipal();
            return;
        }

        var session = context.Principal!.FindFirst(SessionClaim)!;
        if (await way.FindAsync(context.HttpContext, Guid.Parse(session.Value)) is not { } person)
        {
            // They have signed out, or the database was made anew. Whoever it is can sign in again.
            context.RejectPrincipal();
            return;
        }

        // Only this request sees who it is and what they may do. That never gets into the cookie.
        context.ReplacePrincipal(Principal([session, .. person]));
    }

    /// <summary>What goes to whoever vouches for people, beside the cookie. No name of a sign-in has such a letter.</summary>
    private static string ProviderOf(string signIn) => $"{signIn}:provider";

    /// <returns>What whoever vouches for people says of themselves. It is asked for once, and again now and then.</returns>
    private static Task<OpenIdConnectConfiguration> ProviderAsync(HttpContext context, string signIn) =>
        context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(ProviderOf(signIn)).ConfigurationManager!.GetConfigurationAsync(CancellationToken.None);

    /// <returns>The sign-in of this name, or null when this part of the server has none.</returns>
    private static SignInWay? WayOf(HttpContext context, string signIn) =>
        // Not by a key, since anybody can ask for any name, and what is asked for by a key is remembered.
        context.RequestServices.GetServices<SignInWay>().FirstOrDefault(way => way.Name == signIn);

    private static ClaimsPrincipal Principal(params IEnumerable<Claim> claims) => new(new ClaimsIdentity(claims, "slipway"));

    /// <summary>Goes on to where people sign out of their account, when there is such a place.</summary>
    private static Task GoOutAsync(HttpContext context, SignInWay way, string? idToken) => GoAsync(context, way, async () =>
    {
        if ((await ProviderAsync(context, way.Name)).EndSessionEndpoint is { Length: > 0 } end)
        {
            var options = context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(ProviderOf(way.Name));
            context.Response.Redirect(SignOutThereAt(context, options, end, idToken));
        }
        else
        {
            await Screen.SayAsync(context, StatusCodes.Status200OK, words => (words.SignedOutHere(way.Label(context.Request)), words.ToFirstPage));
        }
    });

    private static async Task GoAsync(HttpContext context, SignInWay way, Func<Task> go)
    {
        try
        {
            await go();
        }
        catch (InvalidOperationException problem) when (problem.InnerException is not null)
        {
            // Its description could not be read, so there is no address to go to.
            CannotBeReached(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignIn)), way.Name, problem);
            await Screen.SayAsync(context, StatusCodes.Status503ServiceUnavailable, words => (words.SignInUnreachable(way.Label(context.Request)), words.Again));
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The sign-in {SignIn} cannot be reached.")]
    private static partial void CannotBeReached(ILogger logger, string signIn, Exception problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An account that came through the sign-in {SignIn} was refused: its ID token has {Count} values in the claim {Claim}, and has to have one that is not empty.")]
    private static partial void NotOneCode(ILogger logger, string signIn, int count, string claim);
}

/// <summary>One sign-in, and into what it leads: an application, or Studio.</summary>
/// <param name="Name">No other one in the same part of the server has it. That of Studio is none that an application can give.</param>
internal sealed record SignInWay(string Name, SignInSettings Settings)
{
    /// <summary>The name of the application, or <see cref="StudioRights.Studio"/>.</summary>
    public required string Application { get; init; }

    public required string Cookie { get; init; }

    /// <summary>Where the browser comes back to with the answer. It has to be registered where people sign in.</summary>
    public required string Back { get; init; }

    /// <summary>Where it comes back to after signing out there.</summary>
    public required string SignedOutBack { get; init; }

    /// <summary>To what an account has to belong, or null when that is no matter.</summary>
    public BelongsTo? BelongsTo { get; init; }

    public required Func<HttpRequest, string> Label { get; init; }

    public Func<HttpRequest, string>? BelongsToLabel { get; init; }

    /// <summary>Says of a session whose it is and what they may do now, or null when it is nobody's.</summary>
    public required Func<HttpContext, Guid, Task<IReadOnlyList<Claim>?>> FindAsync { get; init; }
}
