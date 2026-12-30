using Slipway.Model;

namespace Slipway.Server;

public static class SlipwayServer
{
    /// <exception cref="RefusedApplicationException">Something is wrong with the application, so nothing runs.</exception>
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "web") });
        var folder = builder.Configuration["application"];
        IReadOnlyList<Problem> problems = string.IsNullOrEmpty(folder)
            ? [new Problem(ProblemCode.Missing, "", "", "Say which application to run, such as --application samples/trade-permits.")]
            : ApplicationFolder.Read(folder).Problems;
        if (problems.Count > 0)
        {
            throw new RefusedApplicationException(problems);
        }

        var app = builder.Build();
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
