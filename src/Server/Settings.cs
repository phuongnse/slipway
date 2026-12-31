using Slipway.Model;

namespace Slipway.Server;

/// <summary>
/// What whoever starts Slipway has to say. Each part adds its problems to a list, so that everything that is wrong is
/// told at once, and is null then.
/// </summary>
internal static class Settings
{
    public static Application? Application(IConfiguration settings, List<Problem> problems)
    {
        if (Text(settings, "application", "which application to run, such as --application samples/trade-permits", problems) is not { } folder)
        {
            return null;
        }

        var (application, wrong) = ApplicationFolder.Read(folder);
        problems.AddRange(wrong);
        return application;
    }

    public static string? Database(IConfiguration settings, List<Problem> problems) =>
        Text(settings, "database", "which database keeps the records, such as --database \"Host=localhost;Username=slipway;Password=...\"", problems);

    public static SignInSettings? SignIn(IConfiguration settings, List<Problem> problems)
    {
        var address = Text(settings, "signIn:address", "where people sign in, such as --signIn:address https://keycloak.example.com/realms/slipway", problems);
        var client = Text(settings, "signIn:client", "as what Slipway is known there, such as --signIn:client slipway", problems);
        var secret = Text(settings, "signIn:secret", "how Slipway proves that there, best in the environment variable signIn__secret", problems);
        if (address is not null && !IsSafe(address))
        {
            problems.Add(new Problem(ProblemCode.Value, "", "", $"The setting signIn:address is \"{address}\". It has to begin with https://. Only on this machine itself http:// will do."));
            return null;
        }

        return address is null || client is null || secret is null ? null : new SignInSettings(new Uri(address), client, secret);
    }

    /// <summary>Who somebody is must not be read or changed on its way.</summary>
    private static bool IsSafe(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    private static string? Text(IConfiguration settings, string name, string what, List<Problem> problems)
    {
        if (settings[name] is { Length: > 0 } text)
        {
            return text;
        }

        problems.Add(new Problem(ProblemCode.Missing, "", "", $"Say {what}."));
        return null;
    }
}

/// <param name="Address">Where the program for signing in describes itself with OpenID Connect. For Keycloak it is the address of a realm.</param>
/// <param name="Client">What it calls Slipway.</param>
/// <param name="Secret">What Slipway proves with that it is this client.</param>
internal sealed record SignInSettings(Uri Address, string Client, string Secret);
