using Slipway.Model;
using Slipway.Model.Expressions;
using Slipway.Server.Data;

namespace Slipway.Server;

/// <summary>
/// A site as one person sees it, in one language. The browser draws just this: what the person may not see or do is not
/// in it. That spares them buttons that would be refused. It protects nothing, which the records do themselves.
/// </summary>
/// <param name="Release">The number of the release of which this is. Whoever shows it says that again with each request for records.</param>
/// <param name="SignIn">The sign-in by which the site knows people. Whoever shows it says that again when somebody signs out.</param>
/// <param name="TimeZone">That of the application, such as Asia/Ho_Chi_Minh. Times are shown as they are there.</param>
/// <param name="Color">The main colour, or null when the site has none of its own. White text on it can be read, and so can text of this colour on white.</param>
/// <param name="Pages">In the order of the menu, and none when the person has no use of the site.</param>
/// <param name="RecordPages">Those that show one record each, which the tables open. They are in no menu.</param>
/// <param name="Missing">The record to which the person belongs by the sign-in, when it is not there yet, or null.</param>
internal sealed record SiteView(int Release, string SignIn, string Label, string Language, string TimeZone, string? Color, IReadOnlyList<PageView> Pages, IReadOnlyList<PageView> RecordPages, MissingView? Missing)
{
    /// <param name="own">The record to which the person belongs by the sign-in, as people see it. Only a form needs it.</param>
    public static SiteView Of(int release, Application application, Site site, Person person, string language, FoundRecord? own = null)
    {
        var roles = person.Roles;
        return new(release, site.SignIn, site.Label[language], language, application.TimeZone.Id, site.Theme?.Color, Of(site.Pages), Of(application.OpenedFrom(site)),
            person.Belongs is { Record: null } missing ? new MissingView(application.Entities[missing.Entity].Label[language], missing.Code) : null);

        PageView[] Of(IEnumerable<string> pages) =>
        [
            .. pages.Select(name => new PageView(name, application.Pages[name].Label[language], [.. application.Pages[name].Content.Index()
                .Where(part => application.GrantsOf(roles, RecordAction.Read, part.Item.Of) is { Count: > 0 } reading
                    && (part.Item as Table)?.Only?.Fields.All(field => reading.All(grant => grant.IsAbout(field))) != false)
                .Select(part => PartView.Of(application, part.Item, ListName.Of(name, part.Index, part.Item), person, language, own))]))
                .Where(page => page.Content.Count > 0),
        ];
    }
}

/// <param name="Label">What its kind is called.</param>
/// <param name="Code">What the sign-in says, by which somebody can add it.</param>
internal sealed record MissingView(string Label, string Code);

internal sealed record PageView(string Name, string Label, IReadOnlyList<PartView> Content);

internal enum Show
{
    /// <summary>The records of an entity.</summary>
    Table,

    /// <summary>One record with its rows, or the form for one. It is alone on its page.</summary>
    Record,
}

