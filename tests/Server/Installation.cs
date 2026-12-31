using System.Diagnostics;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Slipway.Server;

namespace Slipway.Tests.Server;

/// <summary>A Slipway that runs the sample with a database of its own, as somebody starts it.</summary>
internal sealed class Installation : IAsyncDisposable
{
    private static readonly string _sample = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");

    private readonly WebApplication _app;
    private readonly string _database;

    private Installation(WebApplication app, string database)
    {
        _app = app;
        _database = database;
    }

    public Uri Address => new(_app.Urls.Single());

    public static string[] Settings(string database, string signIn) =>
        ["--urls", "http://127.0.0.1:0", "--application", _sample, "--database", database, "--signIn:address", signIn, "--signIn:client", "slipway", "--signIn:secret", "only-for-trying"];

    public static async Task<Installation> StartAsync(string? signIn = null)
    {
        var keycloak = signIn ?? await Keycloak.AddressAsync();
        var database = await Postgres.NewDatabaseAsync();
        var app = await SlipwayServer.BuildAsync(Settings(database, keycloak));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new Installation(app, database);
    }

    /// <returns>A browser in which somebody has signed in who has these roles, and no others.</returns>
    public async Task<Browser> SignedInAsync(string account, params string[] roles)
    {
        var browser = new Browser(Address);
        using var page = await browser.SignInAsync(account);
        Assert.Equal(Address.Authority, page.RequestMessage!.RequestUri!.Authority);
        foreach (var role in roles)
        {
            Assert.Equal(0, (await CommandAsync("give", role, account)).Code);
        }

        return browser;
    }

    private CookieAuthenticationOptions Sessions =>
        _app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);

    /// <summary>Sessions are judged from now on as if so much time had passed.</summary>
    public void MoveOn(TimeSpan time) => Sessions.TimeProvider = new LaterClock(time);

    /// <summary>From now on every request to an address goes on as if the browser that sent it were closed already.</summary>
    public void CloseBrowsersThatAsk(string path)
    {
        var validate = Sessions.Events.OnValidatePrincipal;
        Sessions.Events.OnValidatePrincipal = context =>
        {
            if (context.Request.Path == path)
            {
                context.HttpContext.RequestAborted = new CancellationToken(canceled: true);
            }

            return validate(context);
        };
    }

    public Task RunSqlAsync(string sql) => Postgres.RunAsync(_database, sql);

    /// <summary>Runs a command as whoever looks after the installation does, while Slipway serves.</summary>
    public Task<(int Code, string Output, string Errors)> CommandAsync(params string[] words) =>
        RunAsync([.. words, "--application", _sample, "--database", _database]);

    /// <summary>Runs the program itself until it ends.</summary>
    public static async Task<(int Code, string Output, string Errors)> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [typeof(SlipwayServer).Assembly.Location, .. args]) { RedirectStandardError = true, RedirectStandardOutput = true };
        using var program = Process.Start(start)!;
        try
        {
            var output = program.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var errors = await program.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            await program.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (program.ExitCode, await output, errors);
        }
        finally
        {
            program.Kill();
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private sealed class LaterClock(TimeSpan by) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + by;
    }
}
