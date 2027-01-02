using Microsoft.Extensions.FileProviders;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

public static partial class SlipwayServer
{
    /// <exception cref="RefusedApplicationException">A setting is wrong, or the database cannot be used. Without Studio also when nothing is released that could run, or the database does not fit it.</exception>
    public static async Task<WebApplication> BuildAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "web") });
        var problems = new List<Problem>();
        var name = Settings.Application(builder.Configuration, problems);
        var address = Settings.Database(builder.Configuration, problems);
        var signIn = Settings.Studio(builder.Configuration, problems);
        if (name is null || address is null || problems.Count > 0)
        {
            throw new RefusedApplicationException(problems);
        }

        var database = await Database.OpenAsync(address);
        builder.Services.AddSingleton(_ => database);
        builder.Services.AddDataProtection();
        builder.Services.AddSingleton(services => new RunningReleases(
            services.GetRequiredService<Database>(), name, services.GetRequiredService<IConfiguration>(), services, services.GetRequiredService<ILogger<RunningReleases>>()));

        if (signIn is not null)
        {
            builder.Services.AddSingleton(services => new Studio(name, signIn, services));
        }

        var app = builder.Build();
        try
        {
            var releases = app.Services.GetRequiredService<RunningReleases>();
            var studio = app.Services.GetService<Studio>();
            // With Studio, somebody can correct from there what is wrong with the release.
            await releases.StartAsync(evenWithout: studio is not null);
            app.UsePolicy();
            // Only what the page is made of, which is the same in every release. All else is for the release to answer.
            app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(app.Environment.WebRootPath, "assets")), RequestPath = "/assets" });
            if (studio is not null)
            {
                app.Use(studio.ServeAsync);
            }
            else
            {
                NoStudio(app.Logger);
            }

            app.Run(releases.ServeAsync);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "There is no Studio here. The settings studio:address, studio:client and studio:secret say where people sign in to it.")]
    private static partial void NoStudio(ILogger log);
}
