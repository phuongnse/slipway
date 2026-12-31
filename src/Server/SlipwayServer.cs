using System.Text.Json;
using System.Text.Json.Serialization;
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

        builder.Services.AddSingleton(database.PeopleOf(application));
        builder.Services.AddSingleton(_ => database);
        builder.Services.AddSignIn(signIn);
        builder.Services.AddAuthorization();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            // What a type says has to be there is refused when it is not, instead of being null.
            options.SerializerOptions.RespectNullableAnnotations = true;
            options.SerializerOptions.RespectRequiredConstructorParameters = true;
        });

        var app = builder.Build();
        // The services close only what they have handed out, so the database is asked for here.
        app.Services.GetRequiredService<Database>();
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/", async (HttpContext context) =>
        {
            if (context.User.Identity?.IsAuthenticated != true)
            {
                await SignIn.EnterAsync(context);
                return;
            }

            // The names of the other files change with their content, so only this one must be asked for each time.
            context.Response.Headers.CacheControl = "no-cache";
            await Results.File(Path.Combine(app.Environment.WebRootPath, "index.html"), "text/html").ExecuteAsync(context);
        });
        app.MapPost("/sign-out", SignIn.LeaveAsync);
        app.MapRecords(application.Name);
        return app;
    }
}
