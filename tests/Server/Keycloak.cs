using System.Text;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;

namespace Slipway.Tests.Server;

/// <summary>
/// One Keycloak for a run of the tests. It has two realms that know nothing of each other, as two companies have that
/// vouch for people. The first is the one for trying Slipway out. The second has accounts with the same names, and says
/// of each that it is of guests.example.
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

    private static async Task<string> StartAsync()
    {
        var realm = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "keycloak", "realm.json"));
        // Each account gets an id of Keycloak's own there, since no two can have the same.
        var guests = AccountId().Replace(realm.Replace("\"realm\": \"slipway\",", "\"realm\": \"guests\",", StringComparison.Ordinal)
            .Replace("\"clientId\": \"slipway\",", $"\"clientId\": \"slipway\", {OfGuests}", StringComparison.Ordinal), "");
        // It is removed when the tests end, however they end.
        var container = new ContainerBuilder("quay.io/keycloak/keycloak:26.8.2")
            .WithCommand("start-dev", "--import-realm")
            .WithResourceMapping(Encoding.UTF8.GetBytes(realm), "/opt/keycloak/data/import/realm.json")
            .WithResourceMapping(Encoding.UTF8.GetBytes(guests), "/opt/keycloak/data/import/guests.json")
            .WithPortBinding(8080, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer()
                .UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/realms/slipway"))
                .UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/realms/guests")))
            .Build();
        await container.StartAsync();
        return $"http://localhost:{container.GetMappedPublicPort(8080)}";
    }

    [GeneratedRegex("\"id\": \"[^\"]+\",")]
    private static partial Regex AccountId();
}
