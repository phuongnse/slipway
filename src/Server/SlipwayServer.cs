namespace Slipway.Server;

public static class SlipwayServer
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(AppContext.BaseDirectory, "web") });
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
