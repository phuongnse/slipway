using Slipway.Model;

namespace Slipway.Server;

/// <summary>
/// What whoever starts Slipway has to say. Each part adds its problems to a list, so that everything that is wrong is
/// told at once, and is null then.
/// </summary>
internal static class Settings
{
    private const string ApplicationName = "application";
    private const string AllSignIns = "signIns";
    private const string OfStudio = "studio";
    private const string Requires = "requires";
    private const string Claims = "claims";

    // What the settings of the one sign-in were under before there could be several.
    private const string OneSignIn = "signIn";

    private static readonly string[] _needed = ["address", "client", "secret"];
    private static readonly string[] _ofStudio = [.. _needed, Requires];
    private static readonly string[] _ofSignIn = [.. _ofStudio, Claims];

    /// <returns>The name of the application.</returns>
    public static string? Application(IConfiguration settings, List<Problem> problems) =>
        Text(settings, ApplicationName, "the name of the application, such as --application trade-permits", problems);

    /// <summary>An application can be released only where it is meant to run. Whoever does not say which one does may release any.</summary>
    private static void IsFor(IConfiguration settings, Application application, List<Problem> problems)
    {
        if (settings[ApplicationName] is { Length: > 0 } name && name != application.Name)
        {
            problems.Add(new Problem(ProblemCode.Value, "application.json", "/name",
                $"This is the application \"{application.Name}\", and the setting {ApplicationName} is \"{name}\". It has to be the name of the application that runs."));
        }
    }

    /// <returns>All that keeps an application from being released here: what is wrong with its files, and with the settings for it.</returns>
    /// <param name="application">Null when something is wrong with the files.</param>
    public static List<Problem> ProblemsOf(IConfiguration settings, Application? application, IReadOnlyList<Problem> wrong)
    {
        var problems = wrong.ToList();
        if (application is not null)
        {
            // Or there would be a release that cannot start here.
            IsFor(settings, application, problems);
            SignIns(settings, application, problems);
        }

        return problems;
    }

    public static string? Database(IConfiguration settings, List<Problem> problems) =>
        Text(settings, "database", "which database keeps the records, such as --database \"Host=localhost;Username=slipway;Password=...\"", problems);

    /// <returns>What is said of each sign-in of the application, by its name.</returns>
    public static IReadOnlyDictionary<string, SignInSettings> SignIns(IConfiguration settings, Application application, List<Problem> problems)
    {
        // One with all that a sign-in needs can be for a release that is still to come, or for one that ran before. Any other
        // can be a name that is misspelt.
        foreach (var other in settings.GetSection(AllSignIns).GetChildren().Where(other =>
            !application.SignIns.Keys.Contains(other.Key, StringComparer.OrdinalIgnoreCase) && !_needed.All(name => other[name] is { Length: > 0 })))
        {
            problems.Add(new Problem(ProblemCode.Unknown, "", "",
                $"The setting {other.Path} is for a sign-in that the application does not have. It has: {string.Join(", ", application.SignIns.Keys.Order(StringComparer.Ordinal))}. One that is still to come needs all of: {string.Join(", ", _needed)}."));
        }

        // Only the top has environment variables among its settings, so not every name there can be checked. This one can.
        if (settings.GetSection(OneSignIn).GetChildren().Any())
        {
            problems.Add(new Problem(ProblemCode.Unknown, "", "", $"There is no setting {OneSignIn}. Those of a sign-in are under {AllSignIns} and its name, such as {AllSignIns}:officers:address."));
        }

        return application.SignIns.Keys.Select(name => (name, SignIn(settings, name, application.SignIns[name].BelongsTo, problems))).Where(one => one.Item2 is not null).ToDictionary(one => one.name, one => one.Item2!);
    }

