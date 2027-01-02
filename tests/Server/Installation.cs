using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Slipway.Model;
using Slipway.Server;
using Slipway.Server.Data;

namespace Slipway.Tests.Server;

/// <summary>A Slipway that runs the small application of the tests, or one that differs from it in some files, with a database of its own, as somebody starts it.</summary>
internal sealed class Installation : IAsyncDisposable
{
    private static readonly string _permits = PermitsFolder();
    private static readonly string _sample = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");

    private readonly string[] _args;
    private readonly string _database;
    private readonly string _folder;
    private WebApplication _app;

    private Installation(WebApplication app, string[] args, string database, string folder)
    {
        _app = app;
        _args = args;
        _database = database;
        _folder = folder;
    }

    public Uri Address => new(_app.Urls.Single());

    public static string[] Settings(string database, string signIn, string application = "permits") =>
        // Only warnings and errors: a failed test must not be lost among a line for every step of every request that the servers write.
        ["--urls", "http://127.0.0.1:0", "--application", application, "--database", database, .. SignIn("officers", signIn), "--Logging:LogLevel:Default", "Warning"];

    /// <param name="address">Where people sign in.</param>
    public static string[] SignIn(string name, string address) =>
        [$"--signIns:{name}:address", address, $"--signIns:{name}:client", "slipway", $"--signIns:{name}:secret", "only-for-trying"];

    public static Task<Installation> StartAsync(string? signIn = null, params (string File, string Content)[] changes) => StartAsync(signIn, [], changes);

    /// <param name="settings">Those that it has beside the usual ones.</param>
    public static Task<Installation> StartAsync(string? signIn, string[] settings, params (string File, string Content)[] changes) =>
        StartAsync(changes.Length == 0 ? _permits : CopyWith(changes), signIn, settings);

    /// <summary>Starts the application that proves the platform, with both of its sign-ins.</summary>
    public static async Task<Installation> StartSampleAsync() =>
        await StartAsync(_sample, null, OfCompanies(await Keycloak.CompaniesAsync()));

    /// <returns>The settings of Studio, where people sign in with the same accounts as in the office.</returns>
    public static string[] OfStudio(string address) => ["--studio:address", address, "--studio:client", "slipway", "--studio:secret", "only-for-trying"];

    public static async Task<Installation> StartWithStudioAsync(params (string File, string Content)[] changes) =>
        await StartAsync(null, OfStudio(await Keycloak.AddressAsync()), changes);

    /// <returns>The settings of the sign-in that the sample has for companies.</returns>
    public static string[] OfCompanies(string address) => [.. SignIn("companies", address), "--signIns:companies:claims:company", "company_code"];

    /// <returns>How to connect to a new database in which an application is released: that of a folder, or the small one of the tests.</returns>
    public static async Task<string> ReleasedAsync(string? folder = null)
    {
        var address = await Postgres.NewDatabaseAsync();
        await ReleaseAsync(address, folder ?? _permits);
        return address;
    }

