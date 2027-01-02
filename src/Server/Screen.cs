using System.Net.Mime;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// The addresses that people open. All of them give the one page of the browser's part. It asks the server what is on it,
/// or shows what the server has put into it.
/// </summary>
internal static class Screen
{
    // web/vite.config.ts writes this into the page wherever a style is allowed.
    private const string StyleCode = "STYLE-CODE";

    /// <returns>
    /// Where the sites of an application are. What their pages ask for is at the same address below /api. The first word of
    /// every address is Slipway's own, and a name that people give only comes after one, so they may give any.
    /// web/src/main.tsx takes it apart.
    /// </returns>
    public static string PathOf(string application) => $"/apps/{application}";

    /// <returns>Whether a page asks for something, and not a person for a page.</returns>
    public static bool IsForApi(HttpRequest request) => request.Path.StartsWithSegments("/api");

    /// <param name="folder">Where the browser's part is.</param>
    /// <param name="beginning">The address to which its pages lead when there is nowhere else to go.</param>
    /// <param name="language">In which they are when Slipway speaks none of the browser.</param>
    public static void AddScreen(this IServiceCollection services, string folder, string beginning, string language) =>
        services.AddSingleton(new Shell(File.ReadAllText(Path.Combine(folder, "index.html")), beginning, language));

    public static string BeginningOf(HttpContext context) => ShellOf(context).Beginning;

    public static string LanguageOf(HttpContext context) => ShellOf(context).Language;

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

    public static void MapScreen(this IEndpointRouteBuilder app, Application application)
    {
        app.MapGet("/", context => BeginAsync(context, application));
        app.MapSignOut(application, isUsable: true);
        foreach (var (name, site) in application.Sites)
        {
            var address = $"{PathOf(application.Name)}/{name}";
            app.MapGet($"{address}/{{page?}}", (HttpContext context, string? page) => WhenSignedInAsync(context, site.SignIn, _ =>
                page is null || site.Pages.Contains(page) ? ShowAsync(context) : SayNoPageAsync(context)));

            // One record, the form that changes it, and the one that adds one.
            foreach (var rest in (string[])["{id:guid}", "{id:guid}/change", "new"])
            {
                app.MapGet($"{address}/{{page}}/{rest}", (HttpContext context, string page) => WhenSignedInAsync(context, site.SignIn, _ =>
                    application.OpenedFrom(site).Contains(page) ? ShowAsync(context) : SayNoPageAsync(context)));
            }
        }

        app.MapNothingElse();
    }

    /// <summary>Tells people who open any other address that there is nothing, also where something is only taken, such as signing out.</summary>
    public static void MapNothingElse(this IEndpointRouteBuilder app) => app.MapGet("/{**other}", SayNothingThereAsync);

    /// <summary>
    /// Signing out, from the page of any site, also one that the release does not have, since the page can be from before.
    /// </summary>
    /// <param name="isUsable">Otherwise nothing that this release says of its sites counts.</param>
    public static void MapSignOut(this IEndpointRouteBuilder app, Application application, bool isUsable) =>
        app.MapPost($"{PathOf(application.Name)}/{{site}}/sign-out", (HttpContext context, string site) =>
            SignIn.LeaveAsync(context, isUsable ? application.Sites.GetValueOrDefault(site)?.SignIn : null));

    /// <summary>A page that says one thing and leads to the beginning, in the language of the browser as far as Slipway speaks it.</summary>
    public static Task SayAsync(HttpContext context, int status, Func<Words, (string What, string Link)> say) => SayAsync(context, status, words =>
    {
        var (what, link) = say(words);
        return (what, [(link, BeginningOf(context))]);
    });

    /// <summary>The same with links that lead elsewhere than to the beginning.</summary>
    public static Task SayAsync(HttpContext context, int status, Func<Words, (string What, IEnumerable<(string Text, string Address)> Links)> say)
    {
        var words = Words.Of(context);
        var (what, links) = say(words);
        context.Response.StatusCode = status;
        // The sign over it. A page that only asks or tells something has none.
        var sign = status switch { StatusCodes.Status200OK => "none", StatusCodes.Status404NotFound => "info", _ => "error" };
        var ways = string.Concat(links.Select(link => $"""<a href="{HtmlEncoder.Default.Encode(link.Address)}">{HtmlEncoder.Default.Encode(link.Text)}</a>"""));
        // The browser draws nothing of a template by itself. web/src/Said.tsx does.
        return ShowAsync(context, $"""<template lang="{words.Language}" data-sign="{sign}"><h1>{HtmlEncoder.Default.Encode(what)}</h1>{ways}</template>""");
    }

    /// <summary>For every address but that of signing out while the newest release cannot be used here. What the browser's part asks for gets no page.</summary>
    public static Task SayNotUsableAsync(HttpContext context)
    {
        if (!IsForApi(context.Request))
        {
            return SayAsync(context, StatusCodes.Status503ServiceUnavailable, words => (words.NotUsable, words.Again));
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return Task.CompletedTask;
    }

    /// <summary>For every address at which there is nothing to get. Only a person who opens one gets a page.</summary>
    private static Task SayNothingThereAsync(HttpContext context)
    {
        if (!IsForApi(context.Request))
        {
            return SayNoPageAsync(context);
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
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
            return SayAsync(context, StatusCodes.Status200OK, words => (words.WhereTo, sites.Select(site => (site.Value.Label[language], $"{PathOf(application.Name)}/{site.Key}"))));
        }

        return WhenSignedInAsync(context, sites[0].Value.SignIn, known =>
        {
            var person = SignIn.PersonOf(known);
            var release = context.RequestServices.GetRequiredService<Records>().Release;
            // The page of a site says so to somebody who has no use of it yet.
            var first = sites.Select(site => SiteView.Of(release, application, site.Value, person, application.Languages[0]).Pages is [var page, ..] ? $"{site.Key}/{page.Name}" : null)
                .FirstOrDefault(address => address is not null);
            context.Response.Redirect($"{PathOf(application.Name)}/{first ?? sites[0].Key}");
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Goes on with whoever has signed in, or leads to where that is done. The way back is the address that was asked for,
    /// which is one of Slipway. A link cannot name another.
    /// </summary>
    public static async Task WhenSignedInAsync(HttpContext context, string signIn, Func<ClaimsPrincipal, Task> go)
    {
        if (await SignIn.KnowAsync(context, signIn) is not { } known)
        {
            await SignIn.EnterAsync(context, signIn, context.Request.Path.ToUriComponent());
            return;
        }

        SetPolicy(context, known.LeadsTo);
        await go(known.Person);
    }

    /// <param name="said">What the page is to show, or nothing when it shows the site of its address.</param>
    public static Task ShowAsync(HttpContext context, string said = "")
    {
        // Each answer has a code of its own, and the names of the other files change with their content. So nobody keeps this one.
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = $"{MediaTypeNames.Text.Html}; charset=utf-8";
        var html = ShellOf(context).Html.Replace(StyleCode, (string)context.Items[StyleCode]!, StringComparison.Ordinal);
        return context.Response.WriteAsync(html.Replace("</body>", $"{said}</body>", StringComparison.Ordinal), context.RequestAborted);
    }

    private static Shell ShellOf(HttpContext context) => context.RequestServices.GetRequiredService<Shell>();

    /// <param name="Html">The one page of the browser's part, as scripts/build.sh has made it.</param>
    private sealed record Shell(string Html, string Beginning, string Language);
}
