namespace Slipway.Tests.Server;

/// <summary>
/// The small application of the tests with permits that take steps. Officers enter one, and refuse it with a reason of
/// several lines or propose it, which asks for nothing. A programme keeper may only look at them.
/// </summary>
internal static class Steps
{
    private static readonly (string File, string Content)[] _files =
    [
        ("entities/permit.json",
            """
            { "label": { "vi": "Giấy phép", "en": "Permit" }, "shownBy": ["code"], "updateWhen": "status == 'submitted'", "fields": [
              { "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text", "required": true, "maxLength": 9 },
              { "name": "status", "label": { "vi": "Trạng thái", "en": "Status" }, "type": "choice", "required": true, "workflowOnly": true, "default": "submitted", "choices": [
                { "name": "submitted", "label": { "vi": "Đã nộp", "en": "Submitted" } }, { "name": "proposed", "label": { "vi": "Chờ", "en": "Proposed" } },
                { "name": "refused", "label": { "vi": "Bị từ chối", "en": "Refused" } }] },
              { "name": "reason", "label": { "vi": "Lý do", "en": "Reason" }, "type": "text", "multiline": true, "maxLength": 20, "workflowOnly": true },
              { "name": "decidedBy", "label": { "vi": "Ai quyết định", "en": "Decided by" }, "type": "person", "workflowOnly": true }] }
            """),
        ("workflows/propose.json", """{ "label": { "vi": "Đề nghị", "en": "Propose" }, "record": "permit", "requires": "status == 'submitted'", "writes": { "status": "'proposed'" } }"""),
        ("workflows/refuse.json",
            """
            { "label": { "vi": "Từ chối", "en": "Refuse" }, "record": "permit", "requires": "status != 'refused'", "asks": [{ "field": "reason", "required": true }],
              "writes": { "status": "'refused'", "decidedBy": "currentUser()" } }
            """),
        ("pages/companies.json", """{ "label": { "vi": "Giấy phép", "en": "Permits" }, "content": [{ "show": "table", "of": "permit", "opens": "permit", "fields": ["status", "code"] }] }"""),
        ("pages/permit.json", """{ "label": { "vi": "Giấy phép", "en": "Permit" }, "content": [{ "show": "record", "of": "permit", "actions": ["create", "update"], "workflows": ["refuse", "propose"] }] }"""),
        ("roles/officer.json", """{ "records": [{ "entity": "permit", "may": ["read", "create", "update"] }], "workflows": ["propose", "refuse"] }"""),
        ("roles/programme-keeper.json", """{ "records": [{ "entity": "permit", "may": ["read"] }] }"""),
    ];

    public static Task<Installation> StartAsync() => Installation.StartAsync(changes: _files);

    /// <summary>Adds the permit A1 around Slipway, which is submitted.</summary>
    /// <returns>Its id.</returns>
    public static async Task<Guid> AddAsync(Installation slipway)
    {
        var id = Guid.NewGuid();
        await slipway.RunSqlAsync($"""INSERT INTO "app-permits".permit (_id, _version, code, status) VALUES ('{id}', 1, 'A1', 'submitted')""");
        return id;
    }
}
