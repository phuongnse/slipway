using System.Diagnostics.CodeAnalysis;
using Slipway.Model.Expressions;

namespace Slipway.Model;

/// <summary>What the files of an application say. Each file is found under its name.</summary>
/// <param name="Name">What tells it from other applications, for good: its records are kept under this name.</param>
/// <param name="Languages">The languages of its labels. Lists are in the order of the first.</param>
/// <param name="TimeZone">Where it is used. It decides which day a moment belongs to.</param>
public sealed record Application(
    string Name,
    IReadOnlyList<string> Languages,
    TimeZoneInfo TimeZone,
    IReadOnlyDictionary<string, Entity> Entities,
    IReadOnlyDictionary<string, Workflow> Workflows,
    IReadOnlyDictionary<string, Page> Pages,
    IReadOnlyDictionary<string, Role> Roles,
    IReadOnlyDictionary<string, SignIn> SignIns,
    IReadOnlyDictionary<string, Site> Sites)
{
    /// <summary>Whether one of the roles lets somebody do something with the records of an entity. A role that the application does not have grants nothing.</summary>
    public bool May(IEnumerable<string> roles, RecordAction action, string entity) => GrantsOf(roles, action, entity).Count > 0;

    /// <summary>All that lets somebody do something with the records of an entity. One of them is enough for a record.</summary>
    /// <param name="workflow">When it is for running this one, only the roles count that may run it. So two roles never add up to more than each allows.</param>
    public IReadOnlyList<Grant> GrantsOf(IEnumerable<string> roles, RecordAction action, string entity, string? workflow = null)
    {
        var grants = roles.Select(Roles.GetValueOrDefault).OfType<Role>().Where(role => workflow is null || role.Workflows.Contains(workflow))
            .SelectMany(role => role.Records).Where(grant => grant.Entity == entity && grant.May.Contains(action)).ToList();
        return grants.Find(grant => grant.IsWhole) is { } whole ? [whole] : grants;
    }

    /// <summary>The entity whose records tell who belongs to those of another one, or null when none does.</summary>
    public string? MembersOf(string entity) =>
        Entities.FirstOrDefault(other => other.Value.Members is { } members && other.Value.Fields.Any(field => field.Name == members.Of && field.To == entity)).Key;

    /// <summary>Whether one of the roles lets somebody run a workflow. Whether a record is ready for it, its condition says.</summary>
    public bool MayRun(IEnumerable<string> roles, string workflow) =>
        roles.Any(name => Roles.TryGetValue(name, out var role) && role.Workflows.Contains(workflow));

    /// <summary>The day that it is at a moment where the application is used.</summary>
    public DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TimeZone).DateTime);

    /// <summary>What can be done with the records of a table: there, or on the page that it opens.</summary>
    public IReadOnlyList<RecordAction> ActionsOf(Table table) => table.Opens is { } page ? Pages[page].Content[0].Actions : table.Actions;

    /// <summary>The pages of single records that the tables of a site open. They are no part of its menu.</summary>
    public IEnumerable<string> OpenedFrom(Site site) =>
        site.Pages.SelectMany(name => Pages[name].Content).OfType<Table>().Select(table => table.Opens).OfType<string>().Distinct();
}

/// <summary>A kind of record. A label has one text for each language of the application.</summary>
/// <param name="ShownBy">
/// The fields by which people know one of its records, where another refers to it and as the title of its page. None when
/// neither is so.
/// </param>
/// <param name="SortedBy">The fields by which its records can be listed in order. A list opens in that of the first.</param>
/// <param name="Rows">The parts of a record that repeat, such as the products of an order.</param>
/// <param name="UpdateWhen">The condition under which a record can be updated, or null when it always can. A workflow has one of its own.</param>
public sealed record Entity(
    IReadOnlyDictionary<string, string> Label,
    IReadOnlyList<Field> Fields,
    IReadOnlyList<string> ShownBy,
    IReadOnlyList<string> SortedBy,
    IReadOnlyList<RowKind> Rows,
    Expression? UpdateWhen)
{
    /// <summary>What its records tell about who belongs to what, or null when they tell nothing of that.</summary>
    public Members? Members { get; init; }
}

/// <summary>Says that each record of an entity lets somebody belong to another record, such as a person to a company.</summary>
/// <param name="Person">The field with the person.</param>
/// <param name="Of">The field with what they belong to.</param>
/// <param name="Only">The condition under which a record counts, or null when each does.</param>
public sealed record Members(string Person, string Of, Expression? Only);

