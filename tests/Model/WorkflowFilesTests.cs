using Slipway.Model;

namespace Slipway.Tests.Model;

/// <summary>What the files of an application say about its workflows, and about the fields that only workflows write.</summary>
public sealed class WorkflowFilesTests : IDisposable
{
    private const string Permit = "entities/permit.json";
    private const string Reject = "workflows/reject.json";
    private const string Officer = "roles/officer.json";
    private const string Page = "pages/permit.json";
    private const string Permits = "pages/permits.json";
    private const string Label = """ "label": { "en": "Name" } """;

    private const string Status = $$"""
        { "name": "status", {{Label}}, "type": "choice", "choices": [{ "name": "submitted", {{Label}} }, { "name": "rejected", {{Label}} }], "required": true, "workflowOnly": true, "default": "submitted" }
        """;

    private const string Reason = $$"""{ "name": "reason", {{Label}}, "type": "text", "maxLength": 100, "multiline": true, "workflowOnly": true }""";
    private const string DecidedBy = $$"""{ "name": "decidedBy", {{Label}}, "type": "person", "workflowOnly": true }""";

    private static readonly Dictionary<string, string> _files = new()
    {
        ["application.json"] = """{ "name": "permits", "languages": ["en"], "timeZone": "Asia/Ho_Chi_Minh" }""",
        [Permit] = Entity(Status, Reason, DecidedBy),
        [Reject] = Workflow("status == 'submitted'", """{ "field": "reason", "required": true }""", """ "status": "'rejected'", "decidedBy": "currentUser()" """),
        [Permits] = $$"""{ {{Label}}, "content": [{ "show": "table", "of": "permit", "opens": "permit", "fields": ["status", "code"] }] }""",
        [Page] = $$"""{ {{Label}}, "content": [{ "show": "record", "of": "permit", "actions": ["update"], "workflows": ["reject"] }] }""",
        [Officer] = """{ "records": [{ "entity": "permit", "may": ["read", "update"] }], "workflows": ["reject"] }""",
        ["sites/office.json"] = $$"""{ {{Label}}, "pages": ["permits"] }""",
    };

