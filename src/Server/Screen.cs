using System.Net.Mime;
using System.Security.Cryptography;
using Slipway.Model;

namespace Slipway.Server;

/// <summary>The addresses that people open. All of them give the one page of the browser's part, which then asks the server what is on it.</summary>
internal static class Screen
{
    // web/vite.config.ts writes this into the page wherever a style is allowed.
    private const string StyleCode = "STYLE-CODE";

    /// <summary>
    /// Whatever gets into a page, it runs nothing from elsewhere and sends nothing there. And no other site can show
    /// Slipway inside itself, where people would click on something that they do not see.
    /// </summary>
    public static void UsePolicy(this IApplicationBuilder app, Uri signIn) => app.Use((context, next) =>
    {
        // Ant Design makes styles in the browser. Only those that name the code of this one answer count.
        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items[StyleCode] = code;
        // Of a style that is blocked, the browser says how it begins, so that it can be found.
        // Signing out leads to where people sign in, which counts as sending a form there.
        context.Response.Headers.ContentSecurityPolicy =
            $"default-src 'self'; style-src 'self' 'nonce-{code}' 'report-sample'; form-action 'self' {signIn.GetLeftPart(UriPartial.Authority)}; frame-ancestors 'none'; base-uri 'none'; object-src 'none'";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return next(context);
    });

    public static void MapScreen(this WebApplication app, Application application)
    {
        var html = File.ReadAllText(Path.Combine(app.Environment.WebRootPath, "index.html"));
        app.MapGet("/", (HttpContext context) => WhenSignedInAsync(context, () =>
        {
            if (FirstOf(application, SignIn.PersonOf(context.User).Roles) is { } first)
            {
                context.Response.Redirect(first);
                return Task.CompletedTask;
            }

            // Somebody who has no use of any site yet. The page says so.
            return ShowAsync(context, html);
        }));
        app.MapGet($"/{application.Name}/{{site}}/{{page?}}", (HttpContext context, string site, string? page) => WhenSignedInAsync(context, () =>
            application.Sites.TryGetValue(site, out var found) && (page is null || found.Pages.Contains(page))
                ? ShowAsync(context, html)
                : SayNoPageAsync(context)));

        // One record, the form that changes it, and the one that adds one.
        foreach (var rest in (string[])["{id:guid}", "{id:guid}/change", "new"])
        {
            app.MapGet($"/{application.Name}/{{site}}/{{page}}/{rest}", (HttpContext context, string site, string page) => WhenSignedInAsync(context, () =>
                application.Sites.TryGetValue(site, out var found) && application.OpenedFrom(found).Contains(page) ? ShowAsync(context, html) : SayNoPageAsync(context)));
        }
    }

    /// <summary>A page that goes nowhere by itself, in the language of the browser as far as Slipway speaks it.</summary>
    public static Task SayAsync(HttpContext context, int status, Func<Words, (string What, string Link)> say)
    {
        var words = Words.Of(context);
        var (what, link) = say(words);
        context.Response.StatusCode = status;
        return WriteAsync(context, $"""<!doctype html><html lang="{words.Language}"><title>Slipway</title><h1>{what}</h1><p><a href="/">{link}</a></p></html>""");
    }

    private static Task SayNoPageAsync(HttpContext context) =>
        SayAsync(context, StatusCodes.Status404NotFound, words => (words.NoPage, words.ToFirstPage));

    // The way back is the address that was asked for, which begins with that of this application. A link cannot name another.
    private static Task WhenSignedInAsync(HttpContext context, Func<Task> go) =>
        context.User.Identity?.IsAuthenticated == true ? go() : SignIn.EnterAsync(context, context.Request.Path.ToUriComponent());

    private static string? FirstOf(Application application, IReadOnlyList<string> roles) => application.Sites
        .OrderBy(site => site.Key, StringComparer.Ordinal)
        .Select(site => SiteView.Of(application, site.Value, roles, application.Languages[0]).Pages is [var page, ..] ? $"/{application.Name}/{site.Key}/{page.Name}" : null)
        .FirstOrDefault(address => address is not null);

    private static Task ShowAsync(HttpContext context, string html)
    {
        // Each answer has a code of its own, and the names of the other files change with their content. So nobody keeps this one.
        context.Response.Headers.CacheControl = "no-store";
        return WriteAsync(context, html.Replace(StyleCode, (string)context.Items[StyleCode]!, StringComparison.Ordinal));
    }

    private static Task WriteAsync(HttpContext context, string html)
    {
        context.Response.ContentType = $"{MediaTypeNames.Text.Html}; charset=utf-8";
        return context.Response.WriteAsync(html, context.RequestAborted);
    }
}
