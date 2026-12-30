using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

public static class SlipwayServer
{
    /// <exception cref="RefusedApplicationException">The application is wrong, or the database does not fit it, so nothing runs.</exception>
    public static async Task<WebApplication> BuildAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "web") });
        var folder = builder.Configuration["application"];
        var (application, problems) = string.IsNullOrEmpty(folder)
            ? (null, [new Problem(ProblemCode.Missing, "", "", "Say which application to run, such as --application samples/trade-permits.")])
            : ApplicationFolder.Read(folder);
        if (application is null)
        {
            throw new RefusedApplicationException(problems);
        }

        var database = builder.Configuration["database"];
        (var records, problems) = string.IsNullOrEmpty(database)
            ? (null, [new Problem(ProblemCode.Missing, "", "", "Say which database keeps the records, such as --database \"Host=localhost;Username=slipway;Password=...\".")])
            : await Records.OpenAsync(database, application);
        if (records is null)
        {
            throw new RefusedApplicationException(problems);
        }

        builder.Services.AddSingleton(_ => records);
        var app = builder.Build();
        // The services close only what they have handed out, so the records are asked for here.
        app.Services.GetRequiredService<Records>();
        app.UseStaticFiles();
        app.MapGet("/", (HttpContext context) =>
        {
            // The names of the other files change with their content, so only this one must be asked for each time.
            context.Response.Headers.CacheControl = "no-cache";
            return Results.File(Path.Combine(app.Environment.WebRootPath, "index.html"), "text/html");
        });
        return app;
    }
}
