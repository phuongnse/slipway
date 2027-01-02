using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// Where people look after an application. It has to do with no release of it: its sign-in belongs to the installation and
/// its rights to single people. So whoever may release gets in and can go back also while the newest release cannot be used.
/// </summary>
internal sealed class Studio : IAsyncDisposable
{
    private const string Path = "/studio";

    // What the sign-in is called. None of an application can have a name like this.
    private const string SignInName = Path;

    private const string RightClaim = "right";

    private readonly ServiceProvider _services;
    private readonly RequestDelegate _serve;
    private readonly SignInWay _signIn;

    /// <param name="application">The one that this server runs. More than one could stand beside each other in the addresses.</param>
    public Studio(string application, SignInSettings settings, IServiceProvider server)
    {
        var database = server.GetRequiredService<Database>();
        var rights = database.RightsOf(application);
        _signIn = new SignInWay(SignInName, settings)
        {
            Application = StudioRights.Studio,
            Cookie = "slipway-studio",
            // Not below the address of Studio, where the names of applications stand.
            Back = "/studio-signin",
            SignedOutBack = "/studio-signout-callback",
            Label = _ => "Studio",
            FindAsync = async (context, session) => await rights.FindAsync(session, context.RequestAborted) is { } builder ? ClaimsOf(builder) : null,
        };
        _services = Inside.ServicesOf(server, Path, "en", services =>
        {
            services.AddSignIn(_signIn);
            services.AddSingleton(database);
            services.AddSingleton(new StudioOf(application));
            services.AddSingleton(server.GetRequiredService<IConfiguration>());
        });

        var app = new ApplicationBuilder(_services);
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseEndpoints(addresses =>
        {
            var address = PathOf(application);
            foreach (var start in (string[])[Path, address])
            {
                addresses.MapGet(start, context => Screen.WhenSignedInAsync(context, SignInName, _ =>
                {
                    context.Response.Redirect($"{address}/releases");
                    return Task.CompletedTask;
                }));
            }

            addresses.MapGet($"{address}/releases", context => Screen.WhenSignedInAsync(context, SignInName, _ => Screen.ShowAsync(context)));
            addresses.MapPost($"{address}/sign-out", context => SignIn.LeaveAsync(context, _signIn));
            addresses.MapGroup($"/api{address}").RequireAuthorization(policy => policy.AddAuthenticationSchemes(SignInName).RequireAuthenticatedUser()).MapStudio();
            addresses.MapNothingElse();
        });
        _serve = app.Build();
    }

    /// <returns>Where an application is looked after. What its pages ask for is at the same address below /api.</returns>
    public static string PathOf(string application) => $"{Path}/{application}";

    /// <summary>Answers what is for Studio. All else is for the application.</summary>
    public Task ServeAsync(HttpContext context, RequestDelegate next) =>
        ((PathString[])[Path, $"/api{Path}", _signIn.Back, _signIn.SignedOutBack]).Any(own => context.Request.Path.StartsWithSegments(own))
            ? Inside.ServeAsync(_services, _serve, context)
            : next(context);

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private static List<Claim> ClaimsOf(Builder builder) =>
    [
        new(ClaimTypes.NameIdentifier, builder.Id.ToString()),
        new(ClaimTypes.Name, builder.Name),
        .. builder.Rights.Select(right => new Claim(RightClaim, StudioRights.NameOf(right))),
    ];

    /// <summary>Who sent a request, with the rights that they have now.</summary>
    public static Builder BuilderOf(ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Name)!,
        [.. Enum.GetValues<StudioRight>().Where(right => principal.HasClaim(RightClaim, StudioRights.NameOf(right)))]);
}

/// <param name="Application">The name of the application that somebody looks after there.</param>
internal sealed record StudioOf(string Application);

/// <summary>What the browser asks Studio for. Each answer depends on the rights that somebody has at that moment.</summary>
internal static class StudioApi
{
    private static readonly string[] _languages = ["vi", "en"];

    private static readonly Dictionary<StudioRefusal, int> _statuses = new()
    {
        [StudioRefusal.NotAllowed] = StatusCodes.Status403Forbidden,
        [StudioRefusal.NotFound] = StatusCodes.Status404NotFound,
        [StudioRefusal.NewRelease] = StatusCodes.Status409Conflict,
        [StudioRefusal.NotReleased] = StatusCodes.Status409Conflict,
    };

