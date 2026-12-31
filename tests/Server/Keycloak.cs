using DotNet.Testcontainers.Builders;

namespace Slipway.Tests.Server;

/// <summary>One Keycloak for a run of the tests, with the same accounts as for trying Slipway out.</summary>
internal static class Keycloak
{
    private static readonly Lazy<Task<string>> _started = new(StartAsync);

    /// <returns>Where people sign in.</returns>
    public static Task<string> AddressAsync() => _started.Value;

    private static async Task<string> StartAsync()
    {
        var realm = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "keycloak", "realm.json"));
        // It is removed when the tests end, however they end.
        var container = new ContainerBuilder("quay.io/keycloak/keycloak:26.8.2")
            .WithCommand("start-dev", "--import-realm")
            .WithResourceMapping(realm, "/opt/keycloak/data/import/realm.json")
            .WithPortBinding(8080, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/realms/slipway")))
            .Build();
        await container.StartAsync();
        return $"http://localhost:{container.GetMappedPublicPort(8080)}/realms/slipway";
    }
}
