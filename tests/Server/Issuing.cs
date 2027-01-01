namespace Slipway.Tests.Server;

/// <summary>
/// The small application of the tests with papers, from which permits are issued. A paper is for a company and has rows
/// with a company, days and a remark of several lines. Somebody proposes it, and somebody else issues the permit or sends
/// the paper back with a reason. Officers and programme keepers may do the same. What waits for each has a list of its own.
/// </summary>
internal static class Issuing
{
    private const string Both =
        """
        { "records": [{ "entity": "paper", "may": ["read", "create", "update"] }, { "entity": "permit", "may": ["read"] }, { "entity": "company", "may": ["read", "create", "update"] }],
          "workflows": ["propose", "issue", "send-back"] }
        """;

    public static readonly (string File, string Content)[] Files =
    [
        ("entities/company.json",
            """
            { "label": { "vi": "Công ty", "en": "Company" }, "shownBy": ["code"], "fields": [
              { "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text", "required": true, "maxLength": 9 },
              { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true, "maxLength": 20 },
              { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": 1, "max": 3650, "required": true }] }
            """),
        ("entities/paper.json",
            """
            { "label": { "vi": "Đơn", "en": "Paper" }, "shownBy": ["code"], "updateWhen": "status == 'submitted'", "fields": [
              { "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text", "required": true, "maxLength": 9 },
              { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true },
              { "name": "status", "label": { "vi": "Trạng thái", "en": "Status" }, "type": "choice", "required": true, "workflowOnly": true, "default": "submitted", "choices": [
                { "name": "submitted", "label": { "vi": "Đã nộp", "en": "Submitted" } }, { "name": "proposed", "label": { "vi": "Chờ", "en": "Proposed" } },
                { "name": "issued", "label": { "vi": "Đã cấp", "en": "Issued" } }] },
              { "name": "proposedBy", "label": { "vi": "Người đề nghị", "en": "Proposed by" }, "type": "person", "workflowOnly": true },
              { "name": "reason", "label": { "vi": "Lý do", "en": "Reason" }, "type": "text", "maxLength": 20, "workflowOnly": true }],
              "rows": [{ "name": "lines", "label": { "vi": "Dòng", "en": "Lines" }, "required": true, "fields": [
                { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true, "unique": true },
                { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": 1, "max": 90 },
                { "name": "remark", "label": { "vi": "Ghi chú", "en": "Remark" }, "type": "text", "multiline": true }] }] }
            """),
        ("entities/permit.json",
            """
            { "label": { "vi": "Giấy phép", "en": "Permit" }, "shownBy": ["number"], "sortedBy": ["number", "validTo"], "fields": [
              { "name": "number", "label": { "vi": "Số", "en": "Number" }, "type": "autoNumber", "format": "GP-{000}" },
              { "name": "paper", "label": { "vi": "Đơn", "en": "Paper" }, "type": "reference", "to": "paper", "required": true, "unique": true, "workflowOnly": true },
              { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true, "workflowOnly": true },
              { "name": "companyName", "label": { "vi": "Tên khi cấp", "en": "Name when issued" }, "type": "text", "required": true, "maxLength": 20, "workflowOnly": true },
              { "name": "validFrom", "label": { "vi": "Từ ngày", "en": "Valid from" }, "type": "date", "required": true, "workflowOnly": true },
              { "name": "validTo", "label": { "vi": "Đến hết ngày", "en": "Valid to" }, "type": "date", "required": true, "workflowOnly": true }],
              "rows": [{ "name": "parts", "label": { "vi": "Phần", "en": "Parts" }, "required": true, "fields": [
                { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true, "unique": true },
                { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true, "maxLength": 20 },
                { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": 1, "max": 90 }] }] }
            """),
        ("workflows/propose.json",
            """
            { "label": { "vi": "Đề nghị", "en": "Propose" }, "record": "paper", "requires": "status == 'submitted'",
              "writes": { "status": "'proposed'", "proposedBy": "currentUser()", "reason": "null" } }
            """),
        ("workflows/send-back.json",
            """
            { "label": { "vi": "Trả lại", "en": "Send back" }, "record": "paper", "requires": "status == 'proposed' and proposedBy != currentUser()",
              "asks": [{ "field": "reason", "required": true }], "writes": { "status": "'submitted'", "proposedBy": "null" } }
            """),
        ("workflows/issue.json",
            """
            { "label": { "vi": "Cấp phép", "en": "Issue" }, "record": "paper", "requires": "status == 'proposed' and proposedBy != currentUser()", "writes": { "status": "'issued'" },
              "creates": [{ "entity": "permit",
                "values": { "paper": "currentRecord()", "company": "company", "companyName": "company.name", "validFrom": "today()", "validTo": "addDays(today(), company.days - 1)" },
                "rows": { "parts": { "each": "lines", "values": { "company": "company", "name": "company.name", "days": "days" } } } }] }
            """),
        ("pages/to-propose.json", """{ "label": { "vi": "Chờ đề nghị", "en": "To propose" }, "content": [{ "show": "table", "of": "paper", "only": "status == 'submitted'", "opens": "paper" }] }"""),
        ("pages/to-decide.json", """{ "label": { "vi": "Chờ quyết định", "en": "To decide" }, "content": [{ "show": "table", "of": "paper", "only": "status == 'proposed' and proposedBy != currentUser()", "opens": "paper" }] }"""),
        ("pages/companies.json", """{ "label": { "vi": "Đơn", "en": "Papers" }, "content": [{ "show": "table", "of": "paper", "opens": "paper" }] }"""),
        ("pages/paper.json", """{ "label": { "vi": "Đơn", "en": "Paper" }, "content": [{ "show": "record", "of": "paper", "actions": ["create", "update"], "workflows": ["propose", "issue", "send-back"] }] }"""),
        ("pages/permits.json", """{ "label": { "vi": "Giấy phép", "en": "Permits" }, "content": [{ "show": "table", "of": "permit", "opens": "permit", "fields": ["number", "companyName", "validTo"] }] }"""),
        ("pages/permit.json", """{ "label": { "vi": "Giấy phép", "en": "Permit" }, "content": [{ "show": "record", "of": "permit" }] }"""),
        ("sites/office.json", """{ "label": { "vi": "Văn phòng", "en": "Office" }, "signIn": "officers", "pages": ["to-propose", "to-decide", "companies", "permits"] }"""),
        ("roles/officer.json", Both),
        ("roles/programme-keeper.json", Both),
    ];
}
