using System.Security.Cryptography;
using System.Text;
using Slipway.Model;
using Slipway.Model.Expressions;

namespace Slipway.Server.Data;

/// <summary>
/// The orders in which the records of an application can stand, and the indexes that hold them ready. A list gives one
/// page. With an index, PostgreSQL reads little more than it shows for the first pages, however many records there are.
/// For a later page it still reads past all that comes before.
/// </summary>
/// <param name="language">What PostgreSQL calls the order of texts.</param>
/// <param name="version">That of the library which knows the orders. Another one can put the same texts in another order.</param>
internal sealed class Orders(Application application, Sql sql, string language, string version)
{
    /// <summary>What a query calls the table that it is about.</summary>
    public const string Own = "own";

    /// <summary>What a query calls the table that a field refers to. Two fields can refer to the same one.</summary>
    public static string Joined(Field field) => $"\"to {field.Name}\"";

    /// <summary>
    /// The order of a list: by the field, and by the id where that says nothing. Records without a value come last in both
    /// directions.
    /// </summary>
    /// <returns>What a query reads for that, and by what it sorts.</returns>
    public (string From, string By) Of(string entity, Field field, bool descending)
    {
        var from = $"{sql.Table(entity)} {Own}";
        var own = $"{Own}.{Sql.Id}";
        if (field.To is not { } to)
        {
            return (from, Sorted([field], [.. KeysOf([field], Own), own], descending));
        }

        // Without the records that have no value, PostgreSQL can go through the others in their order and look up which
        // refer to each. Only a required field has none of those.
        var other = Joined(field);
        var shownBy = ShownBy(to);
        return ($"{from} {(field.Required ? "" : "LEFT ")}JOIN {sql.Table(to)} {other} ON {other}.{Sql.Id} = {Own}.{Sql.Column(field.Name)}",
            Sorted(field.Required ? shownBy : [field, .. shownBy], [.. KeysOf(shownBy, other), $"{other}.{Sql.Id}", own], descending));
    }

    /// <summary>The order of what people see of the records of an entity where others refer to them.</summary>
    public string OfShown(string entity) => Sorted(ShownBy(entity), [.. KeysOf(ShownBy(entity), Own), $"{Own}.{Sql.Id}"], descending: false);

    /// <summary>The indexes that the lists of the application need.</summary>
    public IEnumerable<OrderIndex> Indexes() => application.Entities
        .SelectMany(entity => entity.Value.SortedBy.Select(name => (Entity: entity.Key, Field: FieldOf(entity.Key, name))))
        .SelectMany(sorted => IndexesOf(sorted.Entity, sorted.Field))
        .Concat(application.Pages.Values.SelectMany(page => page.Content).OfType<Table>().SelectMany(IndexesOf))
        .Concat(application.Roles.Values.SelectMany(role => role.Records).SelectMany(grant => IndexesFor(grant.Entity, grant.Only)))
        .Concat(application.Entities.Where(entity => entity.Value.Members is not null).Select(entity => IndexOn(entity.Key, entity.Value.Members!.Person)))
        .Distinct();

    /// <summary>What belongs to a person is few beside all. It is found by the field that says so, and then sorted.</summary>
    private IEnumerable<OrderIndex> IndexesFor(string entity, Expression? only) =>
        (only?.Parts ?? []).Select(part => part.FoundBy).OfType<string>().Select(field => IndexOn(entity, field));

    private OrderIndex IndexOn(string entity, string field) => Index(entity, [Sql.Column(field), Sql.Id]);

    /// <summary>
    /// A table that shows only some records has an index with only those, in the order in which it opens. In another order
    /// they are read and sorted, which are few beside all. What is asked about the person is no part of the index, and
    /// looked at while reading. Where it says in which field the person has to be, that has an index of its own.
    /// </summary>
    private IEnumerable<OrderIndex> IndexesOf(Table table)
    {
        var parts = (table.Only?.Parts ?? []).Where(part => !part.NamesPerson).Select(part => SqlCondition.Of(part)).ToList();
        if (parts.Count > 0)
        {
            var first = FieldOf(table.Of, application.Entities[table.Of].SortedBy[0]);
            var keys = first.To is null && Field.FitInIndex([first]) ? Ordered([first], descending: false) : Sql.Id;
            yield return Index(table.Of, [keys], $" WHERE {string.Join(" AND ", parts)}");
        }

        foreach (var index in IndexesFor(table.Of, table.Only))
        {
            yield return index;
        }
    }

