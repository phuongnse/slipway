using System.Diagnostics.CodeAnalysis;

namespace Slipway.Model;

/// <summary>What the files of an application say. Each file is found under its name.</summary>
/// <param name="Name">What tells it from other applications, for good: its records are kept under this name.</param>
/// <param name="Languages">The languages of its labels. Lists are in the order of the first.</param>
public sealed record Application(
    string Name,
    IReadOnlyList<string> Languages,
    IReadOnlyDictionary<string, Entity> Entities,
    IReadOnlyDictionary<string, Page> Pages,
    IReadOnlyDictionary<string, Role> Roles,
    IReadOnlyDictionary<string, Site> Sites)
{
    /// <summary>Whether one of the roles lets somebody do something with the records of an entity. A role that the application does not have grants nothing.</summary>
    public bool May(IEnumerable<string> roles, RecordAction action, string entity) =>
        roles.Any(name => Roles.TryGetValue(name, out var role) && role.Records.Any(grant => grant.Entity == entity && grant.May.Contains(action)));
}

/// <summary>A kind of record. A label has one text for each language of the application.</summary>
public sealed record Entity(IReadOnlyDictionary<string, string> Label, IReadOnlyList<Field> Fields);

/// <param name="MaxLength">How many characters a text may have, or null when that is not limited.</param>
/// <param name="Min">The smallest whole number that it can be. Only a field for one has this and the next, and it always has both.</param>
/// <param name="Max">The largest.</param>
/// <param name="Choices">What can be chosen, in the order in which people see it. Only a field of that type has any.</param>
public sealed record Field(
    string Name,
    IReadOnlyDictionary<string, string> Label,
    FieldType Type,
    bool Required,
    bool Unique,
    int? MaxLength,
    long? Min,
    long? Max,
    IReadOnlyList<Choice> Choices);

/// <param name="Name">What records keep, for good. People see the label.</param>
public sealed record Choice(string Name, IReadOnlyDictionary<string, string> Label);

[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "These are the names in the files.")]
public enum FieldType
{
    Text,
    Integer,
    Choice,
}

/// <summary>What is on a page, the most important first. It never says where something stands.</summary>
public sealed record Page(IReadOnlyDictionary<string, string> Label, IReadOnlyList<Table> Content);

/// <summary>The records of an entity, and what can be done with them there.</summary>
public sealed record Table(string Of, IReadOnlyList<RecordAction> Actions);

/// <summary>Pages that belong together, in the order of the menu, and how they look. Whoever can use something on one of them can open it.</summary>
/// <param name="Theme">What is its own in how it looks, or null when it looks as Slipway does by default.</param>
public sealed record Site(IReadOnlyDictionary<string, string> Label, IReadOnlyList<string> Pages, Theme? Theme);

/// <summary>How a site looks, in words that hold whatever it is drawn with.</summary>
/// <param name="Color">The main colour, such as #453b8f. White and it can be read on each other.</param>
public sealed record Theme(string Color);

/// <summary>What the people with a role may do. What nothing grants is refused.</summary>
public sealed record Role(IReadOnlyList<Grant> Records);

public sealed record Grant(string Entity, IReadOnlyList<RecordAction> May);

public enum RecordAction
{
    Read,
    Create,
    Update,
}
