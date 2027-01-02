using Microsoft.Extensions.FileProviders;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

public static class SlipwayServer
{
    /// <exception cref="RefusedApplicationException">The application or a setting is wrong, or the database does not fit, so nothing runs.</exception>
    public static async Task<WebApplication> BuildAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "web") });
        var problems = new List<Problem>();
        var application = Settings.Application(builder.Configuration, problems);
        var address = Settings.Database(builder.Configuration, problems);
        // Which there have to be, only the application says.
        var signIns = application is null ? null : Settings.SignIns(builder.Configuration, application, problems);
        if (application is null || address is null || signIns is null || problems.Count > 0)
        {
            throw new RefusedApplicationException(problems);
        }

        var database = await Database.OpenAsync(address);
        try
        {
            builder.Services.AddSingleton(await database.FitAsync(application));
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
