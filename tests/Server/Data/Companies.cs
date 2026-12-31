using Slipway.Model;

namespace Slipway.Tests.Server.Data;

/// <summary>An application with companies, whose fields a test chooses.</summary>
internal static class Companies
{
    public static readonly Field Code = new("code", Label, FieldType.Text, Required: true, Unique: true, MaxLength: 5);
    public static readonly Field Name = new("name", Label, FieldType.Text, Required: true, Unique: false, MaxLength: 10);
    public static readonly Field TaxCode = new("taxCode", Label, FieldType.Text, Required: false, Unique: true, MaxLength: 10);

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

    public static Dictionary<string, string?> Entered(params (string Field, string? Value)[] values) => values.ToDictionary(value => value.Field, value => value.Value);
}
