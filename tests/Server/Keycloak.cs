using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;

namespace Slipway.Tests.Server;

/// <summary>
/// One Keycloak for a run of the tests. Its realms know nothing of each other, as two companies have that vouch for
/// people. Two are those for trying Slipway out. That for companies has two accounts more, one that names no company and
/// one that names two. The third has accounts with the same names as the first, and says of each that it is of
/// guests.example.
/// </summary>
internal static partial class Keycloak
{
    private const string OfGuests = """
        "protocolMappers": [{ "name": "hd", "protocol": "openid-connect", "protocolMapper": "oidc-hardcoded-claim-mapper",
          "config": { "claim.name": "hd", "claim.value": "guests.example", "jsonType.label": "String", "id.token.claim": "true" } }],
        """;

    private static readonly Lazy<Task<string>> _started = new(StartAsync);

    /// <returns>Where people sign in.</returns>
    public static async Task<string> AddressAsync() => $"{await _started.Value}/realms/slipway";

    /// <returns>Where the others sign in.</returns>
    public static async Task<string> GuestsAsync() => $"{await _started.Value}/realms/guests";

    /// <returns>Where people from companies sign in.</returns>
    public static async Task<string> CompaniesAsync() => $"{await _started.Value}/realms/companies";

    private static async Task<string> StartAsync()
    {
        var realm = await ReadAsync("realm");
        var companies = JsonNode.Parse(await ReadAsync("companies"))!;
        var users = companies["users"]!.AsArray();
        foreach (var (name, codes) in ((string, string[])[])[("no-company", []), ("two-companies", ["DN-0001", "DN-0002"])])
        {
            var user = JsonNode.Parse(users[0]!.ToJsonString().Replace("first-company", name, StringComparison.Ordinal))!;
            user["attributes"]!["companyCode"] = new JsonArray([.. codes.Select(code => JsonValue.Create(code))]);
            users.Add(user);
        }

        // With these two a test does what somebody does who changes their own account there.
        users[0]!["realmRoles"] = new JsonArray("default-roles-companies");
        companies["clients"]!.AsArray().Add(JsonNode.Parse("""{ "clientId": "own-account", "publicClient": true, "directAccessGrantsEnabled": true, "fullScopeAllowed": true }"""));

        // Each account gets an id of Keycloak's own there, since no two can have the same.
        var guests = AccountId().Replace(realm.Replace("\"realm\": \"slipway\",", "\"realm\": \"guests\",", StringComparison.Ordinal)
            .Replace("\"clientId\": \"slipway\",", $"\"clientId\": \"slipway\", {OfGuests}", StringComparison.Ordinal), "");
        // It is removed when the tests end, however they end.
        var container = new ContainerBuilder("quay.io/keycloak/keycloak:26.8.2")
            .WithCommand("start-dev", "--import-realm")
            .WithResourceMapping(Encoding.UTF8.GetBytes(realm), "/opt/keycloak/data/import/realm.json")
            .WithResourceMapping(Encoding.UTF8.GetBytes(guests), "/opt/keycloak/data/import/guests.json")
            .WithResourceMapping(Encoding.UTF8.GetBytes(companies.ToJsonString()), "/opt/keycloak/data/import/companies.json")
            .WithPortBinding(8080, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer()
                .UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/realms/slipway"))
                .UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/realms/guests"))
                .UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/realms/companies")))
            .Build();
        await container.StartAsync();
        return $"http://localhost:{container.GetMappedPublicPort(8080)}";
    }

    private static Task<string> ReadAsync(string realm) => File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "keycloak", $"{realm}.json"));

    [GeneratedRegex("\"id\": \"[^\"]+\",")]
    private static partial Regex AccountId();
}
