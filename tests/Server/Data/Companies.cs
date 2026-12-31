using Slipway.Model;
using Slipway.Server.Data;

namespace Slipway.Tests.Server.Data;

/// <summary>An application with companies, whose fields a test chooses.</summary>
internal static class Companies
{
    public static readonly Field Code = new("code", Label, FieldType.Text, Required: true, Unique: true, MaxLength: 5, Min: null, Max: null, Choices: []);
    public static readonly Field Name = new("name", Label, FieldType.Text, Required: true, Unique: false, MaxLength: 10, Min: null, Max: null, Choices: []);
    public static readonly Field TaxCode = new("taxCode", Label, FieldType.Text, Required: false, Unique: true, MaxLength: 10, Min: null, Max: null, Choices: []);

    public static readonly Field Direction = new("direction", Label, FieldType.Choice, Required: false, Unique: false, MaxLength: null, Min: null, Max: null, Choices: [new("import", Label), new("export", Label)]);
    public static readonly Field Days = new("days", Label, FieldType.Integer, Required: false, Unique: false, MaxLength: null, Min: 1, Max: 3650, Choices: []);

    private static readonly Guid _somebody = Guid.NewGuid();

    private static Dictionary<string, string> Label => new() { ["en"] = "Label" };

    /// <summary>Where the records of an entity lie, for a test that reaches around Slipway.</summary>
    public static string Table(string entity) => $"\"app-companies\".\"{entity}\"";

    public static Application With(params Field[] fields) => new(
        "companies",
        ["en"],
        new Dictionary<string, Entity> { ["company"] = new(Label, fields) },
        new Dictionary<string, Page>(),
        new Dictionary<string, Role>
        {
            ["reader"] = new([new Grant("company", [RecordAction.Read])]),
            ["writer"] = new([new Grant("company", [RecordAction.Create]), new Grant("company", [RecordAction.Update])]),
        },
        new Dictionary<string, Site>());

    /// <summary>Always the same person, whose name is Somebody, with these roles.</summary>
    public static Person Person(params string[] roles) => new(_somebody, "Somebody", roles);

    /// <summary>Lets a database know that person, as signing in does.</summary>
    public static Task MeetAsync(string database) =>
        Postgres.RunAsync(database, $"INSERT INTO slipway.person VALUES ('{_somebody}', 'issuer', '1', 'Somebody') ON CONFLICT DO NOTHING");

    public static Dictionary<string, string?> Entered(params (string Field, string? Value)[] values) => values.ToDictionary(value => value.Field, value => value.Value);
}