/// <param name="Entity">Whose records it shows.</param>
/// <param name="List">What the browser asks by for the records of a table that shows only some, or null when it shows all.</param>
/// <param name="SortedBy">The fields by which a table can be sorted. It opens in the order of the first.</param>
/// <param name="Fields">All that a record has and that the person sees of some records at least.</param>
/// <param name="Columns">The names of the fields that a table shows, in their order. None for a record.</param>
/// <param name="Rows">The kinds of rows that a record has. A table does not show them.</param>
/// <param name="Opens">The page on which records of the table are shown, added and changed, or null when the table does that itself.</param>
/// <param name="MayCreate">Whether the person may add records there. A new one could be none of those that a table with only some shows.</param>
/// <param name="MayUpdate">Whether the person may update records there at all. Each record says whether it can be updated now.</param>
/// <param name="Workflows">Those that the person may run there at all, in the order of their buttons. Each record says which of them it is ready for.</param>
internal sealed record PartView(
    Show Show,
    string Entity,
    string? List,
    string Label,
    IReadOnlyList<string> SortedBy,
    IReadOnlyList<FieldView> Fields,
    IReadOnlyList<string> Columns,
    IReadOnlyList<RowsView> Rows,
    string? Opens,
    bool MayCreate,
    bool MayUpdate,
    IReadOnlyList<WorkflowView> Workflows)
{
    public static PartView Of(Application application, Part part, string? list, Person person, string language, FoundRecord? own)
    {
        var roles = person.Roles;
        var entity = application.Entities[part.Of];
        var table = part as Table;
        var actions = table is null ? part.Actions : application.ActionsOf(table);
        var reading = application.GrantsOf(roles, RecordAction.Read, part.Of);
        var adding = application.GrantsOf(roles, RecordAction.Create, part.Of);
        var changing = application.GrantsOf(roles, RecordAction.Update, part.Of);
        return new PartView(
            table is null ? Show.Record : Show.Table,
            part.Of,
            list,
            entity.Label[language],
            [.. entity.SortedBy.Where(field => reading.All(grant => grant.IsAbout(field)))],
            [.. entity.Fields.Where(field => IsSeen(field.Name))
                .Select(field => FieldView.Of(field, language, field.IsEntered && IsIn(adding, field.Name), field.IsEntered && IsIn(changing, field.Name), BeginsWith(field)))],
            [.. (table?.Fields ?? []).Where(IsSeen)],
            [.. entity.Rows.Where(rows => IsSeen(rows.Name)).Select(rows => new RowsView(
                rows.Name, rows.Label[language], [.. rows.Fields.Select(field => FieldView.Of(field, language, true, true))], rows.Required, Records.MostRows, IsIn(adding, rows.Name), IsIn(changing, rows.Name)))],
            table?.Opens,
            list is null && May(RecordAction.Create),
            May(RecordAction.Update),
            [.. ((part as SingleRecord)?.Workflows ?? []).Where(name => application.MayRun(roles, name)).Select(name => WorkflowView.Of(name, application.Workflows[name], entity, language))]);

        bool IsSeen(string name) => IsIn(reading, name);

        // Where somebody may add only what belongs to them, that is what they would have to choose.
        FoundRecord? BeginsWith(Field field) =>
            field.To is { } to && to == person.Belongs?.Entity && adding.Count > 0 && adding.All(grant => grant.Only?.Parts.Any(part =>
                part.Root is CallNode { Name: Expression.BelongsTo } belongs && Expression.BelongingOf(belongs) == field.Name) == true) ? own : null;

        static bool IsIn(IReadOnlyList<Grant> grants, string name) => grants.Any(grant => grant.IsAbout(name));

        bool May(RecordAction action) => actions.Contains(action) && application.May(roles, action, part.Of);
    }
}

/// <param name="Label">What its button says.</param>
/// <param name="Asks">The fields that somebody enters for it, each as it is asked for here.</param>
internal sealed record WorkflowView(string Name, string Label, IReadOnlyList<FieldView> Asks)
{
    public static WorkflowView Of(string name, Workflow workflow, Entity entity, string language) => new(name, workflow.Label[language], [.. workflow.Asks.Select(ask =>
        FieldView.Of(entity.Fields.Single(field => field.Name == ask.Field), language, false, true) is var field ? field with { Required = field.Required || ask.Required } : field)]);
}

/// <param name="Required">Whether a record needs at least one.</param>
/// <param name="Most">How many a record can have.</param>
/// <param name="Added">Whether the form for a new record asks for them.</param>
/// <param name="Changed">Whether the form that changes a record asks for them, where the record has come with them.</param>
internal sealed record RowsView(string Name, string Label, IReadOnlyList<FieldView> Fields, bool Required, int Most, bool Added, bool Changed);

/// <param name="Added">Whether the form for a new record asks for it.</param>
/// <param name="Changed">Whether the form that changes a record asks for it, or that of a workflow, where the record has come with it.</param>
/// <param name="Multiline">Whether it is a text that can have more than one line.</param>
/// <param name="Min">The smallest whole number that it can be, or null when it is none.</param>
/// <param name="Max">The largest.</param>
/// <param name="Choices">In the order in which a form offers them, and none when it is no choice.</param>
/// <param name="To">The entity among whose records a form searches, or null when it is no reference.</param>
/// <param name="Begins">The record that the form for a new one begins with, or null when it begins with nothing.</param>
internal sealed record FieldView(
    string Name,
    string Label,
    FieldType Type,
    bool Added,
    bool Changed,
    bool Required,
    int? MaxLength,
    bool Multiline,
    long? Min,
    long? Max,
    IReadOnlyList<ChoiceView> Choices,
    string? To,
    FoundRecord? Begins)
{
    public static FieldView Of(Field field, string language, bool added, bool changed, FoundRecord? begins = null) => new(
        field.Name,
        field.Label[language],
        field.Type,
        added,
        changed,
        field.Required,
        field.MaxLength,
        field.Multiline,
        field.Min,
        field.Max,
        [.. field.Choices.Select(choice => new ChoiceView(choice.Name, choice.Label[language]))],
        field.To,
        begins);
}

internal sealed record ChoiceView(string Name, string Label);
