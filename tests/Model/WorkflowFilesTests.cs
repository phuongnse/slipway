using Slipway.Model;
using Slipway.Model.Expressions;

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
        ["sites/office.json"] = $$"""{ {{Label}}, "signIn": "staff", "pages": ["permits"] }""",
        ["sign-ins/staff.json"] = $$"""{ {{Label}} }""",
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
        Assert.Equal([("status", "rejected"), ("decidedBy", somebody)], reject.Value.Writes.Select(write => (write.Key, write.Value.ValueOf(new Situation(submitted, somebody)))));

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
        { Permit, Entity(Status.Replace("\"required\"", "\"unique\": true, \"required\"", StringComparison.Ordinal), Reason.Replace("\"text\", \"maxLength\": 100, \"multiline\": true", "\"integer\", \"min\": 1, \"max\": 2", StringComparison.Ordinal), DecidedBy), ProblemCode.Value, "/fields/1" },
        { Permit, Entity(Status, Reason, DecidedBy, $$"""{ "name": "validTo", {{Label}}, "type": "date" }"""), ProblemCode.Value, "/fields/4" },
        { Permit, With(Rows($$"""{ "name": "day", {{Label}}, "type": "date" }""")), ProblemCode.Value, "/rows/0/fields/0" },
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

    [Fact]
    public void A_field_that_only_workflows_write_can_be_required_without_a_default_as_long_as_nobody_adds_records()
    {
        var files = new Dictionary<string, string>(_files) { [Permit] = Entity(Status.Replace(", \"default\": \"submitted\"", "", StringComparison.Ordinal), Reason, DecidedBy) };

        Assert.Empty(Read(files).Problems);

        files[Officer] = """{ "records": [{ "entity": "permit", "may": ["read", "create"] }], "workflows": ["reject"] }""";
        Assert.Equal([(Permit, "/fields/1")], Read(files).Problems.Select(problem => (problem.File, problem.Place)));
    }

    [Fact]
    public void A_workflow_says_which_record_it_creates_with_which_rows()
    {
        var (application, problems) = Read(Issuing(Values, Lines));

        Assert.Empty(problems);
        var made = Assert.Single(application!.Workflows["issue"].Creates);
        Assert.Equal("card", made.Entity);
        Assert.Equal(["paper", "holder", "until"], made.Values.Keys);
        Assert.Equal([new Through("holder", "code")], made.Values["holder"].Named);
        var (kind, (each, values)) = Assert.Single(made.Rows);
        Assert.Equal(("items", "lines"), (kind, each));
        Assert.Equal(["what"], values.Keys);
    }

    /// <summary>What a workflow gives the record that it creates and its rows, and the one problem that comes of it with its place.</summary>
    public static TheoryData<string, string, ProblemCode, string> WrongCreations => new()
    {
        { """ "paper": "currentRecord()", "holder": "holder.code" """, Lines, ProblemCode.Missing, "/values" },
        { $""" {Values}, "why": "'No'" """, Lines, ProblemCode.Unknown, "/values/why" },
        { $""" {Values}, "number": "'1'" """, Lines, ProblemCode.Value, "/values/number" },
        { Values.Replace("currentRecord()", "other", StringComparison.Ordinal), Lines, ProblemCode.Value, "/values/paper" },
        { Values.Replace("holder.code", "holder.name", StringComparison.Ordinal), Lines, ProblemCode.Unknown, "/values/holder" },
        { Values.Replace("holder.days - 1", "holder.days - 90000", StringComparison.Ordinal), Lines, ProblemCode.Value, "/values/until" },
        { Values, """ "others": { "each": "lines", "values": { "what": "what" } }, """ + Lines, ProblemCode.Unknown, "/rows/others" },
        { Values, Lines.Replace("\"each\": \"lines\"", "\"each\": \"rows\"", StringComparison.Ordinal), ProblemCode.Unknown, "/rows/items/each" },
        { Values, Lines.Replace("\"each\": \"lines\"", "\"each\": \"notes\"", StringComparison.Ordinal), ProblemCode.Value, "/rows/items/each" },
        { Values, """ "items": { "each": "lines", "values": { } } """, ProblemCode.Missing, "/rows/items/values" },
        { Values, """ "items": { "each": "lines", "values": { "what": "'The same'" } } """, ProblemCode.Value, "/rows/items/values/what" },
        { Values, """ "items": { "each": "lines", "values": { "what": "code" } } """, ProblemCode.Unknown, "/rows/items/values/what" },
    };

    [Theory]
    [MemberData(nameof(WrongCreations))]
    public void A_record_that_a_workflow_could_not_create_is_told_at_the_start(string values, string rows, ProblemCode code, string place)
    {
        var (_, problems) = Read(Issuing(values, rows));

        Assert.Equal([(code, "workflows/issue.json", $"/creates/0{place}")], problems.Select(problem => (problem.Code, problem.File, problem.Place)));
    }

    [Fact]
    public void Rows_that_a_created_record_has_to_have_are_missed_when_nothing_makes_them()
    {
        var files = Issuing(Values, Lines);
        files["workflows/issue.json"] = files["workflows/issue.json"].Replace("\"rows\"", "\"row\"", StringComparison.Ordinal);

        Assert.Equal(
            [(ProblemCode.Missing, "/creates/0"), (ProblemCode.Unknown, "/creates/0/row")],
            Read(files).Problems.Select(problem => (problem.Code, problem.Place)));
    }

    [Fact]
    public void A_workflow_cannot_create_twice_what_may_be_there_once_for_a_record()
    {
        const string Files = "workflows/issue.json";
        var files = Issuing(Values, Lines);
        var one = files[Files][files[Files].IndexOf("{ \"entity\"", StringComparison.Ordinal)..files[Files].LastIndexOf(']')];
        files[Files] = files[Files].Replace(one, $"{one}, {one}", StringComparison.Ordinal);

        Assert.Equal([(ProblemCode.Twice, "/creates/1")], Read(files).Problems.Select(problem => (problem.Code, problem.Place)));
    }

    [Fact]
    public void A_mistake_in_an_entity_is_not_told_again_for_what_is_created_from_it()
    {
        foreach (var (entity, name) in new[] { ("company", "days"), ("paper", "holder"), ("card", "until") })
        {
            var files = Issuing(Values, Lines);
            var file = $"entities/{entity}.json";
            files[file] = files[file].Replace($"\"name\": \"{name}\", ", $"\"name\": \"{name}\", \"colour\": \"red\", ", StringComparison.Ordinal);

            Assert.Equal([file], Read(files).Problems.Select(problem => problem.File));
        }
    }

    private const string Values = """ "paper": "currentRecord()", "holder": "holder.code", "until": "addDays(today(), holder.days - 1)" """;
    private const string Lines = """ "items": { "each": "lines", "values": { "what": "what" } } """;

    /// <summary>A paper of a company with lines, and a workflow that creates a card from it with these values and rows.</summary>
    private static Dictionary<string, string> Issuing(string values, string rows) => new()
    {
        ["application.json"] = _files["application.json"],
        ["entities/company.json"] = $$"""{ {{Label}}, "shownBy": ["code"], "fields": [{{Code}}, { "name": "days", {{Label}}, "type": "integer", "min": 1, "max": 90, "required": true }] }""",
        ["entities/paper.json"] = $$"""
            { {{Label}}, "shownBy": ["code"], "fields": [{{Code}}, { "name": "holder", {{Label}}, "type": "reference", "to": "company", "required": true }, { "name": "other", {{Label}}, "type": "reference", "to": "paper", "required": true }],
              "rows": [{ "name": "lines", {{Label}}, "required": true, "fields": [{ "name": "what", {{Label}}, "type": "text", "required": true, "unique": true, "maxLength": 9 }] },
                { "name": "notes", {{Label}}, "fields": [{ "name": "what", {{Label}}, "type": "text", "required": true, "unique": true, "maxLength": 9 }] }] }
            """,
        ["entities/card.json"] = $$"""
            { {{Label}}, "fields": [{ "name": "number", {{Label}}, "type": "autoNumber", "format": "{0}" }, { "name": "paper", {{Label}}, "type": "reference", "to": "paper", "required": true, "unique": true, "workflowOnly": true },
              { "name": "holder", {{Label}}, "type": "text", "required": true, "maxLength": 9 }, { "name": "until", {{Label}}, "type": "date", "required": true, "workflowOnly": true }],
              "rows": [{ "name": "items", {{Label}}, "required": true, "fields": [{ "name": "what", {{Label}}, "type": "text", "required": true, "unique": true, "maxLength": 9 }] }] }
            """,
        ["workflows/issue.json"] = $$"""{ {{Label}}, "record": "paper", "requires": "code != 'A'", "creates": [{ "entity": "card", "values": { {{values}} }, "rows": { {{rows}} } }] }""",
    };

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

        var (application, _, problems) = ApplicationFolder.Read(_folder);
        return (application, problems);
    }
}