    /// <summary>Releases the application again after these files were changed, while this runs. It begins with the small application of the tests each time.</summary>
    public async Task ChangeAsync(params (string File, string Content)[] changes)
    {
        var folder = CopyWith(changes);
        try
        {
            await ReleaseAsync(_database, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task ReleaseAsync(string address, string folder)
    {
        var (application, files, problems) = ApplicationFolder.Read(folder);
        Assert.Empty(problems);
        await using var database = await Slipway.Server.Data.Database.OpenAsync(address, TestContext.Current.CancellationToken);
        await database.ReleaseAsync(application!, files, cancel: TestContext.Current.CancellationToken);
    }

    private static async Task<Installation> StartAsync(string folder, string? signIn, string[] settings)
    {
        var keycloak = signIn ?? await Keycloak.AddressAsync();
        var database = await ReleasedAsync(folder);
        string[] args = [.. Settings(database, keycloak, NameOf(folder)), .. settings];
        return new Installation(await ServeAsync(args), args, database, folder);
    }

    /// <summary>Stops Slipway and starts it again on the same database, with these settings beside those that it had. Its address is another then.</summary>
    public async Task RestartAsync(params string[] settings)
    {
        await _app.DisposeAsync();
        _app = await ServeAsync([.. _args, .. settings]);
    }

    /// <summary>Starts another server on the same database, as where many people need more than one.</summary>
    public Task<WebApplication> AnotherServerAsync() => ServeAsync(_args);

    private static async Task<WebApplication> ServeAsync(string[] args)
    {
        var app = await SlipwayServer.BuildAsync(args);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    /// <summary>Lets somebody sign in who has these roles, and no others.</summary>
    /// <returns>Their browser.</returns>
    public async Task<Browser> SignedInAsync(string account, params string[] roles)
    {
        var browser = new Browser(Address);
        using var page = await browser.SignInAsync(account, _args.Contains("--signIns:guests:address") ? "/apps/permits/office" : _folder == _sample ? "/apps/trade-permits/office" : "/");
        Assert.Equal(Address.Authority, page.RequestMessage!.RequestUri!.Authority);
        foreach (var role in roles)
        {
            Assert.Equal(0, (await CommandAsync("give", role, account)).Code);
        }

        return browser;
    }

    /// <summary>Lets somebody into Studio who has these rights, and no others.</summary>
    /// <returns>Their browser.</returns>
    public async Task<Browser> InStudioAsync(string account, params string[] rights)
    {
        var browser = new Browser(Address);
        browser.Http.DefaultRequestHeaders.Add("Accept-Language", "en");
        using var page = await browser.SignInAsync(account, "/studio");
        Assert.Equal(new Uri(Address, $"/studio/{NameOf(_folder)}/releases"), page.RequestMessage!.RequestUri);
        foreach (var right in rights)
        {
            Assert.Equal(0, (await CommandAsync("allow", right, account)).Code);
        }

        return browser;
    }

    private static string NameOf(string folder) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "application.json"))).RootElement.GetProperty("name").GetString()!;

    /// <summary>What the release that runs now consists of.</summary>
    private IServiceProvider Services => _app.Services.GetRequiredService<RunningReleases>().Services;

    private CookieAuthenticationOptions Sessions =>
        Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("officers");

    /// <summary>Sessions are judged from now on as if so much time had passed.</summary>
    public void MoveOn(TimeSpan time) => Sessions.TimeProvider = new LaterClock(time);

    /// <summary>From now on whoever vouches for the people of a sign-in names no address for signing out, as Google does.</summary>
    public async Task OfferNoWayOutAsync(string signIn)
    {
        var provider = Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get($"{signIn}:provider");
        var configuration = await provider.ConfigurationManager!.GetConfigurationAsync(TestContext.Current.CancellationToken);
        configuration.EndSessionEndpoint = null;
        // Nor does Google take a request ahead of the browser, so what is asked of it stands in the address.
        configuration.PushedAuthorizationRequestEndpoint = null;
    }

    /// <summary>From now on every request to an address goes on as if the browser that sent it were closed already.</summary>
    public void CloseBrowsersThatAsk(string path) => Sessions.CookieManager = new ClosedBrowsers(Sessions.CookieManager, path);

    /// <summary>Where the database is, for a test that holds something there.</summary>
    public string Database => _database;

    public Task RunSqlAsync(string sql) => Postgres.RunAsync(_database, sql);

    /// <returns>The first value of each row, which is a text.</returns>
    public Task<IReadOnlyList<string>> ReadSqlAsync(string sql) => Postgres.ReadAsync(_database, sql);

    /// <summary>Runs a command as whoever looks after the installation does, while Slipway serves.</summary>
    public Task<(int Code, string Output, string Errors)> CommandAsync(params string[] words) =>
        RunAsync([.. words, "--application", NameOf(_folder), "--database", _database]);

    /// <summary>Releases a folder with the command, for which whoever does it says all settings, as for a start.</summary>
    public Task<(int Code, string Output, string Errors)> ReleaseAsync(string folder) => CommandWithSettingsAsync("release", folder);

    public Task<(int Code, string Output, string Errors)> CommandWithSettingsAsync(params string[] words) => RunAsync([.. words, .. _args]);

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

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        if (_folder != _permits && _folder != _sample)
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>The small application of the tests, next to this file, so that it is read from the repository and not from the output.</summary>
    private static string PermitsFolder([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "permits");

    /// <returns>A folder of its own with the small application of the tests, after these files were changed. Whoever asks for it deletes it.</returns>
    public static string CopyWith((string File, string Content)[] changes)
    {
        var copy = Directory.CreateTempSubdirectory("slipway-").FullName;
        foreach (var file in Directory.EnumerateFiles(_permits, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(_permits, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        foreach (var (file, content) in changes)
        {
            var path = Path.Combine(copy, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return copy;
    }

    /// <summary>The browser is gone as soon as its cookie is read, which comes before anything is done for it.</summary>
    private sealed class ClosedBrowsers(ICookieManager cookies, string path) : ICookieManager
    {
        public string? GetRequestCookie(HttpContext context, string key)
        {
            if (context.Request.Path == path)
            {
                context.RequestAborted = new CancellationToken(canceled: true);
            }

            return cookies.GetRequestCookie(context, key);
        }

        public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options) => cookies.AppendResponseCookie(context, key, value, options);

        public void DeleteCookie(HttpContext context, string key, CookieOptions options) => cookies.DeleteCookie(context, key, options);
    }

    private sealed class LaterClock(TimeSpan by) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + by;
    }
}
