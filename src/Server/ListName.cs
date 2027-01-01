using System.Globalization;
using Slipway.Model;

namespace Slipway.Server;

/// <summary>
/// What a table is called that shows only some records: its page and its place there, such as to-assess/0. The browser
/// says this when it asks for them, so which ones they are is never its to say.
/// </summary>
internal static class ListName
{
    /// <returns>The name, or null when the table shows all records and needs none.</returns>
    public static string? Of(string page, int place, Part part) =>
        part is Table { Only: not null } ? string.Create(CultureInfo.InvariantCulture, $"{page}/{place}") : null;

    /// <returns>The table of this entity with this name, or null when there is none.</returns>
    public static Table? Find(Application application, string entity, string name) => application.Pages
        .SelectMany(page => page.Value.Content.Index().Where(part => part.Item.Of == entity && Of(page.Key, part.Index, part.Item) == name))
        .Select(part => (Table)part.Item).SingleOrDefault();
}