    /// <returns>Where people sign in to Studio, or null also when nothing is said of that. Then there is no Studio.</returns>
    public static SignInSettings? Studio(IConfiguration settings, List<Problem> problems) =>
        settings.GetSection(OfStudio).Exists() ? SignIn(settings, OfStudio, "Studio", _ofStudio, problems) : null;

    private static SignInSettings? SignIn(IConfiguration settings, string signIn, BelongsTo? belongsTo, List<Problem> problems)
    {
        var name = $"{AllSignIns}:{signIn}";
        var read = SignIn(settings, name, $"\"{signIn}\"", _ofSignIn, problems);
        var before = problems.Count;
        var ofClaims = settings.GetSection($"{name}:{Claims}");
        if (ofClaims.Value is not null)
        {
            problems.Add(new Problem(ProblemCode.Value, "", "", $"The setting {name}:{Claims} names a kind of record and the claim that says which one, such as --{name}:{Claims}:company company_code."));
        }

        var code = belongsTo is null ? null : Text(settings, $"{name}:{Claims}:{belongsTo.Entity}",
            $"which claim of an account has the {belongsTo.Field} of its {belongsTo.Entity}, such as --{name}:{Claims}:{belongsTo.Entity} {belongsTo.Entity}_{belongsTo.Field}", problems);
        foreach (var other in ofClaims.GetChildren().Where(other => !string.Equals(other.Key, belongsTo?.Entity, StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add(new Problem(ProblemCode.Unknown, "", "", $"The setting {other.Path} is for nothing. The application says with \"belongsTo\" in sign-ins/{signIn}.json what people belong to."));
        }

        return problems.Count > before ? null : read is null ? null : read with { Code = code };
    }

    /// <param name="name">The section that has them.</param>
    /// <param name="into">What people get into by it.</param>
    /// <param name="known">All that it can have.</param>
    private static SignInSettings? SignIn(IConfiguration settings, string name, string into, string[] known, List<Problem> problems)
    {
        var before = problems.Count;
        var address = Text(settings, $"{name}:address", $"where people sign in for {into}, such as --{name}:address https://keycloak.example.com/realms/slipway", problems);
        var client = Text(settings, $"{name}:client", $"as what Slipway is known there, such as --{name}:client slipway", problems);
        var secret = Text(settings, $"{name}:secret", $"how Slipway proves that there, best in the environment variable {name.Replace(":", "__", StringComparison.Ordinal)}__secret", problems);
        if (address is not null && !IsSafe(address))
        {
            problems.Add(new Problem(ProblemCode.Value, "", "", $"The setting {name}:address is \"{address}\". It has to begin with https://. Only on this machine itself http:// will do."));
        }

        // One that is misspelt could be what keeps others out, so nothing is passed over.
        foreach (var other in settings.GetSection(name).GetChildren().Where(other => !known.Contains(other.Key, StringComparer.OrdinalIgnoreCase)))
        {
            problems.Add(new Problem(ProblemCode.Unknown, "", "", $"There is no setting {other.Path}. It has: {string.Join(", ", known)}."));
        }

        var requires = settings.GetSection($"{name}:{Requires}");
        var claims = requires.GetChildren().ToList();
        if (requires.Value is not null || claims.Exists(claim => claim.Value is not { Length: > 0 }))
        {
            problems.Add(new Problem(ProblemCode.Value, "", "", $"The setting {name}:{Requires} names a claim and what it has to be, such as --{name}:{Requires}:hd example.com."));
        }

        return problems.Count > before ? null : new SignInSettings(new Uri(address!), client!, secret!, claims.ToDictionary(claim => claim.Key, claim => claim.Value!), null);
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
/// <param name="Requires">What an account has to have to be let in, by the name of the claim that says it. Whoever vouches for everybody, as Google does, says so of each account.</param>
/// <param name="Code">The claim that says to which record somebody belongs, or null when the application asks nothing of that.</param>
internal sealed record SignInSettings(Uri Address, string Client, string Secret, IReadOnlyDictionary<string, string> Requires, string? Code);
