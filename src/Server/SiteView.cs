using Slipway.Model;

namespace Slipway.Server;

/// <summary>
/// A site as one person sees it, in one language. The browser draws just this: what the person may not see or do is not
/// in it. That spares them buttons that would be refused. It protects nothing, which the records do themselves.
/// </summary>
/// <param name="Color">The main colour, or null when the site has none of its own. White text on it can be read, and so can text of this colour on white.</param>
/// <param name="Pages">In the order of the menu, and none when the person has no use of the site.</param>
internal sealed record SiteView(string Label, string Language, string? Color, IReadOnlyList<PageView> Pages)
{
    public static SiteView Of(Application application, Site site, IReadOnlyList<string> roles, string language) => new(
        site.Label[language],
        language,
        site.Theme?.Color,
        [.. site.Pages
            .Select(name => new PageView(name, application.Pages[name].Label[language], [.. application.Pages[name].Content
                .Where(table => application.May(roles, RecordAction.Read, table.Of))
                .Select(table => TableView.Of(application, table, roles, language))]))
            .Where(page => page.Content.Count > 0)]);
}

internal sealed record PageView(string Name, string Label, IReadOnlyList<TableView> Content);

/// <param name="Entity">Whose records it shows.</param>
/// <param name="Fields">The columns of the table, and what a form asks for.</param>
internal sealed record TableView(string Entity, string Label, IReadOnlyList<FieldView> Fields, bool MayCreate, bool MayUpdate)
{
    public static TableView Of(Application application, Table table, IReadOnlyList<string> roles, string language)
    {
        var entity = application.Entities[table.Of];
        return new TableView(
            table.Of,
            entity.Label[language],
            [.. entity.Fields.Select(field => new FieldView(field.Name, field.Label[language], field.Required, field.MaxLength))],
            May(RecordAction.Create),
            May(RecordAction.Update));

        bool May(RecordAction action) => table.Actions.Contains(action) && application.May(roles, action, table.Of);
    }
}

internal sealed record FieldView(string Name, string Label, bool Required, int? MaxLength);
