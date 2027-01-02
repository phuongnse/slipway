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

    /// <summary>Makes the tables fit an application that no release has, since these tests are about what comes after one.</summary>
    public static async Task<Records> FitAsync(this Database database, Application application, CancellationToken cancel = default) =>
        (await database.FitAsync(application.Name, _ => application, cancel)).Records;

    public static People PeopleOf(this Database database, Application application) => database.PeopleOf(application, default);

    /// <summary>Where the records of an entity lie, for a test that reaches around Slipway.</summary>
    public static string Table(string entity) => $"\"app-companies\".\"{entity}\"";

    /// <summary>Its lists can be sorted by every field, and open in the order of the first.</summary>
    public static Application With(params Field[] fields) => new(
        "companies",
        ["en"],
        TimeZoneInfo.Utc,
        new Dictionary<string, Entity> { ["company"] = new(Label, fields, [], [.. fields.Select(field => field.Name)], [], null) },
        new Dictionary<string, Workflow>(),
        new Dictionary<string, Page>(),
        new Dictionary<string, Role>
        {
            ["reader"] = new([new Grant("company", [RecordAction.Read])], []),
            ["writer"] = new([new Grant("company", [RecordAction.Create]), new Grant("company", [RecordAction.Update])], []),
        },
        new Dictionary<string, SignIn>(),
        new Dictionary<string, Site>());

    /// <summary>The same with permits beside the companies, which are shown by some of their fields.</summary>
    public static Application WithPermits(Field[] company, string[] shownBy, params Field[] permit)
    {
        var application = With(company);
        return application with
        {
            Entities = new Dictionary<string, Entity> { ["company"] = application.Entities["company"] with { ShownBy = shownBy }, ["permit"] = With(permit).Entities["company"] },
            Roles = application.Roles.ToDictionary(role => role.Key, role => new Role([.. role.Value.Records, .. role.Value.Records.Select(grant => grant with { Entity = "permit" })], [])),
        };
    }

    /// <summary>The same with lists of companies that can be sorted by these fields only.</summary>
    public static Application SortedBy(Application application, params string[] fields) => application with
    {
        Entities = application.Entities.ToDictionary(entity => entity.Key, entity => entity.Key == "company" ? entity.Value with { SortedBy = fields } : entity.Value),
    };

    public static Field To(string name, string entity) => new(name, Label, FieldType.Reference, Required: false, Unique: false, MaxLength: null, Min: null, Max: null, Choices: [], To: entity);

    /// <summary>A kind of rows of which a record needs at least one.</summary>
    public static RowKind Rows(string name, params Field[] fields) => new(name, Label, fields, Required: true);

    public static Field Number(string format) =>
        new("number", Label, FieldType.AutoNumber, Required: false, Unique: true, MaxLength: 500, Min: null, Max: null, Choices: [], Format: NumberFormat.Parse(format));

    /// <summary>Always the same person, whose name is Somebody, with these roles.</summary>
    public static Person Person(params string[] roles) => new(_somebody, "Somebody", roles);

    /// <summary>Lets a database know that person, as signing in does.</summary>
    public static Task MeetAsync(string database) =>
        Postgres.RunAsync(database, $"INSERT INTO slipway.person VALUES ('{_somebody}', 'issuer', '1', 'Somebody') ON CONFLICT DO NOTHING");

    public static Dictionary<string, string?> Entered(params (string Field, string? Value)[] values) => values.ToDictionary(value => value.Field, value => value.Value);

    /// <summary>The same for a record that is to be written, without rows.</summary>
    public static EnteredRecord Record(params (string Field, string? Value)[] values) => new(Entered(values), new Dictionary<string, IReadOnlyList<EnteredRow>>());
}
