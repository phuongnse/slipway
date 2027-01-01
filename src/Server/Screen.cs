using System.Net.Mime;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Slipway.Model;
using Slipway.Server.Data;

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
    public static void UsePolicy(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        // Ant Design makes styles in the browser. Only those that name the code of this one answer count.
        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items[StyleCode] = code;
        SetPolicy(context);
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return next(context);
    });

    /// <param name="leadsTo">Where signing out leads from the page, which counts as sending a form there.</param>
    private static void SetPolicy(HttpContext context, params IEnumerable<string> leadsTo) =>
        // Of a style that is blocked, the browser says how it begins, so that it can be found.
        context.Response.Headers.ContentSecurityPolicy =
            $"default-src 'self'; style-src 'self' 'nonce-{context.Items[StyleCode]}' 'report-sample'; form-action {string.Join(' ', leadsTo.Prepend("'self'"))}; frame-ancestors 'none'; base-uri 'none'; object-src 'none'";

    public static void MapScreen(this WebApplication app, Application application)
    {
        var html = File.ReadAllText(Path.Combine(app.Environment.WebRootPath, "index.html"));
        app.MapGet("/", context => BeginAsync(context, application));
        foreach (var (name, site) in application.Sites)
        {
            var address = $"/{application.Name}/{name}";
            app.MapPost($"{address}/sign-out", context => SignIn.LeaveAsync(context, site.SignIn));
            app.MapGet($"{address}/{{page?}}", (HttpContext context, string? page) => WhenSignedInAsync(context, site.SignIn, _ =>
                page is null || site.Pages.Contains(page) ? ShowAsync(context, html) : SayNoPageAsync(context)));

            // One record, the form that changes it, and the one that adds one.
            foreach (var rest in (string[])["{id:guid}", "{id:guid}/change", "new"])
            {
                app.MapGet($"{address}/{{page}}/{rest}", (HttpContext context, string page) => WhenSignedInAsync(context, site.SignIn, _ =>
                    application.OpenedFrom(site).Contains(page) ? ShowAsync(context, html) : SayNoPageAsync(context)));
            }
        }

        app.MapGet($"/{application.Name}/{{**other}}", SayNoPageAsync);
    }

    /// <summary>A page that goes nowhere by itself, in the language of the browser as far as Slipway speaks it.</summary>
    public static Task SayAsync(HttpContext context, int status, Func<Words, (string What, string Link)> say) => SayAsync(context, status, words =>
    {
        var (what, link) = say(words);
        return (what, [(link, "/")]);
    });

    /// <summary>The same with links that lead elsewhere than to the beginning.</summary>
    public static Task SayAsync(HttpContext context, int status, Func<Words, (string What, IEnumerable<(string Text, string Address)> Links)> say)
    {
        var words = Words.Of(context);
        var (what, links) = say(words);
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        var ways = string.Concat(links.Select(link => $"""<p><a href="{HtmlEncoder.Default.Encode(link.Address)}">{HtmlEncoder.Default.Encode(link.Text)}</a></p>"""));
        return WriteAsync(context, $"""<!doctype html><html lang="{words.Language}"><title>Slipway</title><h1>{HtmlEncoder.Default.Encode(what)}</h1>{ways}</html>""");
    }

    private static Task SayNoPageAsync(HttpContext context) =>
        SayAsync(context, StatusCodes.Status404NotFound, words => (words.NoPage, words.ToFirstPage));

    /// <summary>
    /// Leads to the first page that somebody can use. Which sign-in knows them has to be clear for that, so where sites
    /// have different ones, people choose a site first.
    /// </summary>
    private static Task BeginAsync(HttpContext context, Application application)
    {
        var sites = application.Sites.OrderBy(site => site.Key, StringComparer.Ordinal).ToList();
        if (sites.Count == 0)
        {
            return SayNoPageAsync(context);
        }

        if (application.SignIns.Count > 1)
        {
            var language = BrowserLanguage.Of(context.Request, application);
            return SayAsync(context, StatusCodes.Status200OK, words => (words.WhereTo, sites.Select(site => (site.Value.Label[language], $"/{application.Name}/{site.Key}"))));
        }

        return WhenSignedInAsync(context, sites[0].Value.SignIn, person =>
        {
            // The page of a site says so to somebody who has no use of it yet.
            var first = sites.Select(site => SiteView.Of(application, site.Value, person.Roles, application.Languages[0]).Pages is [var page, ..] ? $"{site.Key}/{page.Name}" : null)
                .FirstOrDefault(address => address is not null);
            context.Response.Redirect($"/{application.Name}/{first ?? sites[0].Key}");
            return Task.CompletedTask;
        });
    }

    // The way back is the address that was asked for, which begins with that of this application. A link cannot name another.
    private static async Task WhenSignedInAsync(HttpContext context, string signIn, Func<Person, Task> go)
    {
        if (await SignIn.KnowAsync(context, signIn) is not { } known)
        {
            await SignIn.EnterAsync(context, signIn, context.Request.Path.ToUriComponent());
            return;
        }

        SetPolicy(context, known.LeadsTo);
        await go(known.Person);
    }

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