/// <summary>
/// A kind of rows that each record of an entity has. They belong to their record: whoever may see or change that may do
/// so with them, they are saved together with it, and nothing else refers to one.
/// </summary>
/// <param name="Name">No field and no other rows of the entity have it.</param>
/// <param name="Fields">Slipway gives none of them itself. One that is unique has each value once within a record.</param>
/// <param name="Required">Whether a record needs at least one.</param>
public sealed record RowKind(string Name, IReadOnlyDictionary<string, string> Label, IReadOnlyList<Field> Fields, bool Required);

/// <param name="MaxLength">How many characters a text may have, or null when that is not limited.</param>
/// <param name="Min">The smallest whole number that it can be. Only a field for one has this and the next, and it always has both.</param>
/// <param name="Max">The largest.</param>
/// <param name="Choices">What can be chosen, in the order in which people see it. Only a field of that type has any.</param>
/// <param name="To">The entity whose records it refers to. Only a reference has this.</param>
/// <param name="Format">How its numbers look. Only a field whose numbers Slipway gives has this.</param>
/// <param name="Multiline">Whether a text can have more than one line.</param>
/// <param name="WorkflowOnly">Whether only workflows give it a value, and nobody who adds or updates a record.</param>
/// <param name="Default">The choice that a new record begins with, or null when it begins with none. Only a field for workflows has this.</param>
public sealed record Field(
    string Name,
    IReadOnlyDictionary<string, string> Label,
    FieldType Type,
    bool Required,
    bool Unique,
    int? MaxLength,
    long? Min,
    long? Max,
    IReadOnlyList<Choice> Choices,
    string? To = null,
    NumberFormat? Format = null,
    bool Multiline = false,
    bool WorkflowOnly = false,
    string? Default = null)
{
    /// <summary>
    /// How long the texts can be that PostgreSQL is to find or to sort without reading all of them. It keeps them in an
    /// index, where an entry has at most some 2,700 bytes.
    /// </summary>
    public const int LongestInIndex = 500;

    /// <summary>Whether one entry of an index takes the values of all these fields, whatever they are.</summary>
    public static bool FitInIndex(IEnumerable<Field> fields) => fields
        .Where(field => field.Type is FieldType.Text or FieldType.AutoNumber)
        .Sum(field => (long?)field.MaxLength ?? LongestInIndex + 1) <= LongestInIndex;

    /// <summary>Whether people enter it when they add or update a record.</summary>
    public bool IsEntered => Type != FieldType.AutoNumber && !WorkflowOnly;
}

/// <param name="Name">What records keep, for good. People see the label.</param>
public sealed record Choice(string Name, IReadOnlyDictionary<string, string> Label);

[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "These are the names in the files.")]
public enum FieldType
{
    Text,
    Integer,
    Choice,

    /// <summary>Another record.</summary>
    Reference,

    /// <summary>A text such as D-2026-0001, which Slipway gives to each new record. Records that are older than the field have none.</summary>
    AutoNumber,

    /// <summary>Somebody who has signed in, whatever they are called. Only a workflow writes one.</summary>
    Person,

    /// <summary>A day, without a time. Only a workflow writes one.</summary>
    Date,
}

/// <summary>
/// A step that a record takes, such as being refused. It asks for some fields, writes others by itself, can create other
/// records, and is done as a whole or not at all. Where a record stands its fields say, so nothing waits between two steps.
/// </summary>
/// <param name="Label">What people do with it, as it stands on a button.</param>
/// <param name="Record">The entity whose records take it.</param>
/// <param name="Requires">The condition under which a record can take it.</param>
/// <param name="Asks">What somebody enters for it.</param>
/// <param name="Writes">What it writes in each field. All of it, and of what it creates, is worked out from the record as it was before.</param>
public sealed record Workflow(
    IReadOnlyDictionary<string, string> Label, string Record, Expression Requires, IReadOnlyList<Ask> Asks, IReadOnlyDictionary<string, Expression> Writes, IReadOnlyList<Creation> Creates);

/// <param name="Required">Whether it has to be entered here, also where a record can do without.</param>
public sealed record Ask(string Field, bool Required);

