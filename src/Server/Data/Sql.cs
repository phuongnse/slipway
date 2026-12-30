namespace Slipway.Server.Data;

/// <summary>
/// How the records of an application lie in PostgreSQL: a schema for the application, in it a table for each entity,
/// and a column for each field.
/// </summary>
internal sealed class Sql(string application)
{
    // No field can be called like these two, since its name begins with a letter.
    public const string Id = "_id";
    public const string Version = "_version";

    // The names in an application have only letters, digits and "-", so none of them can end the quotes. With "app-"
    // before it, an application cannot take the name of a schema that is there for something else.
    public string Schema => $"\"app-{application}\"";

    public static string Column(string field) => $"\"{field}\"";

    public string Table(string entity) => $"{Schema}.\"{entity}\"";
}
