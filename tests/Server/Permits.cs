namespace Slipway.Tests.Server;

/// <summary>
/// The small application of the tests with permits that have rows and a page of their own. Each row has a company, which
/// stands in one row of a permit only, and days. Officers enter permits, and a programme keeper may only look at them.
/// </summary>
internal static class Permits
{
    private static readonly (string File, string Content)[] _files =
    [
        ("entities/company.json",
            """
            { "label": { "vi": "A", "en": "A" }, "shownBy": ["code"], "fields": [
              { "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text", "required": true }] }
            """),
        ("entities/permit.json",
            """
            { "label": { "vi": "Giấy phép", "en": "Permit" }, "shownBy": ["number"], "fields": [
              { "name": "number", "label": { "vi": "Số", "en": "Number" }, "type": "autoNumber", "format": "GP-{000}" },
              { "name": "note", "label": { "vi": "Ghi chú", "en": "Note" }, "type": "text", "maxLength": 10 }],
              "rows": [{ "name": "lines", "label": { "vi": "Dòng", "en": "Lines" }, "required": true, "fields": [
                { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true, "unique": true },
                { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": 1, "max": 9000, "required": true }] }] }
            """),
        ("pages/companies.json", """{ "label": { "vi": "Giấy phép", "en": "Permits" }, "content": [{ "show": "table", "of": "permit", "opens": "permit" }] }"""),
        ("pages/permit.json", """{ "label": { "vi": "Giấy phép", "en": "Permit" }, "content": [{ "show": "record", "of": "permit", "actions": ["create", "update"] }] }"""),
        ("roles/officer.json", """{ "records": [{ "entity": "permit", "may": ["read", "create", "update"] }, { "entity": "company", "may": ["read"] }] }"""),
        ("roles/programme-keeper.json", """{ "records": [{ "entity": "permit", "may": ["read"] }, { "entity": "company", "may": ["read"] }] }"""),
    ];

    /// <summary>With the companies C1 to C5, and no permit yet.</summary>
    public static async Task<Installation> StartAsync()
    {
        var slipway = await Installation.StartAsync(changes: _files);
        await slipway.RunSqlAsync("""INSERT INTO "app-permits".company SELECT gen_random_uuid(), 1, 'C' || n FROM generate_series(1, 5) n""");
        return slipway;
    }

    /// <summary>Adds the permit GP-001 around Slipway, with a row for each of these companies, whose days are 1, 2 and so on.</summary>
    public static async Task<Guid> AddAsync(Installation slipway, params string[] companies)
    {
        await slipway.RunSqlAsync("""INSERT INTO "app-permits".permit VALUES (gen_random_uuid(), 1, 'GP-001')""");
        foreach (var (index, company) in companies.Index())
        {
            await slipway.RunSqlAsync(
                $"""
                INSERT INTO "app-permits"."permit.lines" (_id, _record, _position, company, days)
                SELECT gen_random_uuid(), permit._id, {index}, company._id, {index + 1} FROM "app-permits".permit, "app-permits".company WHERE company.code = '{company}'
                """);
        }

        return Guid.Parse(Assert.Single(await slipway.ReadSqlAsync("""SELECT _id::text FROM "app-permits".permit""")));
    }

    /// <returns>The rows of all permits in their order, as "company days".</returns>
    public static Task<IReadOnlyList<string>> RowsAsync(Installation slipway) => slipway.ReadSqlAsync(
        """SELECT company.code || ' ' || days FROM "app-permits"."permit.lines" JOIN "app-permits".company ON company = company._id ORDER BY _record, _position""");
}