    public static void MapStudio(this RouteGroupBuilder api)
    {
        api.MapGet("", ([FromServices] StudioOf studio, ClaimsPrincipal person, HttpRequest request) =>
        {
            var builder = Studio.BuilderOf(person);
            return TypedResults.Ok(new StudioView(studio.Application, LanguageOf(request), builder.Name, builder.Rights));
        });

        var releases = api.MapGroup("/releases");
        foreach (var status in _statuses.Values.Distinct())
        {
            releases.WithMetadata(new ProducesResponseTypeMetadata(status, typeof(StudioRefused), ["application/json"]));
        }

        releases.MapGet("", async Task<Results<Ok<ShownReleases>, BadRequest, JsonHttpResult<StudioRefused>>> (
            [FromServices] Database database, [FromServices] StudioOf studio, ClaimsPrincipal person, HttpRequest request, CancellationToken cancel, int page = 0) =>
        {
            if (Studio.BuilderOf(person).Rights.Count == 0)
            {
                return Refuse(StudioRefusal.NotAllowed);
            }

            if (page < 0)
            {
                return TypedResults.BadRequest();
            }

            var newest = await database.NewestOfAsync(studio.Application);
            var (found, total) = await database.ReleasesOf(studio.Application).PageAsync(page, cancel);
            return TypedResults.Ok(new ShownReleases(
                [.. found.Select(one => new ShownRelease(one.Release.Number, one.Release.At, one.Release.By, one.Before is null, Parts.Changes(one.Release, one.Before, LanguageOf(request))))],
                total, Releases.PageSize, newest));
        });

        releases.MapPost("/{number:int}/back", async Task<Results<Ok<WentBack>, JsonHttpResult<StudioRefused>>> (
            int number, [FromBody] GoBack asked, [FromServices] Database database, [FromServices] StudioOf studio, [FromServices] IConfiguration settings,
            ClaimsPrincipal person, HttpRequest request, CancellationToken cancel) =>
        {
            var builder = Studio.BuilderOf(person);
            if (!builder.Rights.Contains(StudioRight.Release))
            {
                return Refuse(StudioRefusal.NotAllowed);
            }

            var all = database.ReleasesOf(studio.Application);
            if (await all.FindAsync(number, cancel) is not { } release)
            {
                return Refuse(StudioRefusal.NotFound);
            }

            var (application, wrong) = ApplicationFolder.Read(release.Files);
            try
            {
                var problems = Settings.ProblemsOf(settings, application, wrong);
                var (newest, before) = problems.Count == 0
                    ? await database.ReleaseAsync(application!, release.Files, builder.Id, asked.Newest, cancel)
                    : throw new RefusedApplicationException(problems);
                return TypedResults.Ok(new WentBack(newest.Number, newest != before));
            }
            catch (OldReleaseException)
            {
                return Refuse(StudioRefusal.NewRelease);
            }
            catch (RefusedApplicationException refused)
            {
                // What is gone from the release stands in the one that runs.
                var runs = await all.NewestAsync(cancel);
                return Refuse(StudioRefusal.NotReleased, [.. refused.Problems.Select(problem => Parts.Told(problem, LanguageOf(request), release.Files, runs!.Files))]);
            }
        });
    }

    private static string LanguageOf(HttpRequest request) => BrowserLanguage.Of(request, _languages, "en");

    private static JsonHttpResult<StudioRefused> Refuse(StudioRefusal refusal, params IReadOnlyList<ReleaseProblem> problems) =>
        TypedResults.Json(new StudioRefused(refusal, problems), statusCode: _statuses[refusal]);
}

internal enum StudioRefusal
{
    /// <summary>The person lacks the right for it.</summary>
    NotAllowed,

    /// <summary>There is no such release.</summary>
    NotFound,

    /// <summary>Somebody released something after the person saw the list.</summary>
    NewRelease,

    /// <summary>Something stands in the way of the release.</summary>
    NotReleased,
}

internal sealed record StudioRefused(StudioRefusal Refusal, IReadOnlyList<ReleaseProblem> Problems);

/// <param name="Language">That of the browser, as far as Studio speaks it.</param>
/// <param name="Person">What the person is called, by which they can be given a right.</param>
internal sealed record StudioView(string Application, string Language, string Person, IReadOnlyList<StudioRight> Rights);

/// <param name="Newest">The one that runs, whichever page this is. Whoever goes back says that they saw it.</param>
internal sealed record ShownReleases(IReadOnlyList<ShownRelease> Releases, long Total, int PageSize, ReleaseMark Newest);

/// <param name="By">Who made it, or null when a command did.</param>
/// <param name="First">Whether there is none before it. Then its changes are not told.</param>
internal sealed record ShownRelease(int Number, DateTimeOffset At, string? By, bool First, IReadOnlyList<PartChange> Changes);

/// <param name="Newest">The one that ran when the person decided it.</param>
internal sealed record GoBack(ReleaseMark Newest);

/// <param name="Release">The one that runs now.</param>
/// <param name="Released">Whether it is a new one. The one before can have had the same files.</param>
internal sealed record WentBack(int Release, bool Released);
