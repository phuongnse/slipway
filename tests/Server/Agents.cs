namespace Slipway.Tests.Server;

/// <summary>
/// The papers and permits of <see cref="Issuing"/>, with agents who see and change only those of the companies that they
/// act for, and not who proposed a paper. An auditor sees everything and changes nothing. A reviser may change every paper,
/// and sees of it the code, and the company and the lines only where it is of their company.
/// </summary>
internal static class Agents
{
    /// <summary>A company for which the programme keeper acts no more, as others know it.</summary>
    public const string Other = "HIDDENCO";

    public static readonly (string File, string Content)[] Files =
    [
        .. Issuing.Files,
        ("entities/agent.json",
            """
            { "label": { "vi": "Người đại diện", "en": "Agent" }, "sortedBy": ["company"], "members": { "person": "person", "of": "company", "only": "status == 'confirmed'" }, "fields": [
              { "name": "person", "label": { "vi": "Người", "en": "Person" }, "type": "person", "workflowOnly": true },
              { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true },
              { "name": "status", "label": { "vi": "Trạng thái", "en": "Status" }, "type": "choice", "required": true, "workflowOnly": true, "default": "asked", "choices": [
                { "name": "asked", "label": { "vi": "Chờ", "en": "Asked" } }, { "name": "confirmed", "label": { "vi": "Đã xác nhận", "en": "Confirmed" } }, { "name": "ended", "label": { "vi": "Đã hết", "en": "Ended" } }] }] }
            """),
        ("workflows/ask.json",
            """{ "label": { "vi": "Đăng ký", "en": "Ask" }, "record": "agent", "requires": "person == null", "writes": { "person": "currentUser()", "status": "'asked'" } }"""),
        ("roles/agent.json",
            """
            { "records": [
                { "entity": "paper", "may": ["read", "create", "update"], "only": "belongsTo(company)", "fields": ["code", "company", "status", "reason", "lines"] },
                { "entity": "permit", "may": ["read"], "only": "belongsTo(company)", "fields": ["number", "paper", "companyName", "validTo"] },
                { "entity": "company", "may": ["read"], "only": "belongsTo(currentRecord())" }],
              "workflows": ["propose"] }
            """),
        ("roles/reviser.json",
            """
            { "records": [
                { "entity": "paper", "may": ["read"], "fields": ["code"] },
                { "entity": "paper", "may": ["read"], "only": "belongsTo(company)", "fields": ["code", "company", "lines"] },
                { "entity": "paper", "may": ["update"], "fields": ["code", "company", "lines"] },
                { "entity": "company", "may": ["read"] }] }
            """),
        ("roles/auditor.json", """{ "records": [{ "entity": "paper", "may": ["read"] }, { "entity": "permit", "may": ["read"] }, { "entity": "company", "may": ["read"] }] }"""),
    ];

    /// <summary>
    /// Starts it with a paper P1 of company A and a paper P2 of the other one. Both were proposed by the officer and sent
    /// back by the keeper, and have a row for each company. The programme keeper has signed in and acts for A alone.
    /// </summary>
    /// <param name="more">Files that are changed beside these.</param>
    public static Task<Installation> StartAsync(params (string File, string Content)[] more) => StartAsync([], more);

    /// <param name="settings">Those that it has beside the usual ones.</param>
    /// <param name="more">Files that are changed beside these.</param>
    public static async Task<Installation> StartAsync(string[] settings, params (string File, string Content)[] more)
    {
        var slipway = await Installation.StartAsync(null, settings, [.. Files, .. more]);
        (await slipway.SignedInAsync("programme-keeper")).Dispose();
        (await slipway.SignedInAsync("officer")).Dispose();
        await slipway.RunSqlAsync(
            $$"""
            INSERT INTO "app-permits".company (_id, _version, code, name, days) VALUES (gen_random_uuid(), 1, 'A', 'Acme', 90), (gen_random_uuid(), 1, '{{Other}}', 'Hidden', 90);
            INSERT INTO "app-permits".agent (_id, _version, person, company, status)
              SELECT gen_random_uuid(), 1, person.id, company._id, CASE company.code WHEN 'A' THEN 'confirmed' ELSE 'ended' END FROM slipway.person, "app-permits".company WHERE person.name = 'programme-keeper';
            INSERT INTO "app-permits".paper (_id, _version, code, company, status, "proposedBy")
              SELECT gen_random_uuid(), 2, CASE company.code WHEN 'A' THEN 'P1' ELSE 'P2' END, company._id, 'submitted', person.id FROM slipway.person, "app-permits".company WHERE person.name = 'officer';
            INSERT INTO "app-permits"."paper.lines" (_id, _record, _position, company, days)
              SELECT gen_random_uuid(), paper._id, CASE company.code WHEN 'A' THEN 0 ELSE 1 END, company._id, 7 FROM "app-permits".paper, "app-permits".company;
            INSERT INTO "app-permits".permit (_id, _version, number, paper, company, "companyName", "validFrom", "validTo")
              SELECT gen_random_uuid(), 1, 'GP-' || code, paper._id, company, code, '2027-01-01', '2027-03-31' FROM "app-permits".paper;
            INSERT INTO slipway.history (record, version, application, entity, person, changes, workflow)
              SELECT paper._id, 1, 'permits', 'paper', person.id, jsonb_build_object('proposedBy', jsonb_build_object('old', NULL, 'new', person.id), 'company', jsonb_build_object('old', other._id, 'new', paper.company)), 'propose'
                FROM "app-permits".paper, slipway.person, "app-permits".company other WHERE person.name = 'officer' AND other.code = '{{Other}}';
            INSERT INTO slipway.history (record, version, application, entity, person, changes, workflow)
              SELECT paper._id, 2, 'permits', 'paper', person.id, '{}', 'send-back' FROM "app-permits".paper, slipway.person WHERE person.name = 'programme-keeper'
            """);
        return slipway;
    }

    /// <returns>The id of the record of an entity that has this in a field.</returns>
    public static async Task<string> IdAsync(Installation slipway, string entity, string field, string value) =>
        Assert.Single(await slipway.ReadSqlAsync($"""SELECT _id::text FROM "app-permits"."{entity}" WHERE "{field}" = '{value}'"""));
}
