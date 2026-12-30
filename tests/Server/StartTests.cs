using System.Diagnostics;
using Slipway.Server;

namespace Slipway.Tests.Server;

public class StartTests
{
    [Fact]
    public async Task An_application_with_a_mistake_does_not_run_and_the_mistake_is_told()
    {
        var folder = Directory.CreateTempSubdirectory("slipway-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "application.json"), """{ "languages": ["vi"], "colour": "red" }""", TestContext.Current.CancellationToken);

            var (code, errors) = await RunAsync("--application", folder.FullName);

            Assert.Equal(1, code);
            Assert.Contains("application.json /colour", errors, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Without_an_application_nothing_runs() => Assert.Equal(1, (await RunAsync()).Code);

    [Fact]
    public async Task Without_its_database_an_application_does_not_run()
    {
        var application = Path.Combine(AppContext.BaseDirectory, "samples", "trade-permits");

        Assert.Equal(1, (await RunAsync("--application", application)).Code);
        Assert.Equal(1, (await RunAsync("--application", application, "--database", "Host=127.0.0.1;Port=1;Username=nobody")).Code);
    }

    /// <summary>Runs the program itself, as somebody does who starts it.</summary>
    private static async Task<(int Code, string Errors)> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [typeof(SlipwayServer).Assembly.Location, "--urls", "http://127.0.0.1:0", .. args]) { RedirectStandardError = true };
        using var server = Process.Start(start)!;
        try
        {
            var errors = await server.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            await server.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (server.ExitCode, errors);
        }
        finally
        {
            server.Kill();
        }
    }
}
