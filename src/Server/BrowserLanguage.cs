using Slipway.Model;

namespace Slipway.Server;

/// <summary>The language that the browser asks for, as far as Slipway offers it.</summary>
internal static class BrowserLanguage
{
    /// <returns>That in which somebody sees what an application says.</returns>
    public static string Of(HttpRequest request, Application application) => Of(request, application.Languages, application.Languages[0]);

    /// <returns>The first language of the browser that is offered, or else <paramref name="otherwise"/>.</returns>
    public static string Of(HttpRequest request, IEnumerable<string> offered, string otherwise) =>
        request.GetTypedHeaders().AcceptLanguage
            .OrderByDescending(wanted => wanted.Quality ?? 1)
            .Select(wanted => wanted.Value.ToString().Split('-')[0].ToLowerInvariant())
            .FirstOrDefault(offered.Contains) ?? otherwise;
}
