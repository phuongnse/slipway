namespace Slipway.Server.Data;

/// <summary>
/// How the records of an application lie in PostgreSQL: a schema for the application, in it a table for each entity and
/// for each kind of its rows, and a column for each field.
/// </summary>
internal sealed class Sql(string application)
{
    // No field can be called like these, since its name begins with a letter.
    public const string Id = "_id";
    public const string Version = "_version";

    // Only rows have these two: the record that a row belongs to, and its place among the others.
    public const string Record = "_record";
    public const string Position = "_position";

    // The names in an application have only letters, digits and "-", so none of them can end the quotes. With "app-"
    // before it, an application cannot take the name of a schema that is there for something else.
    public string Schema => $"\"app-{application}\"";

    public static string Column(string field) => $"\"{field}\"";

    /// <summary>What the table of rows is called. An entity has no dot in its name, so none has that of another.</summary>
    public static string RowsOf(string entity, string rows) => $"{entity}.{rows}";

    /// <param name="name">The name of an entity, or what <see cref="RowsOf"/> gives.</param>
    public string Table(string name) => $"{Schema}.\"{name}\"";
}
