using DotNet.Testcontainers.Builders;
using Microsoft.Playwright;

namespace Slipway.Tests.Screen;

/// <summary>
/// One real browser for a run of the tests. It runs in a container, so that a machine needs nothing but Docker, and
/// reaches Slipway and Keycloak on this machine through the connection to it.
/// </summary>
internal static class Chromium
{
    private const int Port = 3000;

    private static readonly Lazy<Task<IBrowser>> _started = new(StartAsync);

    public static Task<IBrowser> GetAsync() => _started.Value;

    private static async Task<IBrowser> StartAsync()
    {
        // The browser and the library understand each other only in the same version.
        var version = typeof(IPlaywright).Assembly.GetName().Version!.ToString(3);
        var container = new ContainerBuilder($"mcr.microsoft.com/playwright:v{version}-noble")
            .WithCommand("npx", "-y", $"playwright@{version}", "run-server", "--port", $"{Port}", "--host", "0.0.0.0")
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Listening on"))
            .Build();
        await container.StartAsync();
        var playwright = await Playwright.CreateAsync();
        return await playwright.Chromium.ConnectAsync($"ws://127.0.0.1:{container.GetMappedPublicPort(Port)}/", new() { ExposeNetwork = "<loopback>" });
    }
}
