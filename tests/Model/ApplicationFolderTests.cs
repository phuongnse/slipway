using System.Text;
using Slipway.Model;

namespace Slipway.Tests.Model;

public sealed class ApplicationFolderTests : IDisposable
{
    private const string Company = "entities/company.json";
    private const string Companies = "pages/companies.json";
    private const string Officer = "roles/officer.json";
    private const string Office = "sites/office.json";
    private const string Staff = "sign-ins/staff.json";
    private const string Label = """ "label": { "vi": "Tên", "en": "Name" } """;

    private static readonly Dictionary<string, string> _files = new()
    {
        ["application.json"] = """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""",
        [Company] = Entity($$"""{ "name": "code", {{Label}}, "type": "text" }"""),
        [Companies] = $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company" }] }""",
        [Officer] = """{ "records": [{ "entity": "company", "may": ["read"] }] }""",
        [Staff] = $$"""{ {{Label}} }""",
        [Office] = Site("[\"companies\"]", "#453b8f"),
    };

    private readonly string _folder = Directory.CreateTempSubdirectory("slipway-").FullName;

    /// <summary>A file, what it says instead, and the one problem that comes of it with its place.</summary>
    public static TheoryData<string, string, ProblemCode, string> Mistakes => new()
    {
        { "pages/companies.json", """{ "label": { "vi": "A", "en": "A" }, "content": [{ "show": "table", "of": "company", "only": "colour == 'red'" }] }""", ProblemCode.Unknown, "/content/0/only" },
        { "pages/companies.json", """{ "label": { "vi": "A", "en": "A" }, "content": [{ "show": "table", "of": "company", "only": "code" }] }""", ProblemCode.Value, "/content/0/only" },
        { "pages/companies.json", """{ "label": { "vi": "A", "en": "A" }, "content": [{ "show": "table", "of": "company", "only": "code != 'A'", "actions": ["create", "update"] }] }""", ProblemCode.Value, "/content/0" },
        { "application.json", """{ "name": "permits", "languages": [], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Value, "/languages" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en", "vi"], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Twice, "/languages/2" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "english"], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Value, "/languages/1" },
        { "application.json", """{ "name": "permits", "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Missing, "" },
        { "application.json", """{ "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Missing, "" },
        { "application.json", """{ "name": "Trade permits", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Value, "/name" },
        { "application.json", $$"""{ "name": "{{new string('a', 41)}}", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Value, "/name" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh", "language": "vi" }""", ProblemCode.Unknown, "/language" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh", }""", ProblemCode.Json, "" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh" }""", ProblemCode.Twice, "/languages" },
        { "application.json", "[]", ProblemCode.Value, "" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"] }""", ProblemCode.Missing, "" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "Asia/Atlantis" }""", ProblemCode.Value, "/timeZone" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "SE Asia Standard Time" }""", ProblemCode.Value, "/timeZone" },
        { Company, $$"""{ {{Label}}, "fields": [] }""", ProblemCode.Value, "/fields" },
        { Company, """{ "label": { "vi": "Tên" }, "fields": [{ "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text" }] }""", ProblemCode.Missing, "/label" },
        { Company, Entity("""{ "name": "code", "label": { "vi": "Mã", "en": "Code", "de": "Nummer" }, "type": "text" }"""), ProblemCode.Unknown, "/fields/0/label/de" },
        { Company, Entity("""{ "name": "code", "label": { "vi": " ", "en": "Code" }, "type": "text" }"""), ProblemCode.Value, "/fields/0/label/vi" },
        { Company, Entity("""{ "name": "code", "label": { "vi": "\ud800", "en": "Code" }, "type": "text" }"""), ProblemCode.Json, "/fields/0/label/vi" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "\ud800" }"""), ProblemCode.Json, "/fields/0/type" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "\ud800": 1 }"""), ProblemCode.Json, "/fields/0" },
        { Company, Entity($$"""{ {{Label}}, "type": "text" }"""), ProblemCode.Missing, "/fields/0" },
        { Company, Entity($$"""{ "name": "Tax code", {{Label}}, "type": "text" }"""), ProblemCode.Value, "/fields/0/name" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text" }, { "name": "code", {{Label}}, "type": "text" }"""), ProblemCode.Twice, "/fields/1/name" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "txt" }"""), ProblemCode.Value, "/fields/0/type" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "required": "yes" }"""), ProblemCode.Value, "/fields/0/required" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "unique": 1 }"""), ProblemCode.Value, "/fields/0/unique" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "maxLength": 0 }"""), ProblemCode.Value, "/fields/0/maxLength" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "a/b~c": 1 }"""), ProblemCode.Unknown, "/fields/0/a~1b~0c" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "max": 5 }"""), ProblemCode.Missing, "/fields/0" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": 5 }"""), ProblemCode.Missing, "/fields/0" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": 5, "max": 4 }"""), ProblemCode.Value, "/fields/0" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": 1.5, "max": 4 }"""), ProblemCode.Value, "/fields/0/min" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": "1", "max": 4 }"""), ProblemCode.Value, "/fields/0/min" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": 1, "max": 9007199254740992 }"""), ProblemCode.Value, "/fields/0/max" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": -9007199254740992, "max": 1 }"""), ProblemCode.Value, "/fields/0/min" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "integer", "min": 1, "max": 4, "maxLength": 2 }"""), ProblemCode.Unknown, "/fields/0/maxLength" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "min": 1 }"""), ProblemCode.Unknown, "/fields/0/min" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "choices": [] }"""), ProblemCode.Unknown, "/fields/0/choices" },
        { Company, Entity($$"""{ "name": "days", {{Label}}, "type": "int", "min": 1, "max": 4 }"""), ProblemCode.Value, "/fields/0/type" },
        { Company, Entity($$"""{ "name": "direction", {{Label}}, "type": "choice" }"""), ProblemCode.Missing, "/fields/0" },
        { Company, Entity($$"""{ "name": "direction", {{Label}}, "type": "choice", "choices": [] }"""), ProblemCode.Value, "/fields/0/choices" },
        { Company, Entity($$"""{ "name": "direction", {{Label}}, "type": "choice", "choices": [{ "name": "import" }] }"""), ProblemCode.Missing, "/fields/0/choices/0" },
        { Company, Entity($$"""{ "name": "direction", {{Label}}, "type": "choice", "choices": [{ "name": "to import", {{Label}} }] }"""), ProblemCode.Value, "/fields/0/choices/0/name" },
        { Company, Entity($$"""{ "name": "direction", {{Label}}, "type": "choice", "choices": [{ "name": "import", {{Label}} }, { "name": "import", {{Label}} }] }"""), ProblemCode.Twice, "/fields/0/choices/1/name" },
        { Company, Entity($$"""{ "name": "direction", {{Label}}, "type": "choice", "choices": [{ "name": "import", "label": { "vi": "Nhập" } }] }"""), ProblemCode.Missing, "/fields/0/choices/0/label" },
        { Company, Entity($$"""{ "name": "parent", {{Label}}, "type": "reference" }"""), ProblemCode.Missing, "/fields/0" },
        { Company, Entity($$"""{ "name": "parent", {{Label}}, "type": "reference", "to": "person" }"""), ProblemCode.Unknown, "/fields/0/to" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "to": "company" }"""), ProblemCode.Unknown, "/fields/0/to" },
        // Another record refers to these, and nothing says how to show them.
        { Company, Entity($$"""{ "name": "parent", {{Label}}, "type": "reference", "to": "company" }"""), ProblemCode.Missing, "" },
        { Company, ShownBy("[\"name\"]"), ProblemCode.Unknown, "/shownBy/0" },
        { Company, ShownBy("[\"days\"]"), ProblemCode.Unknown, "/shownBy/0" },
        { Company, ShownBy("[\"code\", \"code\"]"), ProblemCode.Twice, "/shownBy/1" },
        { Company, ShownBy("[\"note\"]"), ProblemCode.Value, "/shownBy" },
        { Company, ShownBy("[]"), ProblemCode.Value, "/shownBy" },
        { Company, SortedBy("[\"colour\"]"), ProblemCode.Unknown, "/sortedBy/0" },
        { Company, SortedBy("[\"code\", \"code\"]"), ProblemCode.Twice, "/sortedBy/1" },
        { Company, SortedBy("[\"code\", \"note\"]"), ProblemCode.Value, "/sortedBy/1" },
        { Company, SortedBy("[\"story\"]"), ProblemCode.Value, "/sortedBy/0" },
        { Company, SortedBy("[]"), ProblemCode.Value, "/sortedBy" },
        // What is wrong with the field itself is not told a second time where it is named.
        { Company, $$"""{ {{Label}}, "sortedBy": ["days"], "fields": [{ "name": "days", {{Label}}, "type": "int" }] }""", ProblemCode.Value, "/fields/0/type" },
        { Company, Entity($$"""{ "name": "number", {{Label}}, "type": "autoNumber" }"""), ProblemCode.Missing, "/fields/0" },
        { Company, Entity($$"""{ "name": "number", {{Label}}, "type": "autoNumber", "format": "D-{month}-{0000}" }"""), ProblemCode.Value, "/fields/0/format" },
        { Company, Entity($$"""{ "name": "number", {{Label}}, "type": "autoNumber", "format": "D-{0}", "required": true }"""), ProblemCode.Unknown, "/fields/0/required" },
        { Company, Entity($$"""{ "name": "number", {{Label}}, "type": "autoNumber", "format": "D-{0}", "unique": true }"""), ProblemCode.Unknown, "/fields/0/unique" },
        { Company, Entity($$"""{ "name": "number", {{Label}}, "type": "autoNumber", "format": "D-{0}", "maxLength": 9 }"""), ProblemCode.Unknown, "/fields/0/maxLength" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "format": "D-{0}" }"""), ProblemCode.Unknown, "/fields/0/format" },
        { Company, WithRows("[]"), ProblemCode.Value, "/rows" },
        { Company, WithRows($$"""[{ {{Label}}, "fields": [{{Days}}] }]"""), ProblemCode.Missing, "/rows/0" },
        { Company, WithRows($$"""[{ "name": "{{new string('a', 21)}}", {{Label}}, "fields": [{{Days}}] }]"""), ProblemCode.Value, "/rows/0/name" },
        { Company, WithRows($$"""[{ "name": "code", {{Label}}, "fields": [{{Days}}] }]"""), ProblemCode.Twice, "/rows/0/name" },
        { Company, WithRows($$"""[{ "name": "lines", {{Label}}, "fields": [] }]"""), ProblemCode.Value, "/rows/0/fields" },
        { Company, WithRows($$"""[{ "name": "lines", {{Label}}, "fields": [{{Days}}, {{Days}}] }]"""), ProblemCode.Twice, "/rows/0/fields/1/name" },
        { Company, WithRows($$"""[{ "name": "lines", {{Label}}, "fields": [{{Days}}], "required": 1 }]"""), ProblemCode.Value, "/rows/0/required" },
        { Company, WithRows($$"""[{ "name": "lines", {{Label}}, "fields": [{ "name": "number", {{Label}}, "type": "autoNumber", "format": "D-{0}" }] }]"""), ProblemCode.Value, "/rows/0/fields/0/type" },
        // A row refers to these, and nothing says how to show them.
        { Company, $$"""{ {{Label}}, "fields": [{{Days}}], "rows": [{ "name": "lines", {{Label}}, "fields": [{ "name": "part", {{Label}}, "type": "reference", "to": "company" }] }] }""", ProblemCode.Missing, "" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "opens": "company" }] }""", ProblemCode.Unknown, "/content/0/opens" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "opens": "companies" }] }""", ProblemCode.Value, "/content/0/opens" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "record", "of": "company", "opens": "companies" }] }""", ProblemCode.Unknown, "/content/0/opens" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company" }, { "show": "record", "of": "company" }] }""", ProblemCode.Value, "/content" },
        { Companies, $$"""{ {{Label}}, "content": [] }""", ProblemCode.Value, "/content" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "chart", "of": "company" }] }""", ProblemCode.Value, "/content/0/show" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "person" }] }""", ProblemCode.Unknown, "/content/0/of" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "actions": ["read"] }] }""", ProblemCode.Value, "/content/0/actions/0" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "actions": ["create", "create"] }] }""", ProblemCode.Twice, "/content/0/actions/1" },
        { Companies, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "actions": ["read", "create"] }] }""", ProblemCode.Value, "/content/0/actions/0" },
        { Officer, """{ "records": [{ "entity": "person", "may": ["read"] }] }""", ProblemCode.Unknown, "/records/0/entity" },
        { Officer, """{ "records": [{ "entity": "company", "may": ["delete"] }] }""", ProblemCode.Value, "/records/0/may/0" },
        { Officer, """{ "records": [{ "entity": "company", "may": ["delete", "read"] }] }""", ProblemCode.Value, "/records/0/may/0" },
        { Company, Entity($$"""{ "name": "{{new string('a', 41)}}", {{Label}}, "type": "text" }"""), ProblemCode.Value, "/fields/0/name" },
        { Company, Entity($$"""{ "name": "xmin", {{Label}}, "type": "text" }"""), ProblemCode.Value, "/fields/0/name" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "unique": true }"""), ProblemCode.Value, "/fields/0" },
        { Company, Entity($$"""{ "name": "code", {{Label}}, "type": "text", "unique": true, "maxLength": 501 }"""), ProblemCode.Value, "/fields/0" },
        { $"entities/{new string('a', 41)}.json", Entity($$"""{ "name": "code", {{Label}}, "type": "text" }"""), ProblemCode.Value, "" },
        { Office, Site("[]", "#453b8f"), ProblemCode.Value, "/pages" },
        { Office, Site("[\"products\"]", "#453b8f"), ProblemCode.Unknown, "/pages/0" },
        { Office, Site("[\"companies\", \"companies\"]", "#453b8f"), ProblemCode.Twice, "/pages/1" },
        { Office, Site("[\"companies\"]", "purple"), ProblemCode.Value, "/theme/color" },
        // White on it has a contrast of 4.48, and 4.54 on the next darker gray.
        { Office, Site("[\"companies\"]", "#777777"), ProblemCode.Value, "/theme/color" },
        { Office, $$"""{ {{Label}}, "signIn": "staff", "pages": ["companies"], "theme": { } }""", ProblemCode.Missing, "/theme" },
        { Office, $$"""{ {{Label}}, "pages": ["companies"] }""", ProblemCode.Missing, "" },
        { Office, $$"""{ {{Label}}, "signIn": "guests", "pages": ["companies"] }""", ProblemCode.Unknown, "/signIn" },
        // No site uses it.
        { "sign-ins/guests.json", $$"""{ {{Label}} }""", ProblemCode.Value, "" },
        { Staff, "{ }", ProblemCode.Missing, "" },
        { Staff, $$"""{ {{Label}}, "role": "officer" }""", ProblemCode.Value, "/role" },
        { Staff, $$"""{ {{Label}}, "role": "nobody" }""", ProblemCode.Unknown, "/role" },
        { Staff, $$"""{ {{Label}}, "belongsTo": { "nothing": "code" } }""", ProblemCode.Unknown, "/belongsTo/nothing" },
        { Staff, $$"""{ {{Label}}, "belongsTo": { "company": "nothing" } }""", ProblemCode.Value, "/belongsTo/company" },
        { Staff, $$"""{ {{Label}}, "belongsTo": { } }""", ProblemCode.Value, "/belongsTo" },
        { Staff, $$"""{ {{Label}}, "belongsTo": "company" }""", ProblemCode.Value, "/belongsTo" },
        { Staff, $$"""{ {{Label}}, "secret": "secret" }""", ProblemCode.Unknown, "/secret" },
        { "notes.txt", "Anything", ProblemCode.Unknown, "" },
        { "application/more.json", "{ }", ProblemCode.Unknown, "" },
        { "entities/Company Group.json", "{ }", ProblemCode.Unknown, "" },
        { "entities/groups/company.json", "{ }", ProblemCode.Unknown, "" },
    };

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_application_is_what_its_files_say()
    {
        var (application, problems) = Read(new(_files)
        {
            [Company] = """
                {
                  "label": { "vi": "Doanh nghiệp", "en": "Company" },
                  "fields": [
                    { "name": "code", "label": { "vi": "Mã số", "en": "Code" }, "type": "text", "required": true, "unique": true, "maxLength": 20 },
                    { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true, "maxLength": 200 }
                  ]
                }
                """,
            [Companies] = """{ "label": { "vi": "Doanh nghiệp", "en": "Companies" }, "content": [{ "show": "table", "of": "company", "actions": ["create", "update"] }] }""",
            [Office] = """{ "label": { "vi": "Văn phòng", "en": "Office" }, "signIn": "staff", "pages": ["companies"] }""",
            [Officer] = """{ "records": [{ "entity": "company", "may": ["read", "create", "update"] }] }""",
        });

        Assert.Empty(problems);
        Assert.Equal("permits", application!.Name);
        Assert.Equal(["vi", "en"], application.Languages);
        var company = Assert.Single(application.Entities);
        Assert.Equal("company", company.Key);
        Assert.Equal("Doanh nghiệp", company.Value.Label["vi"]);
        Assert.Equal(
            [("code", true, true, 20), ("name", true, false, 200)],
            company.Value.Fields.Select(field => (field.Name, field.Required, field.Unique, field.MaxLength)));
        var table = Assert.Single(application.Pages["companies"].Content);
        Assert.Equal("company", table.Of);
        Assert.Equal([RecordAction.Create, RecordAction.Update], table.Actions);
        var office = Assert.Single(application.Sites);
        Assert.Equal(("office", "Văn phòng"), (office.Key, office.Value.Label["vi"]));
        Assert.Equal(["companies"], office.Value.Pages);
        Assert.Equal("Name", application.SignIns[office.Value.SignIn].Label["en"]);
        Assert.Equal([RecordAction.Read, RecordAction.Create, RecordAction.Update], Assert.Single(application.Roles["officer"].Records).May);
    }

    [Fact]
    public void A_field_can_be_a_whole_number_or_a_choice()
    {
        var (application, problems) = Read(new(_files)
        {
            [Company] = Entity($$"""
                { "name": "days", {{Label}}, "type": "integer", "unique": true, "min": -9007199254740991, "max": 9007199254740991 },
                { "name": "direction", {{Label}}, "type": "choice", "choices": [{ "name": "import", "label": { "vi": "Nhập", "en": "In" } }, { "name": "export", {{Label}} }] }
                """),
        });

        Assert.Empty(problems);
        var fields = application!.Entities["company"].Fields;
        Assert.Equal((FieldType.Integer, -9007199254740991, 9007199254740991), (fields[0].Type, fields[0].Min, fields[0].Max));
        Assert.Equal((FieldType.Choice, null, null), (fields[1].Type, fields[1].Min, fields[1].Max));
        Assert.Equal(["import", "export"], fields[1].Choices.Select(choice => choice.Name));
        Assert.Equal("Nhập", fields[1].Choices[0].Label["vi"]);
    }

    [Fact]
    public void A_field_can_refer_to_a_record_or_hold_a_number_that_Slipway_gives()
    {
        var (application, problems) = Read(new(_files)
        {
            [Company] = ShownBy("[\"code\", \"note\"]"),
            ["entities/permit.json"] = Entity($$"""
                { "name": "number", {{Label}}, "type": "autoNumber", "format": "GP-{0000}" },
                { "name": "company", {{Label}}, "type": "reference", "to": "company", "required": true }
                """),
        });

        Assert.Empty(problems);
        Assert.Equal("Asia/Ho_Chi_Minh", application!.TimeZone.Id);
        Assert.Equal(["code", "note"], application.Entities["company"].ShownBy);
        var fields = application.Entities["permit"].Fields;
        Assert.Equal((FieldType.AutoNumber, false, true, false), (fields[0].Type, fields[0].Required, fields[0].Unique, fields[0].IsEntered));
        Assert.NotNull(fields[0].Format);
        Assert.Equal((FieldType.Reference, "company", true, true), (fields[1].Type, fields[1].To, fields[1].Required, fields[1].IsEntered));
    }

    [Fact]
    public void An_entity_says_by_what_its_lists_are_sorted_or_else_that_is_its_first_field()
    {
        var (application, problems) = Read(new(_files) { [Company] = SortedBy("[\"days\", \"code\"]"), ["entities/permit.json"] = ShownBy("[\"code\"]") });

        Assert.Empty(problems);
        Assert.Equal(["days", "code"], application!.Entities["company"].SortedBy);
        // It has no "maxLength", without which nobody could name it.
        Assert.Equal(["code"], application.Entities["permit"].SortedBy);
    }

    /// <summary>A company is known by its number and its name. A permit can be sorted by its company.</summary>
    [Theory]
    [InlineData(""" "maxLength": 300 """, true, true)]
    [InlineData(""" "maxLength": 500 """, true, false)]
    [InlineData(""" "required": false """, true, false)]
    // Where some have none, all of them are read and sorted anyway.
    [InlineData(""" "required": false """, false, true)]
    public void A_list_is_sorted_by_a_required_reference_only_when_an_index_takes_what_the_others_are_known_by(string name, bool required, bool sorted)
    {
        var (_, problems) = Read(new(_files)
        {
            [Company] = $$"""
                { {{Label}}, "shownBy": ["number", "name"], "fields": [
                  { "name": "number", {{Label}}, "type": "autoNumber", "format": "C-{0}" }, { "name": "name", {{Label}}, "type": "text", {{name}} }] }
                """,
            ["entities/permit.json"] = $$"""
                { {{Label}}, "sortedBy": ["company"], "fields": [
                  { "name": "company", {{Label}}, "type": "reference", "to": "company", "required": {{(required ? "true" : "false")}} }] }
                """,
        });

        Assert.Equal(
            sorted ? [] : [(ProblemCode.Value, "entities/permit.json", "/sortedBy/0")],
            problems.Select(problem => (problem.Code, problem.File, problem.Place)));
    }

    [Theory]
    [InlineData("""{ "entity": "permit", "may": ["read"] }""", "/records/0")]
    [InlineData("""{ "entity": "company", "may": ["create", "update"] }, { "entity": "permit", "may": ["create"] }""", "/records/1")]
    [InlineData("""{ "entity": "permit", "may": ["read"] }, { "entity": "company", "may": ["read"] }""", null)]
    public void A_role_that_may_use_records_has_to_read_those_that_they_refer_to(string records, string? place)
    {
        var (_, problems) = Read(new(_files)
        {
            [Company] = ShownBy("[\"code\"]"),
            ["entities/permit.json"] = Entity($$"""{ "name": "company", {{Label}}, "type": "reference", "to": "company" }"""),
            [Officer] = $$"""{ "records": [{{records}}] }""",
        });

        Assert.Equal(place is null ? [] : [(Officer, place)], problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void An_entity_can_have_rows_and_a_page_for_one_record()
    {
        var (application, problems) = Read(new(_files)
        {
            [Company] = WithRows($$"""
                [{ "name": "lines", "label": { "vi": "Dòng", "en": "Lines" }, "required": true, "fields": [{ "name": "code", {{Label}}, "type": "text", "unique": true, "maxLength": 9 }, {{Days}}] },
                 { "name": "notes", {{Label}}, "fields": [{{Days}}] }]
                """),
            [Companies] = Opening("company"),
            ["pages/company.json"] = OfRecord("company"),
        });

        Assert.Empty(problems);
        var rows = application!.Entities["company"].Rows;
        Assert.Equal([("lines", true), ("notes", false)], rows.Select(kind => (kind.Name, kind.Required)));
        Assert.Equal("Dòng", rows[0].Label["vi"]);
        Assert.Equal([("code", true), ("days", false)], rows[0].Fields.Select(field => (field.Name, field.Unique)));
        var table = Assert.IsType<Table>(Assert.Single(application.Pages["companies"].Content));
        Assert.Equal("company", table.Opens);
        Assert.IsType<SingleRecord>(Assert.Single(application.Pages["company"].Content));
        Assert.Equal([RecordAction.Create], application.ActionsOf(table));
        Assert.Equal(["company"], application.OpenedFrom(application.Sites["office"]));
    }

    /// <summary>What the page with the table says, what that of a record says, the pages of the site, and where the one problem is.</summary>
    public static TheoryData<string, string, string, string, string> WrongPagesOfRecords => new()
    {
        { Opening("company"), OfRecord("person"), "[\"companies\"]", Companies, "/content/0/opens" },
        { Opening("company"), OfRecord("company"), "[\"companies\", \"company\"]", Office, "/pages/1" },
        { $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company" }] }""", OfRecord("company"), "[\"companies\"]", "pages/company.json", "" },
        { $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "opens": "company" }, { "show": "table", "of": "company", "actions": ["create"] }] }""", OfRecord("company"), "[\"companies\"]", Companies, "/content/1/actions" },
        { $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "opens": "company", "actions": ["create"] }] }""", OfRecord("company"), "[\"companies\"]", Companies, "/content/0" },
    };

    [Theory]
    [MemberData(nameof(WrongPagesOfRecords))]
    public void A_page_of_a_record_is_opened_by_a_table_and_by_nothing_else(string table, string record, string pages, string file, string place)
    {
        var rows = $$"""[{ "name": "lines", {{Label}}, "fields": [{{Days}}] }]""";
        var (_, problems) = Read(new(_files)
        {
            [Company] = WithRows(rows),
            ["entities/person.json"] = WithRows(rows),
            [Companies] = table,
            ["pages/company.json"] = record,
            [Office] = Site(pages, "#453b8f"),
        });

        Assert.Equal([(file, place)], problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void A_page_of_a_record_needs_to_know_how_the_record_is_called()
    {
        var (_, problems) = Read(new(_files) { [Companies] = Opening("company"), ["pages/company.json"] = OfRecord("company") });

        Assert.Equal([(ProblemCode.Missing, Company, "")], problems.Select(problem => (problem.Code, problem.File, problem.Place)));
    }

    [Fact]
    public void What_people_know_a_record_by_is_missing_only_once_however_many_need_it()
    {
        var (_, problems) = Read(new(_files)
        {
            [Company] = Entity($$"""{ "name": "parent", {{Label}}, "type": "reference", "to": "company" }"""),
            [Companies] = Opening("company"),
            ["pages/company.json"] = OfRecord("company"),
        });

        Assert.Equal([(ProblemCode.Missing, Company, "")], problems.Select(problem => (problem.Code, problem.File, problem.Place)));
    }

    [Fact]
    public void A_role_has_to_read_the_records_that_rows_refer_to()
    {
        var (_, problems) = Read(new(_files)
        {
            [Company] = ShownBy("[\"code\"]"),
            ["entities/permit.json"] = WithRows($$"""[{ "name": "lines", {{Label}}, "fields": [{ "name": "company", {{Label}}, "type": "reference", "to": "company" }] }]"""),
            [Officer] = """{ "records": [{ "entity": "permit", "may": ["read"] }] }""",
        });

        Assert.Equal([(Officer, "/records/0")], problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void What_need_not_be_said_is_left_out()
    {
        var (application, problems) = Read(new(_files) { [Office] = $$"""{ {{Label}}, "signIn": "staff", "pages": ["companies"] }""" });

        Assert.Empty(problems);
        Assert.Null(application!.Sites["office"].Theme);
        var field = Assert.Single(application.Entities["company"].Fields);
        Assert.Equal((false, false, null), (field.Required, field.Unique, field.MaxLength));
        Assert.Empty(Assert.Single(application.Pages["companies"].Content).Actions);
    }

    [Fact]
    public void A_site_can_have_a_main_colour_of_its_own() => Assert.Equal("#453b8f", Read(_files).Application!.Sites["office"].Theme!.Color);

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void A_mistake_gives_one_problem_at_its_place(string file, string content, ProblemCode code, string place)
    {
        var (application, problems) = Read(new(_files) { [file] = content });

        Assert.Null(application);
        var problem = Assert.Single(problems);
        Assert.Equal((code, file, place), (problem.Code, problem.File, problem.Place));
    }

    [Fact]
    public void All_problems_are_told_at_once_in_the_order_of_the_files()
    {
        var (_, problems) = Read(new(_files)
        {
            [Officer] = """{ "records": [{ "entity": "company", "may": [] }], "name": "Officer" }""",
            [Company] = Entity($$"""{ "name": "", {{Label}}, "type": 1 }"""),
            [Companies] = "{",
        });

        Assert.Equal(
            [(Company, "/fields/0/name"), (Company, "/fields/0/type"), (Companies, ""), (Officer, "/records/0/may"), (Officer, "/name")],
            problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void A_mistake_in_the_settings_does_not_hide_one_in_a_label()
    {
        var (_, problems) = Read(new(_files)
        {
            ["application.json"] = """{ "name": "permits", "languages": ["vi", "en"], "timeZone": "Asia/Ho_Chi_Minh", "colour": "red" }""",
            [Company] = """{ "label": { "vi": "Tên" }, "fields": [{ "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text" }] }""",
        });

        Assert.Equal(
            [("application.json", "/colour"), (Company, "/label")],
            problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void A_broken_text_or_a_name_that_is_twice_hides_no_other_mistake()
    {
        var (_, problems) = Read(new(_files)
        {
            [Company] = Entity($$"""{ "name": "\ud800", {{Label}}, "type": "text", "type": "text", "unique": 1 }"""),
        });

        Assert.Equal(
            [(ProblemCode.Twice, "/fields/0/type"), (ProblemCode.Json, "/fields/0/name"), (ProblemCode.Value, "/fields/0/unique")],
            problems.Select(problem => (problem.Code, problem.Place)));
    }

    [Fact]
    public void What_begins_with_a_dot_is_no_part_of_an_application()
    {
        var (_, problems) = Read(new(_files) { [".DS_Store"] = "Anything", [".git/HEAD"] = "Anything", ["entities/.company.json.swp"] = "Anything" });

        Assert.Empty(problems);
    }

    [Fact]
    public void A_file_may_begin_with_the_mark_of_utf_8()
    {
        Write(_files);
        File.WriteAllText(Path.Combine(_folder, Company), _files[Company], Encoding.UTF8);

        Assert.Empty(ApplicationFolder.Read(_folder).Problems);
    }

    /// <summary>A broken letter, the same after the mark of UTF-8, and a file in UTF-16.</summary>
    public static TheoryData<byte[]> NotUtf8 => new()
    {
        { [.. "{ \"label\": \""u8, 0xff, .. "\" }"u8] },
        { [.. Encoding.UTF8.Preamble, .. "{ \"label\": \""u8, 0xff, .. "\" }"u8] },
        { [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("{ }")] },
    };

    [Theory]
    [MemberData(nameof(NotUtf8))]
    public void A_file_that_is_not_utf_8_is_refused(byte[] content)
    {
        Write(_files);
        File.WriteAllBytes(Path.Combine(_folder, Company), content);

        Assert.Equal((ProblemCode.Json, Company), ApplicationFolder.Read(_folder).Problems.Select(problem => (problem.Code, problem.File)).Single());
    }

    [Fact]
    public void Without_application_json_only_that_is_wrong() =>
        Assert.Equal((ProblemCode.Missing, "application.json"), Read(_files.Where(file => file.Key != "application.json").ToDictionary()).Problems.Select(problem => (problem.Code, problem.File)).Single());

    [Fact]
    public void A_folder_that_does_not_exist_is_a_problem() =>
        Assert.Equal(ProblemCode.Missing, Assert.Single(ApplicationFolder.Read(Path.Combine(_folder, "nowhere")).Problems).Code);

    [Theory]
    [InlineData("../application.json")]
    [InlineData("/etc/application.json")]
    [InlineData("entities/../../company.json")]
    public void No_file_is_written_outside_of_the_folder(string path)
    {
        var folder = Path.Combine(_folder, "inside");

        Assert.Equal((ProblemCode.Unknown, path), ApplicationFolder.Write(folder, new Dictionary<string, string>(_files) { [path] = "{ }" }) is { } problem ? (problem.Code, problem.File) : default);

        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    private static string Site(string pages, string color) => $$"""{ {{Label}}, "signIn": "staff", "pages": {{pages}}, "theme": { "color": "{{color}}" } }""";

    /// <summary>A company with a code that is required, a note that is not, and days, which are no text.</summary>
    private static string ShownBy(string fields) => $$"""
        { {{Label}}, "shownBy": {{fields}}, "fields": [
          { "name": "code", {{Label}}, "type": "text", "required": true }, { "name": "note", {{Label}}, "type": "text" },
          { "name": "days", {{Label}}, "type": "integer", "min": 1, "max": 9 }] }
        """;

    /// <summary>A company with a code, a note that can have any length, a story that can have more than an index takes, and days.</summary>
    private static string SortedBy(string fields) => $$"""
        { {{Label}}, "sortedBy": {{fields}}, "fields": [
          { "name": "code", {{Label}}, "type": "text", "maxLength": 500 }, { "name": "note", {{Label}}, "type": "text" },
          { "name": "story", {{Label}}, "type": "text", "maxLength": 501 }, {{Days}}] }
        """;

    private const string Days = $$"""{ "name": "days", {{Label}}, "type": "integer", "min": 1, "max": 9 }""";

    /// <summary>An entity with a code, by which people know its records, and with rows.</summary>
    private static string WithRows(string rows) =>
        $$"""{ {{Label}}, "shownBy": ["code"], "fields": [{ "name": "code", {{Label}}, "type": "text", "required": true }], "rows": {{rows}} }""";

    private static string Opening(string page) => $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company", "opens": "{{page}}" }] }""";

    private static string OfRecord(string entity) => $$"""{ {{Label}}, "content": [{ "show": "record", "of": "{{entity}}", "actions": ["create"] }] }""";

    private static string Entity(string fields) => $$"""{ {{Label}}, "fields": [{{fields}}] }""";

    private (Application? Application, IReadOnlyList<Problem> Problems) Read(Dictionary<string, string> files)
    {
        Write(files);
        var (application, _, problems) = ApplicationFolder.Read(_folder);
        return (application, problems);
    }

    private void Write(Dictionary<string, string> files)
    {
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(_folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
    }
}
