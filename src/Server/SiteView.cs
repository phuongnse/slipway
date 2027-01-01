using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// A site as one person sees it, in one language. The browser draws just this: what the person may not see or do is not
/// in it. That spares them buttons that would be refused. It protects nothing, which the records do themselves.
/// </summary>
/// <param name="TimeZone">That of the application, such as Asia/Ho_Chi_Minh. Times are shown as they are there.</param>
/// <param name="Color">The main colour, or null when the site has none of its own. White text on it can be read, and so can text of this colour on white.</param>
/// <param name="Pages">In the order of the menu, and none when the person has no use of the site.</param>
/// <param name="RecordPages">Those that show one record each, which the tables open. They are in no menu.</param>
internal sealed record SiteView(string Label, string Language, string TimeZone, string? Color, IReadOnlyList<PageView> Pages, IReadOnlyList<PageView> RecordPages)
{
    public static SiteView Of(Application application, Site site, IReadOnlyList<string> roles, string language)
    {
        return new(site.Label[language], language, application.TimeZone.Id, site.Theme?.Color, Of(site.Pages), Of(application.OpenedFrom(site)));

        PageView[] Of(IEnumerable<string> pages) =>
        [
            .. pages.Select(name => new PageView(name, application.Pages[name].Label[language], [.. application.Pages[name].Content
                .Where(part => application.May(roles, RecordAction.Read, part.Of))
                .Select(part => PartView.Of(application, part, roles, language))]))
                .Where(page => page.Content.Count > 0),
        ];
    }
}

internal sealed record PageView(string Name, string Label, IReadOnlyList<PartView> Content);

internal enum Show
{
    /// <summary>The records of an entity.</summary>
    Table,

    /// <summary>One record with its rows, or the form for one. It is alone on its page.</summary>
    Record,
}

/// <param name="Entity">Whose records it shows.</param>
/// <param name="SortedBy">The fields by which a table can be sorted. It opens in the order of the first.</param>
/// <param name="Fields">The columns of a table. A form asks for all but the numbers that Slipway gives.</param>
/// <param name="Rows">The kinds of rows that a record has. A table does not show them.</param>
/// <param name="Opens">The page on which records of the table are shown, added and changed, or null when the table does that itself.</param>
internal sealed record PartView(
    Show Show, string Entity, string Label, IReadOnlyList<string> SortedBy, IReadOnlyList<FieldView> Fields, IReadOnlyList<RowsView> Rows, string? Opens, bool MayCreate, bool MayUpdate)
{
    public static PartView Of(Application application, Part part, IReadOnlyList<string> roles, string language)
    {
        var entity = application.Entities[part.Of];
        var table = part as Table;
        var actions = table is null ? part.Actions : application.ActionsOf(table);
        return new PartView(
            table is null ? Show.Record : Show.Table,
            part.Of,
            entity.Label[language],
            entity.SortedBy,
            [.. entity.Fields.Select(field => FieldView.Of(field, language))],
            [.. entity.Rows.Select(rows => new RowsView(rows.Name, rows.Label[language], [.. rows.Fields.Select(field => FieldView.Of(field, language))], rows.Required, Records.MostRows))],
            table?.Opens,
            May(RecordAction.Create),
            May(RecordAction.Update));

        bool May(RecordAction action) => actions.Contains(action) && application.May(roles, action, part.Of);
    }
}

/// <param name="Required">Whether a record needs at least one.</param>
/// <param name="Most">How many a record can have.</param>
internal sealed record RowsView(string Name, string Label, IReadOnlyList<FieldView> Fields, bool Required, int Most);

/// <param name="Min">The smallest whole number that it can be, or null when it is none.</param>
/// <param name="Max">The largest.</param>
/// <param name="Choices">In the order in which a form offers them, and none when it is no choice.</param>
/// <param name="To">The entity among whose records a form searches, or null when it is no reference.</param>
internal sealed record FieldView(string Name, string Label, FieldType Type, bool Required, int? MaxLength, long? Min, long? Max, IReadOnlyList<ChoiceView> Choices, string? To)
{
    public static FieldView Of(Field field, string language) => new(
        field.Name,
        field.Label[language],
        field.Type,
        field.Required,
        field.MaxLength,
        field.Min,
        field.Max,
        [.. field.Choices.Select(choice => new ChoiceView(choice.Name, choice.Label[language]))],
        field.To);
}

internal sealed record ChoiceView(string Name, string Label);
