namespace Slipway.Server.Data;

/// <summary>How the records of an application lie in PostgreSQL: a table for each entity, a column for each field.</summary>
internal static class Sql
{
    /// <summary>The schema of the tables. Nothing else is in it.</summary>
    public const string Schema = "records";

    // No field can be called like these two, since its name begins with a letter.
    public const string Id = "_id";
    public const string Version = "_version";

    // The names in an application have only letters, digits and "-", so none of them can end the quotes.
    public static string Column(string field) => $"\"{field}\"";

    public static string Table(string entity) => $"{Schema}.\"{entity}\"";
}
