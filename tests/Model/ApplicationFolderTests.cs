using System.Text;
using Slipway.Model;

namespace Slipway.Tests.Model;

public sealed class ApplicationFolderTests : IDisposable
{
    private const string Company = "entities/company.json";
    private const string Companies = "pages/companies.json";
    private const string Officer = "roles/officer.json";
    private const string Office = "sites/office.json";
    private const string Label = """ "label": { "vi": "Tên", "en": "Name" } """;

    private static readonly Dictionary<string, string> _files = new()
    {
        ["application.json"] = """{ "name": "permits", "languages": ["vi", "en"] }""",
        [Company] = Entity($$"""{ "name": "code", {{Label}}, "type": "text" }"""),
        [Companies] = $$"""{ {{Label}}, "content": [{ "show": "table", "of": "company" }] }""",
        [Officer] = """{ "records": [{ "entity": "company", "may": ["read"] }] }""",
        [Office] = Site("[\"companies\"]", "#453b8f"),
    };

    private readonly string _folder = Directory.CreateTempSubdirectory("slipway-").FullName;

    /// <summary>A file, what it says instead, and the one problem that comes of it with its place.</summary>
    public static TheoryData<string, string, ProblemCode, string> Mistakes => new()
    {
        { "application.json", """{ "name": "permits", "languages": [] }""", ProblemCode.Value, "/languages" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en", "vi"] }""", ProblemCode.Twice, "/languages/2" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "english"] }""", ProblemCode.Value, "/languages/1" },
        { "application.json", """{ "name": "permits" }""", ProblemCode.Missing, "" },
        { "application.json", """{ "languages": ["vi", "en"] }""", ProblemCode.Missing, "" },
        { "application.json", """{ "name": "Trade permits", "languages": ["vi", "en"] }""", ProblemCode.Value, "/name" },
        { "application.json", $$"""{ "name": "{{new string('a', 41)}}", "languages": ["vi", "en"] }""", ProblemCode.Value, "/name" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "language": "vi" }""", ProblemCode.Unknown, "/language" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], }""", ProblemCode.Json, "" },
        { "application.json", """{ "name": "permits", "languages": ["vi", "en"], "languages": ["vi", "en"] }""", ProblemCode.Twice, "/languages" },
        { "application.json", "[]", ProblemCode.Value, "" },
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
        { Office, $$"""{ {{Label}}, "pages": ["companies"], "theme": { } }""", ProblemCode.Missing, "/theme" },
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
            [Office] = """{ "label": { "vi": "Văn phòng", "en": "Office" }, "pages": ["companies"] }""",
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
    public void What_need_not_be_said_is_left_out()
    {
        var (application, problems) = Read(new(_files) { [Office] = $$"""{ {{Label}}, "pages": ["companies"] }""" });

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
            ["application.json"] = """{ "name": "permits", "languages": ["vi", "en"], "colour": "red" }""",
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

    private static string Site(string pages, string color) => $$"""{ {{Label}}, "pages": {{pages}}, "theme": { "color": "{{color}}" } }""";

    private static string Entity(string fields) => $$"""{ {{Label}}, "fields": [{{fields}}] }""";

    private (Application? Application, IReadOnlyList<Problem> Problems) Read(Dictionary<string, string> files)
    {
        Write(files);
        return ApplicationFolder.Read(_folder);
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
