using Microsoft.Extensions.FileProviders;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

public static class SlipwayServer
{
    /// <exception cref="RefusedApplicationException">A setting is wrong, nothing is released that could run, or the database does not fit it or cannot be used.</exception>
    public static async Task<WebApplication> BuildAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "web") });
        var problems = new List<Problem>();
        var name = Settings.Application(builder.Configuration, problems);
        var address = Settings.Database(builder.Configuration, problems);
        if (name is null || address is null)
        {
            throw new RefusedApplicationException(problems);
        }

        var database = await Database.OpenAsync(address);
        builder.Services.AddSingleton(_ => database);
        builder.Services.AddDataProtection();
        builder.Services.AddSingleton(services => new RunningReleases(
            services.GetRequiredService<Database>(), name, services.GetRequiredService<IConfiguration>(), services, services.GetRequiredService<ILogger<RunningReleases>>()));

        var app = builder.Build();
        try
        {
            var releases = app.Services.GetRequiredService<RunningReleases>();
            await releases.StartAsync();
            app.UsePolicy();
            // Only what the page is made of, which is the same in every release. All else is for the release to answer.
            app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(app.Environment.WebRootPath, "assets")), RequestPath = "/assets" });
            app.Run(releases.ServeAsync);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }
}
