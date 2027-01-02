using Microsoft.Extensions.FileProviders;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

public static class SlipwayServer
{
    /// <exception cref="RefusedApplicationException">A setting is wrong, or nothing is released that could run.</exception>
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

        Application application;
        IReadOnlyDictionary<string, SignInSettings> signIns = new Dictionary<string, SignInSettings>();
        var database = await Database.OpenAsync(address);
        try
        {
            (application, var records) = await database.FitAsync(name, release =>
            {
                var read = Release.Read(name, release);
                // Which there have to be, only the application says.
                signIns = Settings.SignIns(builder.Configuration, read, problems);
                return problems.Count == 0 ? read : throw new RefusedApplicationException(problems);
            });
            builder.Services.AddSingleton(records);
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }

        builder.Services.AddSingleton(application);
        builder.Services.AddSingleton(database.PeopleOf(application));
        builder.Services.AddSingleton(_ => database);
        builder.Services.AddSignIns(application, signIns);
        builder.Services.AddAuthorization();
        builder.Services.AddApi();
        builder.Services.AddScreen(builder.Environment.WebRootPath);

        var app = builder.Build();
        // The services close only what they have handed out, so the database is asked for here.
        app.Services.GetRequiredService<Database>();
        app.UsePolicy();
        // Only what the page is made of. The page itself comes from the addresses below, which ask who somebody is.
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(app.Environment.WebRootPath, "assets")), RequestPath = "/assets" });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapScreen(application);
        app.MapApi(application);
        return app;
    }
}
