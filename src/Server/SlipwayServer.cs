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
        var signIn = Settings.SignIn(builder.Configuration, problems);
        if (application is null || address is null || signIn is null)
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
        builder.Services.AddSignIn(signIn);
        builder.Services.AddAuthorization();
        builder.Services.AddApi();

        var app = builder.Build();
        // The services close only what they have handed out, so the database is asked for here.
        app.Services.GetRequiredService<Database>();
        app.UsePolicy(signIn.Address);
        // Only what the page is made of. The page itself comes from the addresses below, which ask who somebody is.
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(app.Environment.WebRootPath, "assets")), RequestPath = "/assets" });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapScreen(application);
        app.MapPost("/sign-out", SignIn.LeaveAsync);
        app.MapApi(application.Name);
        return app;
    }
}
