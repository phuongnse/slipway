using System.Security.Cryptography;
using System.Text;
using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>
/// The orders in which the records of an application can stand, and the indexes that hold them ready. A list gives one
/// page, and with an index PostgreSQL reads little more than that, however many records there are.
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
        .SelectMany(sorted => IndexesOf(sorted.Entity, sorted.Field)).Distinct();

    private IEnumerable<OrderIndex> IndexesOf(string entity, Field field)
    {
        if (field.To is not { } to)
        {
            return IndexesOver(entity, [field]);
        }

        // Where some have no value, all of them are read and sorted.
        var others = field.Required ? IndexesOver(to, ShownBy(to)).ToList() : [];
        return others.Count == 0 ? others : others.Append(Index(entity, [Sql.Column(field.Name), Sql.Id]));
    }

    private IEnumerable<OrderIndex> IndexesOver(string entity, List<Field> fields)
    {
        // An index that cannot take a text would let no record with it in.
        if (fields.Any(field => field is { Type: FieldType.Text, MaxLength: null }) || fields.Sum(field => field.MaxLength ?? 0) > Field.LongestInIndex)
        {
            yield break;
        }

        string[] keys = [.. KeysOf(fields).Select(key => $"({key})"), Sql.Id];
        yield return Index(entity, [Sorted(fields, keys, descending: false)]);
        if (!AlwaysThere(fields))
        {
            yield return Index(entity, [Sorted(fields, keys, descending: true)]);
        }
    }

    private OrderIndex Index(string entity, IEnumerable<string> keys)
    {
        var what = $"{sql.Table(entity)} ({string.Join(", ", keys)})";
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

    /// <summary>Texts as the language has them, whole numbers and the numbers of records by size, and choices as the application lists them.</summary>
    /// <param name="table">What the query calls their table. An index needs no name for it.</param>
    private IEnumerable<string> KeysOf(IEnumerable<Field> fields, string? table = null) => fields.Select(field =>
    {
        var column = table is null ? Sql.Column(field.Name) : $"{table}.{Sql.Column(field.Name)}";
        return field.Type switch
        {
            FieldType.Text => $"{column} COLLATE \"{language}\"",
            FieldType.Integer => column,
            FieldType.Choice => $"array_position(ARRAY[{string.Join(", ", field.Choices.Select(choice => $"'{choice.Name}'"))}], {column})",
            FieldType.AutoNumber => $"{column} COLLATE {Counter.Order}",
            _ => throw new InvalidOperationException($"Nothing says the order of a field of type {field.Type}."),
        };
    });
}

/// <param name="Name">Says all of the index. One that changes gets another name, and is another index.</param>
/// <param name="What">The table and what it is sorted by.</param>
internal sealed record OrderIndex(string Name, string What)
{
    public const string Begin = "order ";
    public const int Digits = 24;
}
