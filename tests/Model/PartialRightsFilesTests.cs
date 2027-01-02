using Slipway.Model;

namespace Slipway.Tests.Model;

/// <summary>What the files say about who belongs to what, and about rights for some records and fields only.</summary>
public sealed class PartialRightsFilesTests : IDisposable
{
    private const string Label = """ "label": { "en": "Label" } """;
    private const string Paper = "entities/paper.json";
    private const string Agent = "entities/agent.json";
    private const string Role = "roles/agent.json";
    private const string Page = "pages/papers.json";

    private const string AllFields = """ "code", "company", "lines" """;

    private readonly string _folder = Directory.CreateTempSubdirectory("slipway-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_right_can_be_for_some_records_and_some_fields()
    {
        var (application, problems) = Read();

        Assert.Empty(problems);
        var grant = application!.Roles["agent"].Records[0];
        Assert.Equal(["company"], grant.Only!.Belongings);
        Assert.Equal(["code", "company", "lines"], grant.Fields);
        Assert.Equal((false, true, false), (grant.IsWhole, grant.IsAbout("code"), grant.IsAbout("remark")));
        Assert.Equal([null], application.Roles["agent"].Records[1].Only!.Belongings);
        Assert.Equal("agent", application.MembersOf("company"));
        Assert.Null(application.MembersOf("paper"));
        var members = application.Entities["agent"].Members!;
        Assert.Equal(("person", "company"), (members.Person, members.Of));
        Assert.NotNull(members.Only);
    }

    [Theory]
    [InlineData("belongsTo(code)", ProblemCode.Value)]
    [InlineData("belongsTo()", ProblemCode.Value)]
    [InlineData("belongsTo(company, company)", ProblemCode.Value)]
    [InlineData("belongsTo(nobody)", ProblemCode.Unknown)]
    [InlineData("belongsTo(currentUser())", ProblemCode.Value)]
    [InlineData("belongsTo(company) == company", ProblemCode.Value)]
    [InlineData("currentRecord()", ProblemCode.Value)]
    [InlineData("company.code == 'A'", ProblemCode.Value)]
    // Nothing says who belongs to a paper.
    [InlineData("belongsTo(currentRecord())", ProblemCode.Value)]
    public void A_wrong_condition_of_a_right_is_told(string only, ProblemCode code) =>
        Told(code, Role, "/records/0/only", (Role, RoleWith(only, AllFields)));

    [Theory]
    [InlineData(""" "code", "company", "lines", "nothing" """, ProblemCode.Unknown, "/records/0/fields/3")]
    [InlineData(""" "code", "code", "company", "lines" """, ProblemCode.Twice, "/records/0/fields/1")]
    // Papers are known by it and sorted by it, and nobody can add one without it. That is told once.
    [InlineData(""" "company", "lines" """, ProblemCode.Missing, "/records/0/fields")]
    [InlineData(""" "code", "lines" """, ProblemCode.Missing, "/records/0/fields")]
    [InlineData(""" "code", "company" """, ProblemCode.Missing, "/records/0/fields")]
    public void A_right_names_fields_that_are_there_and_all_that_people_need(string fields, ProblemCode code, string place) =>
        Told(code, Role, place, (Role, RoleWith("belongsTo(company)", fields)));

    [Fact]
    public void A_role_that_adds_records_reads_all_that_it_takes_to_add_one() => Told(ProblemCode.Missing, Role, "/records/0",
        (Role,
            """
            { "records": [
                { "entity": "paper", "may": ["create"], "fields": ["code", "company", "lines"] },
                { "entity": "paper", "may": ["read"], "fields": ["code", "company"] },
                { "entity": "company", "may": ["read"] }] }
            """));

    [Fact]
    public void A_right_names_what_the_workflows_of_the_role_ask_for() => Told(ProblemCode.Missing, Role, "/records/0/fields",
        ("workflows/note.json", $$"""{ {{Label}}, "record": "paper", "requires": "code != 'X'", "asks": [{ "field": "remark" }] }"""),
        (Role, RoleWith("belongsTo(company)", AllFields).Replace("\"records\"", "\"workflows\": [\"note\"], \"records\"", StringComparison.Ordinal)));

    [Theory]
    [InlineData("""{ "person": "company", "of": "company" }""", ProblemCode.Value, "/members/person")]
    [InlineData("""{ "person": "person", "of": "person" }""", ProblemCode.Value, "/members/of")]
    [InlineData("""{ "person": "nobody", "of": "company" }""", ProblemCode.Unknown, "/members/person")]
    [InlineData("""{ "person": "person" }""", ProblemCode.Missing, "/members")]
    [InlineData("""{ "person": "person", "of": "company", "only": "belongsTo(company)" }""", ProblemCode.Value, "/members/only")]
    [InlineData("""{ "person": "person", "of": "company", "when": "code != null" }""", ProblemCode.Unknown, "/members/when")]
    public void Wrong_members_are_told(string members, ProblemCode code, string place) => Told(code, Agent, place, (Agent, AgentWith(members)));

    [Fact]
    public void Only_one_entity_says_who_belongs_to_something() =>
        Told(ProblemCode.Twice, "entities/broker.json", "/members", ("entities/broker.json", AgentWith("""{ "person": "person", "of": "company" }""")), ("workflows/broker.json", Joining("broker")));

    [Theory]
    [InlineData("pages/papers.json", "belongsTo(company)")]
    [InlineData("pages/papers.json", "currentRecord() == null")]
    public void Only_a_right_asks_who_belongs_to_what(string file, string only) =>
        Told(ProblemCode.Value, file, "/content/0/only", (file, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "paper", "opens": "paper", "only": "{{only}}" }, { "show": "table", "of": "paper", "opens": "paper" }] }"""));

    /// <summary>What a role does not show cannot tell anything of another record.</summary>
    [Fact]
    public void A_role_need_not_read_what_only_a_hidden_field_refers_to()
    {
        var paper = PaperWith($$""", { "name": "parent", {{Label}}, "type": "reference", "to": "agent" }""");
        var agent = AgentWith("""{ "person": "person", "of": "company" }""", "\"shownBy\": [\"code\"],");

        Assert.Empty(Read((Paper, paper), (Agent, agent)).Problems);
        Told(ProblemCode.Value, Role, "/records/0", (Paper, paper), (Agent, agent), (Role, RoleWith("belongsTo(company)", $"{AllFields}, \"parent\"")));
    }

    [Fact]
    public void A_page_where_nobody_can_create_a_record_says_so() => Told(ProblemCode.Value, "pages/paper.json", "/content/0/actions",
        (Page, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "paper", "opens": "paper", "only": "code != 'X'" }] }"""));

    private static string PaperWith(string more = "") => $$"""
        { {{Label}}, "shownBy": ["code"], "fields": [
          { "name": "code", {{Label}}, "type": "text", "required": true, "maxLength": 9 },
          { "name": "company", {{Label}}, "type": "reference", "to": "company", "required": true },
          { "name": "remark", {{Label}}, "type": "text" }{{more}}],
          "rows": [{ "name": "lines", {{Label}}, "required": true, "fields": [{ "name": "code", {{Label}}, "type": "text" }] }] }
        """;

    private static string AgentWith(string members, string more = "") => $$"""
        { {{Label}}, {{more}} "members": {{members}}, "fields": [
          { "name": "code", {{Label}}, "type": "text", "required": true, "maxLength": 9 },
          { "name": "person", {{Label}}, "type": "person", "workflowOnly": true },
          { "name": "company", {{Label}}, "type": "reference", "to": "company", "required": true }] }
        """;

    private static string Joining(string record) => $$"""{ {{Label}}, "record": "{{record}}", "requires": "person == null", "writes": { "person": "currentUser()" } }""";

    private static string RoleWith(string only, string fields) => $$"""
        { "records": [
            { "entity": "paper", "may": ["read", "create"], "only": "{{only}}", "fields": [{{fields}}] },
            { "entity": "company", "may": ["read"], "only": "belongsTo(currentRecord())" }] }
        """;

    private void Told(ProblemCode code, string file, string place, params (string File, string Content)[] changes) =>
        Assert.Equal([(code, file, place)], Read(changes).Problems.Select(problem => (problem.Code, problem.File, problem.Place)));

    private (Application? Application, IReadOnlyList<Problem> Problems) Read(params (string File, string Content)[] changes)
    {
        var files = new Dictionary<string, string>
        {
            ["application.json"] = """{ "name": "papers", "languages": ["en"], "timeZone": "Asia/Ho_Chi_Minh" }""",
            ["entities/company.json"] = $$"""{ {{Label}}, "shownBy": ["code"], "fields": [{ "name": "code", {{Label}}, "type": "text", "required": true, "maxLength": 9 }] }""",
            [Paper] = PaperWith(),
            [Agent] = AgentWith("""{ "person": "person", "of": "company", "only": "code != 'X'" }"""),
            [Page] = $$"""{ {{Label}}, "content": [{ "show": "table", "of": "paper", "opens": "paper" }] }""",
            ["pages/paper.json"] = $$"""{ {{Label}}, "content": [{ "show": "record", "of": "paper", "actions": ["create"] }] }""",
            [Role] = RoleWith("belongsTo(company)", AllFields),
            ["workflows/join.json"] = Joining("agent"),
        };
        foreach (var (file, content) in changes)
        {
            files[file] = content;
        }

        foreach (var (file, content) in files)
        {
            var path = Path.Combine(_folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        var (application, _, problems) = ApplicationFolder.Read(_folder);
        return (application, problems);
    }
}
