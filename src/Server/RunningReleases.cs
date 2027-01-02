using System.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// Gives each request to the newest release. Which one that is gets asked with every request and by nothing else, so a new
/// release counts from the next thing that is done, on each server and without starting it again. A request that began
/// before ends with the release with which it began, as long as it needs nothing more from the data.
/// </summary>
public sealed partial class RunningReleases(Database database, string name, IConfiguration settings, IServiceProvider services, ILogger<RunningReleases> log) : IAsyncDisposable
{
    // Whoever takes up a release, so that it is done once and all others wait for it.
    private readonly SemaphoreSlim _one = new(1);

    private volatile RunningRelease? _running;

    // The release that cannot be used here, whatever is tried, and the last one of which the log says that it could not.
    private ReleaseMark? _unusable;
    private ReleaseMark? _told;

    /// <summary>What the release that runs now consists of.</summary>
    public IServiceProvider Services => _running!.Services;

    /// <exception cref="RefusedApplicationException">The newest release cannot be used.</exception>
    public async Task StartAsync() => _running = await TakeUpAsync();

    public async Task ServeAsync(HttpContext context)
    {
        while (true)
        {
            var (release, isUsable) = await EnterAsync();
            try
            {
                await release.ServeAsync(context, isUsable);
                return;
            }
            catch (OldReleaseException) when (!context.Response.HasStarted)
            {
                // Another one came just after this was asked, and nothing has been done. So it begins again, as if it came later.
                // What the old one has chosen for the address would lead the new one too, so that is taken away.
                context.SetEndpoint(null);
                context.Request.RouteValues.Clear();
                context.Response.Clear();
            }
            finally
            {
                await release.LeaveAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_running is { } running)
        {
            await running.LeaveAsync();
        }

        _one.Dispose();
    }

    /// <returns>The newest release, or the last one that could be used when the newest cannot. Whoever gets it has to leave it.</returns>
    private async Task<(RunningRelease Release, bool IsUsable)> EnterAsync()
    {
        while (true)
        {
            var newest = await database.NewestOfAsync(name);
            if (_running is { } running && running.Release == newest)
            {
                if (running.TryEnter())
                {
                    return (running, true);
                }

                continue;
            }

            await _one.WaitAsync();
            try
            {
                // Somebody may have taken it up in the meantime, or an even newer one. Nobody else can do that from here on.
                newest = await database.NewestOfAsync(name);
                var before = _running!;
                if (before.Release == newest)
                {
                    continue;
                }

                if (_unusable != newest && await TryTakeUpAsync(newest) is { } next)
                {
                    _running = next;
                    await before.LeaveAsync();
                    continue;
                }

                before.TryEnter();
                return (before, false);
            }
            finally
            {
                _one.Release();
            }
        }
    }

    private async Task<RunningRelease?> TryTakeUpAsync(ReleaseMark newest)
    {
        try
        {
            return await TakeUpAsync();
        }
        catch (RefusedApplicationException refused)
        {
            if (_told != newest)
            {
                CannotBeUsed(log, newest.Number, name, refused.Message);
                _told = newest;
            }

            // The database can be there again the next time. Settings and files stay as they are.
            _unusable = refused.Problems.All(problem => problem.Code == ProblemCode.Database) ? null : newest;
            return null;
        }
    }

    private async Task<RunningRelease> TakeUpAsync()
    {
        IReadOnlyDictionary<string, SignInSettings> signIns = new Dictionary<string, SignInSettings>();
        var released = await database.FitAsync(name, release =>
        {
            var read = Release.Read(name, release);
            var problems = new List<Problem>();
            // Which there have to be, only the application says.
            signIns = Settings.SignIns(settings, read, problems);
            return problems.Count == 0 ? read : throw new RefusedApplicationException(problems);
        });
        return new RunningRelease(released, signIns, services);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Release {Release} of {Application} cannot be used, and nobody can use the application here until that is corrected. {Why}")]
    private static partial void CannotBeUsed(ILogger log, int release, string application, string why);
}

/// <summary>
/// All that serves one release: its sign-ins, its addresses and the ways to its data. It is made beside the one before and
/// shares nothing with it that a release says something about, so no request ever gets a part of each.
/// </summary>
internal sealed class RunningRelease
{
    private readonly ServiceProvider _services;
    private readonly RequestDelegate _serve;
    private readonly RequestDelegate _refuse;

    // Those who use it: one for being the one that runs, and one for each request.
    private int _users = 1;

    /// <param name="server">What the whole server has, which every release gets from there.</param>
    public RunningRelease(ReleasedApplication released, IReadOnlyDictionary<string, SignInSettings> signIns, IServiceProvider server)
    {
        Release = released.Release;
        var environment = server.GetRequiredService<IWebHostEnvironment>();
        var services = new ServiceCollection();
        services.AddSingleton(server.GetRequiredService<ILoggerFactory>());
        services.AddSingleton(server.GetRequiredService<DiagnosticListener>());
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddLogging();
        services.AddRouting();
        services.AddSingleton(released.Application);
        services.AddSingleton(released.Records);
        services.AddSingleton(released.People);
        services.AddSignIns(released.Application, signIns);
        // Last, so that it counts. With keys of its own, a release could not read the cookies that another one wrote.
        services.AddSingleton(server.GetRequiredService<IDataProtectionProvider>());
        services.AddAuthorization();
        services.AddApi();
        services.AddScreen(environment.WebRootPath);
        _services = services.BuildServiceProvider();

        var app = new ApplicationBuilder(_services);
        app.UsePolicy();
        // Before an address is looked for, since the one of an old page can be gone.
        app.UseOfRelease(Release.Number);
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseEndpoints(addresses =>
        {
            addresses.MapScreen(released.Application);
            addresses.MapApi(released.Application);
        });
        app.Run(Screen.SayNothingThereAsync);
        _serve = app.Build();

        var closed = new ApplicationBuilder(_services);
        closed.UsePolicy();
        closed.UseRouting();
        // Whoever signs out is signed out, whatever else happens.
        closed.UseEndpoints(addresses => addresses.MapSignOut(released.Application, isUsable: false));
        closed.Run(Screen.SayNotUsableAsync);
        _refuse = closed.Build();
    }

    public ReleaseMark Release { get; }

    public IServiceProvider Services => _services;

    /// <returns>Whether it is still there. Whoever has entered has to leave.</returns>
    public bool TryEnter()
    {
        while (Volatile.Read(ref _users) is > 0 and var users)
        {
            if (Interlocked.CompareExchange(ref _users, users + 1, users) == users)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The last one to leave closes it.</summary>
    public async ValueTask LeaveAsync()
    {
        if (Interlocked.Decrement(ref _users) == 0)
        {
            await _services.DisposeAsync();
        }
    }

    /// <param name="isUsable">Otherwise it only signs people out and else says that the application cannot be used, since a newer release cannot be.</param>
    public async Task ServeAsync(HttpContext context, bool isUsable)
    {
        var ofServer = context.RequestServices;
        await using var scope = _services.CreateAsyncScope();
        context.RequestServices = scope.ServiceProvider;
        try
        {
            await (isUsable ? _serve : _refuse)(context);
        }
        finally
        {
            context.RequestServices = ofServer;
        }
    }
}