    private readonly string _folder = Directory.CreateTempSubdirectory("slipway-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_application_says_which_steps_its_records_take()
    {
        var (application, problems) = Read(_files);

        Assert.Empty(problems);
        var reject = Assert.Single(application!.Workflows);
        Assert.Equal(("reject", "permit"), (reject.Key, reject.Value.Record));
        Assert.Equal([new Ask("reason", true)], reject.Value.Asks);
        var somebody = Guid.NewGuid();
        var submitted = new Dictionary<string, object?> { ["status"] = "submitted" };
        Assert.True(reject.Value.Requires.IsTrue(submitted, somebody));
        Assert.Equal([("status", "rejected"), ("decidedBy", somebody)], reject.Value.Writes.Select(write => (write.Key, write.Value.ValueOf(submitted, somebody))));

        var permit = application.Entities["permit"];
        Assert.True(permit.UpdateWhen!.IsTrue(submitted, somebody));
        Assert.Equal([("code", true, null), ("status", false, "submitted"), ("reason", false, null), ("decidedBy", false, null)], permit.Fields.Select(field => (field.Name, field.IsEntered, field.Default)));
        Assert.Equal(["reason"], permit.Fields.Where(field => field.Multiline).Select(field => field.Name));
        Assert.Equal(["reject"], Assert.IsType<SingleRecord>(application.Pages["permit"].Content[0]).Workflows);
        Assert.Equal(["status", "code"], Assert.IsType<Table>(application.Pages["permits"].Content[0]).Fields);
        Assert.Equal((true, false, false), (application.MayRun(["officer"], "reject"), application.MayRun(["officer"], "issue"), application.MayRun([], "reject")));
    }

    [Fact]
    public void What_need_not_be_said_about_workflows_is_left_out()
    {
        var (application, problems) = Read(new()
        {
            ["application.json"] = _files["application.json"],
            [Permit] = $$"""{ {{Label}}, "fields": [{{Code}}] }""",
            [Permits] = $$"""{ {{Label}}, "content": [{ "show": "table", "of": "permit" }] }""",
            [Officer] = """{ "records": [{ "entity": "permit", "may": ["read"] }] }""",
        });

        Assert.Empty(problems);
        Assert.Null(application!.Entities["permit"].UpdateWhen);
        Assert.Empty(application.Roles["officer"].Workflows);
        Assert.Equal(["code"], Assert.IsType<Table>(application.Pages["permits"].Content[0]).Fields);
    }

    [Fact]
    public void A_list_is_not_sorted_by_a_person_even_when_that_is_the_first_field()
    {
        var (application, problems) = Read(new(_files) { [Permit] = $$"""{ {{Label}}, "shownBy": ["code"], "fields": [{{DecidedBy}}, {{Status}}, {{Reason}}, {{Code}}] }""" });

        Assert.Empty(problems);
        Assert.Equal(["status"], application!.Entities["permit"].SortedBy);
    }

    /// <summary>A file, what it says instead, and the one problem that comes of it with its place.</summary>
    public static TheoryData<string, string, ProblemCode, string> Mistakes => new()
    {
        { Permit, Entity(Status, Reason, DecidedBy).Replace("\"updateWhen\": \"status ==", "\"updateWhen\": \"state ==", StringComparison.Ordinal), ProblemCode.Unknown, "/updateWhen" },
        { Permit, Entity(Status, Reason, DecidedBy, $$"""{ "name": "note", {{Label}}, "type": "text", "workflowOnly": true }"""), ProblemCode.Value, "/fields/4" },
        { Permit, Entity(Status, Reason, $$"""{ "name": "decidedBy", {{Label}}, "type": "person" }"""), ProblemCode.Value, "/fields/3" },
        { Permit, Entity(Status.Replace(", \"default\": \"submitted\"", "", StringComparison.Ordinal), Reason, DecidedBy), ProblemCode.Value, "/fields/1" },
        { Permit, Entity(Status.Replace("\"default\": \"submitted\"", "\"default\": \"new\"", StringComparison.Ordinal), Reason, DecidedBy), ProblemCode.Unknown, "/fields/1" },
        { Permit, Entity(Status.Replace("\"workflowOnly\": true, ", "", StringComparison.Ordinal), Reason, DecidedBy), ProblemCode.Value, "/fields/1" },
        { Permit, Entity(Status, Reason.Replace("\"workflowOnly\"", "\"default\": \"None\", \"workflowOnly\"", StringComparison.Ordinal), DecidedBy), ProblemCode.Unknown, "/fields/2/default" },
        { Permit, Entity(Status, Reason, DecidedBy.Replace("\"workflowOnly\"", "\"multiline\": true, \"workflowOnly\"", StringComparison.Ordinal)), ProblemCode.Unknown, "/fields/3/multiline" },
        { Permit, Entity(Status, Reason, DecidedBy, $$"""{ "name": "number", {{Label}}, "type": "autoNumber", "format": "{0}", "workflowOnly": true }"""), ProblemCode.Unknown, "/fields/4/workflowOnly" },
        { Permit, With("\"sortedBy\": [\"decidedBy\"]"), ProblemCode.Value, "/sortedBy/0" },
        { Permit, With("\"shownBy\": [\"code\", \"reason\"]"), ProblemCode.Unknown, "/shownBy/1" },
        { Permit, With(Rows(DecidedBy)), ProblemCode.Value, "/rows/0/fields/0" },
        { Permit, With(Rows(Reason)), ProblemCode.Value, "/rows/0/fields/0" },
        { "entities/meeting.json", $$"""{ {{Label}}, "fields": [{{DecidedBy}}] }""", ProblemCode.Value, "" },
        { Reject, $$"""{ {{Label}}, "record": "permit", "asks": [{ "field": "reason" }], "writes": { "status": "'rejected'", "decidedBy": "currentUser()" } }""", ProblemCode.Missing, "" },
        { Reject, Workflow("status == 'submited'", Ask, Writes), ProblemCode.Unknown, "/requires" },
        { Reject, Workflow("status", Ask, Writes), ProblemCode.Value, "/requires" },
        { Reject, Workflow("status = 'submitted'", Ask, Writes), ProblemCode.Value, "/requires" },
        { Reject, Workflow("status == 'submitted'", """{ "field": "why" }""", $""" {Writes}, "reason": "'No'" """), ProblemCode.Unknown, "/asks/0/field" },
        { Reject, Workflow("status == 'submitted'", $"{Ask}, {Ask}", Writes), ProblemCode.Twice, "/asks/1/field" },
        { Reject, Workflow("status == 'submitted'", """{ "field": "reason" }, { "field": "decidedBy" }""", """ "status": "'rejected'" """), ProblemCode.Value, "/asks/1/field" },
        { Reject, Workflow("status == 'submitted'", Ask, $""" {Writes}, "reason": "'No'" """), ProblemCode.Twice, "/writes/reason" },
        { Reject, Workflow("status == 'submitted'", Ask, $""" {Writes}, "why": "'No'" """), ProblemCode.Unknown, "/writes/why" },
        { Reject, Workflow("status == 'submitted'", Ask, $""" {Writes}, "code": "'A'" """), ProblemCode.Value, "/writes/code" },
        { Reject, Workflow("status == 'submitted'", Ask, """ "status": "'refused'", "decidedBy": "currentUser()" """), ProblemCode.Unknown, "/writes/status" },
        { Reject, Workflow("status == 'submitted'", Ask, """ "status": "", "decidedBy": "currentUser()" """), ProblemCode.Value, "/writes/status" },
        { Reject, Workflow("status == 'submitted'", Ask, Writes).Replace("\"record\": \"permit\"", "\"record\": \"paper\"", StringComparison.Ordinal), ProblemCode.Unknown, "/record" },
        { "workflows/nothing.json", $$"""{ {{Label}}, "record": "permit", "requires": "status == 'submitted'" }""", ProblemCode.Missing, "" },
        { Page, $$"""{ {{Label}}, "content": [{ "show": "record", "of": "permit", "workflows": ["issue"] }] }""", ProblemCode.Unknown, "/content/0/workflows/0" },
        { Permits, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "permit", "opens": "permit", "workflows": ["reject"] }] }""", ProblemCode.Unknown, "/content/0/workflows" },
        { Permits, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "permit", "opens": "permit", "fields": ["code", "why"] }] }""", ProblemCode.Unknown, "/content/0/fields/1" },
        { Permits, $$"""{ {{Label}}, "content": [{ "show": "table", "of": "permit", "opens": "permit", "fields": [] }] }""", ProblemCode.Value, "/content/0/fields" },
        { Officer, """{ "records": [{ "entity": "permit", "may": ["read"] }], "workflows": ["issue"] }""", ProblemCode.Unknown, "/workflows/0" },
        { Officer, """{ "records": [{ "entity": "permit", "may": ["update"] }], "workflows": ["reject"] }""", ProblemCode.Value, "/workflows/0" },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void A_mistake_about_a_workflow_gives_one_problem_at_its_place(string file, string content, ProblemCode code, string place)
    {
        var (application, problems) = Read(new(_files) { [file] = content });

        Assert.Null(application);
        Assert.Equal([(code, file, place)], problems.Select(problem => (problem.Code, problem.File, problem.Place)));
    }

    [Fact]
    public void A_page_runs_only_workflows_of_the_record_that_it_shows()
    {
        var (_, problems) = Read(new(_files)
        {
            ["entities/letter.json"] = $$"""{ {{Label}}, "fields": [{{Code}}] }""",
            ["workflows/send.json"] = $$"""{ {{Label}}, "record": "letter", "requires": "code != 'A'", "asks": [{ "field": "code" }] }""",
            [Page] = $$"""{ {{Label}}, "content": [{ "show": "record", "of": "permit", "workflows": ["reject", "send"] }] }""",
        });

        Assert.Equal([(Page, "/content/0/workflows/1")], problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void A_mistake_in_an_entity_is_not_told_again_for_what_names_its_fields()
    {
        var (_, problems) = Read(new(_files) { [Permit] = Entity(Status, Reason.Replace("\"text\"", "\"txt\"", StringComparison.Ordinal), DecidedBy) });

        Assert.Equal([(Permit, "/fields/2/type")], problems.Select(problem => (problem.File, problem.Place)));
    }

    private const string Code = $$"""{ "name": "code", {{Label}}, "type": "text", "required": true, "unique": true, "maxLength": 9 }""";
    private const string Ask = """{ "field": "reason", "required": true }""";
    private const string Writes = """ "status": "'rejected'", "decidedBy": "currentUser()" """;

    /// <summary>A permit with a code and these fields, which can be updated as long as it is submitted.</summary>
    private static string Entity(params string[] fields) =>
        $$"""{ {{Label}}, "shownBy": ["code"], "updateWhen": "status == 'submitted'", "fields": [{{string.Join(", ", fields.Prepend(Code))}}] }""";

    private static string With(string more) =>
        $$"""{ {{Label}}, {{(more.Contains("shownBy", StringComparison.Ordinal) ? "" : "\"shownBy\": [\"code\"], ")}}{{more}}, "fields": [{{Code}}, {{Status}}, {{Reason}}, {{DecidedBy}}] }""";

    private static string Rows(string field) => $$""" "rows": [{ "name": "lines", {{Label}}, "fields": [{{field}}] }] """;

    private static string Workflow(string requires, string asks, string writes) =>
        $$"""{ {{Label}}, "record": "permit", "requires": "{{requires}}", "asks": [{{asks}}], "writes": { {{writes}} } }""";

    private (Application? Application, IReadOnlyList<Problem> Problems) Read(Dictionary<string, string> files)
    {
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(_folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return ApplicationFolder.Read(_folder);
    }
}