    private IEnumerable<OrderIndex> IndexesOf(string entity, Field field)
    {
        if (field.To is not { } to)
        {
            return IndexesOver(entity, [field]);
        }

        // Where some have no value, all of them are read and sorted.
        var others = field.Required ? IndexesOver(to, ShownBy(to)).ToList() : [];
        return others.Count == 0 ? others : others.Append(IndexOn(entity, field.Name));
    }

    private IEnumerable<OrderIndex> IndexesOver(string entity, List<Field> fields)
    {
        // An index that cannot take a text would let no record with it in.
        if (!Field.FitInIndex(fields))
        {
            yield break;
        }

        yield return Index(entity, [Ordered(fields, descending: false)]);
        if (!AlwaysThere(fields))
        {
            yield return Index(entity, [Ordered(fields, descending: true)]);
        }
    }

    /// <summary>The keys of an index that holds records in the order of these fields.</summary>
    private string Ordered(List<Field> fields, bool descending) => Sorted(fields, [.. KeysOf(fields).Select(key => $"({key})"), Sql.Id], descending);

    /// <param name="only">Which records it has, when that is not all.</param>
    private OrderIndex Index(string entity, IEnumerable<string> keys, string only = "")
    {
        var what = $"{sql.Table(entity)} ({string.Join(", ", keys)}){only}";
        return new OrderIndex($"{OrderIndex.Begin}{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{what} {version}")))[..OrderIndex.Digits]}", what);
    }

    /// <summary>
    /// Sorts by keys. PostgreSQL reads an index in both directions. Backwards, what has no value comes first, which makes no
    /// difference where there is always one. Otherwise this is another order, which needs an index of its own.
    /// </summary>
    private static string Sorted(List<Field> fields, IEnumerable<string> keys, bool descending)
    {
        var direction = !descending ? "ASC NULLS LAST" : AlwaysThere(fields) ? "DESC NULLS FIRST" : "DESC NULLS LAST";
        return string.Join(", ", keys.Select(key => $"{key} {direction}"));
    }

    private static bool AlwaysThere(List<Field> fields) => fields.All(field => field.Required);

    private List<Field> ShownBy(string entity) => [.. application.Entities[entity].ShownBy.Select(name => FieldOf(entity, name))];

    private Field FieldOf(string entity, string name) => application.Entities[entity].Fields.Single(field => field.Name == name);

    /// <summary>Texts as the language has them, whole numbers, dates and the numbers of records by size, and choices as the application lists them.</summary>
    /// <param name="table">What the query calls their table. An index needs no name for it.</param>
    private IEnumerable<string> KeysOf(IEnumerable<Field> fields, string? table = null) => fields.Select(field =>
    {
        var column = table is null ? Sql.Column(field.Name) : $"{table}.{Sql.Column(field.Name)}";
        return field.Type switch
        {
            FieldType.Text => $"{column} COLLATE \"{language}\"",
            FieldType.Integer or FieldType.Date => column,
            FieldType.Choice => $"array_position(ARRAY[{string.Join(", ", field.Choices.Select(choice => $"'{choice.Name}'"))}], {column})",
            FieldType.AutoNumber => $"{column} COLLATE {Counter.Order}",
            _ => throw new InvalidOperationException($"Nothing says the order of a field of type {field.Type}."),
        };
    });
}

/// <param name="Name">Says all of the index. One that changes gets another name, and is another index.</param>
/// <param name="What">The table, what it is sorted by, and which records it has when that is not all.</param>
internal sealed record OrderIndex(string Name, string What)
{
    public const string Begin = "order ";
    public const int Digits = 24;
}