/// <summary>A record that a workflow creates, whether or not somebody could add one by hand.</summary>
/// <param name="Values">What it has in each field. One that is not in it is empty, or as a new record begins.</param>
/// <param name="Rows">What it has of each kind of rows. It has none of a kind that is not in it.</param>
public sealed record Creation(string Entity, IReadOnlyDictionary<string, Expression> Values, IReadOnlyDictionary<string, RowsFrom> Rows);

/// <summary>Rows that are made from those of the record that the workflow runs on, one from each and in their order.</summary>
/// <param name="Each">The kind of rows that they are made from.</param>
/// <param name="Values">What one has in each field. The fields that these name are those of the row that it is made from.</param>
public sealed record RowsFrom(string Each, IReadOnlyDictionary<string, Expression> Values);

/// <summary>What is on a page, the most important first. It never says where something stands.</summary>
public sealed record Page(IReadOnlyDictionary<string, string> Label, IReadOnlyList<Part> Content);

/// <param name="Of">The entity whose records it shows.</param>
/// <param name="Actions">What can be done with them there.</param>
public abstract record Part(string Of, IReadOnlyList<RecordAction> Actions);

/// <summary>The records of an entity.</summary>
/// <param name="Opens">The page on which one of them is shown, added and changed, or null when there is none. With one, the table has no actions of its own.</param>
/// <param name="Fields">Those that have a column, in the order of the columns.</param>
/// <param name="Only">
/// The condition for a record to be in the table, or null when all are. It spares people what does not matter to them
/// there, and protects nothing. That is for the roles to do.
/// </param>
public sealed record Table(string Of, IReadOnlyList<RecordAction> Actions, string? Opens, IReadOnlyList<string> Fields, Expression? Only = null) : Part(Of, Actions);

/// <summary>One record with all its rows. It is alone on its page, which a table opens and no menu has.</summary>
/// <param name="Workflows">Those that can be run there, in the order of their buttons.</param>
public sealed record SingleRecord(string Of, IReadOnlyList<RecordAction> Actions, IReadOnlyList<string> Workflows) : Part(Of, Actions);

/// <summary>Pages that belong together, in the order of the menu, and how they look. Whoever can use something on one of them can open it.</summary>
/// <param name="SignIn">The sign-in through which people come to it. It knows nobody who has come only through another.</param>
/// <param name="Theme">What is its own in how it looks, or null when it looks as Slipway does by default.</param>
public sealed record Site(IReadOnlyDictionary<string, string> Label, string SignIn, IReadOnlyList<string> Pages, Theme? Theme);

/// <summary>
/// A way for people to sign in, such as with the accounts of a company. Where that is differs from one installation to
/// the next, so the settings of the server say it under the same name, and no file of an application has a secret.
/// </summary>
/// <param name="BelongsTo">To which record whoever comes through it belongs, or null when it says nothing of that.</param>
/// <param name="Role">The role that whoever comes through it has as long as that record is there, or null when it gives none.</param>
public sealed record SignIn(IReadOnlyDictionary<string, string> Label, BelongsTo? BelongsTo = null, string? Role = null);

/// <summary>Says to which record somebody belongs, such as to a company whose code the sign-in knows.</summary>
/// <param name="Field">The field that has the code. No two records have the same.</param>
public sealed record BelongsTo(string Entity, string Field);

/// <summary>How a site looks, in words that hold whatever it is drawn with.</summary>
/// <param name="Color">The main colour, such as #453b8f. White and it can be read on each other.</param>
public sealed record Theme(string Color);

/// <summary>What the people with a role may do. What nothing grants is refused.</summary>
/// <param name="Workflows">Those that they may run. That is no right to update the records.</param>
public sealed record Role(IReadOnlyList<Grant> Records, IReadOnlyList<string> Workflows);

/// <param name="Only">The condition for a record to be one of those that it is about, or null when all are. Any other is as if it were not there.</param>
/// <param name="Fields">The fields and the kinds of rows that it is about, or null when that is all of them. Also with those that the entity gets later.</param>
public sealed record Grant(string Entity, IReadOnlyList<RecordAction> May, Expression? Only = null, IReadOnlyList<string>? Fields = null)
{
    public bool IsWhole => Only is null && Fields is null;

    /// <param name="name">That of a field or of a kind of rows.</param>
    public bool IsAbout(string name) => Fields?.Contains(name) != false;
}

public enum RecordAction
{
    Read,
    Create,
    Update,
}
