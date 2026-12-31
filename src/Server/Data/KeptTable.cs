using Slipway.Model;

namespace Slipway.Server.Data;

/// <summary>A table that an application needs: the one of an entity, or the one of a kind of its rows.</summary>
/// <param name="Fields">Each has a column.</param>
/// <param name="Entity">Whose file describes it.</param>
/// <param name="Place">Where in that file, as a JSON Pointer. Nothing for the entity itself.</param>
internal sealed record KeptTable(string Name, IReadOnlyList<Field> Fields, string Entity, string Place)
{
    /// <summary>All that an application needs. An entity stands before its rows, whose table refers to its own.</summary>
    public static IEnumerable<KeptTable> Of(Application application) => application.Entities.SelectMany(entity => entity.Value.Rows.Index()
        .Select(rows => new KeptTable(Sql.RowsOf(entity.Key, rows.Item.Name), rows.Item.Fields, entity.Key, $"/rows/{rows.Index}"))
        .Prepend(new KeptTable(entity.Key, entity.Value.Fields, entity.Key, "")));

    public bool IsOfRows => Place.Length > 0;
}
