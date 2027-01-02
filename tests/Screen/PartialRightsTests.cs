using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

/// <summary>What somebody sees on the screen whose role shows only a part.</summary>
public sealed class PartialRightsTests
{
    [Fact]
    public async Task What_somebody_may_not_see_is_left_out_or_said_to_be_hidden()
    {
        await using var slipway = await Agents.StartAsync();
        (await slipway.SignedInAsync("programme-keeper", "agent")).Dispose();
        await using var agent = await OpenPage.SignInAsync(slipway, "programme-keeper");

        await agent.Page.GotoAsync("/apps/permits/office/companies");
        await Expect(agent.Page.Locator("tbody tr[data-row-key]")).ToHaveCountAsync(1);
        await Expect(agent.Page.GetByRole(AriaRole.Columnheader)).ToHaveTextAsync(["Code", "Company", "Status", "Reason"]);
        await agent.Page.GetByRole(AriaRole.Link, new() { Name = "P1", Exact = true }).ClickAsync();

        // The second row refers to a company of others.
        await Expect(agent.Page.GetByRole(AriaRole.Table, new() { Name = "Lines" }).Locator("tbody tr[data-row-key]")).ToContainTextAsync(["A", "(not for you to see)"]);
        await Expect(agent.Row("Propose").GetByText("Somebody else", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(agent.Row("Send back").GetByText("programme-keeper", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(agent.Page.GetByText("Proposed by")).ToBeHiddenAsync();

        await agent.Page.GotoAsync($"/apps/permits/office/paper/{await Agents.IdAsync(slipway, "paper", "code", "P2")}");
        await Expect(agent.Page.GetByText("This is no longer there.")).ToBeVisibleAsync();
        await Expect(agent.Page.GetByText("P2")).ToBeHiddenAsync();
    }

    /// <summary>
    /// A reviser may change every paper, and sees of P2, which is of another company, only the code. P1 is of theirs, until
    /// somebody else gives it to that company too.
    /// </summary>
    [Fact]
    public async Task A_form_leaves_what_is_hidden_of_a_record_as_it_is()
    {
        await using var slipway = await Agents.StartAsync();
        (await slipway.SignedInAsync("programme-keeper", "reviser")).Dispose();
        await using var reviser = await OpenPage.SignInAsync(slipway, "programme-keeper");
        var code = reviser.Page.GetByLabel("Code");
        var company = reviser.Page.GetByRole(AriaRole.Combobox, new() { Name = "Company", Exact = true });
        var lines = reviser.Page.GetByRole(AriaRole.Table, new() { Name = "Lines" });
        async Task<string> ChangeAsync(string paper)
        {
            var id = await Agents.IdAsync(slipway, "paper", "code", paper);
            await reviser.Page.GotoAsync($"/apps/permits/office/paper/{id}/change");
            return id;
        }

        await ChangeAsync("P2");
        await code.FillAsync("P3");
        await Expect(company).ToHaveCountAsync(0);
        await Expect(lines).ToHaveCountAsync(0);
        await Expect(reviser.Button("Add row")).ToHaveCountAsync(0);
        await reviser.Button("Save").ClickAsync();
        await Expect(reviser.Page.GetByRole(AriaRole.Heading, new() { Name = "P3" })).ToBeVisibleAsync();

        var own = await ChangeAsync("P1");
        await Expect(lines).ToBeVisibleAsync();
        await slipway.RunSqlAsync(
            $"""UPDATE "app-permits".paper SET _version = _version + 1, company = (SELECT _id FROM "app-permits".company WHERE code = '{Agents.Other}') WHERE _id = '{own}'""");
        await code.FillAsync("P4");
        await reviser.Button("Save").ClickAsync();
        await Expect(company).ToHaveCountAsync(0);
        await Expect(lines).ToHaveCountAsync(0);
        await code.FillAsync("P4");
        await reviser.Button("Save").ClickAsync();
        await Expect(reviser.Page.GetByRole(AriaRole.Heading, new() { Name = "P4" })).ToBeVisibleAsync();

        Assert.Equal([$"P3 {Agents.Other} 2", $"P4 {Agents.Other} 2"], await slipway.ReadSqlAsync(
            """
            SELECT paper.code || ' ' || company.code || ' ' || (SELECT count(*) FROM "app-permits"."paper.lines" WHERE _record = paper._id)
              FROM "app-permits".paper JOIN "app-permits".company ON company._id = paper.company ORDER BY paper.code
            """));
    }

    /// <summary>
    /// A clerk reads more than they can enter: a note only when they change a paper, its company only when they add it, and
    /// extras never. The lines they can change only of P1.
    /// </summary>
    [Fact]
    public async Task A_form_asks_only_for_what_can_be_entered_in_it()
    {
        await using var slipway = await Agents.StartAsync(
            ("entities/paper.json",
                """
                { "label": { "vi": "Đơn", "en": "Paper" }, "shownBy": ["code"], "updateWhen": "status == 'submitted'", "fields": [
                  { "name": "code", "label": { "vi": "Mã", "en": "Code" }, "type": "text", "required": true, "maxLength": 9 },
                  { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true },
                  { "name": "note", "label": { "vi": "Ghi", "en": "Note" }, "type": "text", "maxLength": 20 },
                  { "name": "status", "label": { "vi": "Trạng thái", "en": "Status" }, "type": "choice", "required": true, "workflowOnly": true, "default": "submitted", "choices": [
                    { "name": "submitted", "label": { "vi": "Đã nộp", "en": "Submitted" } }, { "name": "proposed", "label": { "vi": "Chờ", "en": "Proposed" } },
                    { "name": "issued", "label": { "vi": "Đã cấp", "en": "Issued" } }] },
                  { "name": "proposedBy", "label": { "vi": "Người đề nghị", "en": "Proposed by" }, "type": "person", "workflowOnly": true },
                  { "name": "reason", "label": { "vi": "Lý do", "en": "Reason" }, "type": "text", "maxLength": 20, "workflowOnly": true }],
                  "rows": [
                    { "name": "lines", "label": { "vi": "Dòng", "en": "Lines" }, "required": true, "fields": [
                      { "name": "company", "label": { "vi": "Công ty", "en": "Company" }, "type": "reference", "to": "company", "required": true, "unique": true },
                      { "name": "days", "label": { "vi": "Số ngày", "en": "Days" }, "type": "integer", "min": 1, "max": 90 },
                      { "name": "remark", "label": { "vi": "Ghi chú", "en": "Remark" }, "type": "text", "multiline": true }] },
                    { "name": "extras", "label": { "vi": "Thêm", "en": "Extras" }, "fields": [
                      { "name": "text", "label": { "vi": "Chữ", "en": "Text" }, "type": "text" }] }] }
                """),
            ("roles/clerk.json",
                """
                { "records": [
                    { "entity": "paper", "may": ["read"], "only": "belongsTo(company)", "fields": ["code", "company", "note", "status", "lines", "extras"] },
                    { "entity": "paper", "may": ["create"], "only": "belongsTo(company)", "fields": ["code", "company", "lines"] },
                    { "entity": "paper", "may": ["update"], "only": "belongsTo(company)", "fields": ["code", "note"] },
                    { "entity": "paper", "may": ["update"], "only": "code == 'P1'", "fields": ["lines"] },
                    { "entity": "company", "may": ["read"], "only": "belongsTo(currentRecord())" }] }
                """));
        (await slipway.SignedInAsync("programme-keeper", "clerk")).Dispose();
        await using var clerk = await OpenPage.SignInAsync(slipway, "programme-keeper");
        var lines = clerk.Page.GetByRole(AriaRole.Table, new() { Name = "Lines" });

        await clerk.Page.GotoAsync("/apps/permits/office/paper/new");
        await clerk.Page.GetByLabel("Code").FillAsync("N1");
        // A screen reader does not hear the mark of a required field, which GetByLabel would.
        var company = clerk.Page.GetByRole(AriaRole.Combobox, new() { Name = "Company", Exact = true });
        await ChooseCompanyAsync(company);
        await ChooseCompanyAsync(clerk.Page.GetByLabel("Company, row 1"));
        await Expect(clerk.Page.GetByLabel("Note")).ToHaveCountAsync(0);
        await clerk.Button("Save").ClickAsync();
        await Expect(clerk.Page.GetByRole(AriaRole.Heading, new() { Name = "N1" })).ToBeVisibleAsync();

        // Nothing says that the lines of N1 may be changed, and what is not touched need not be.
        await clerk.Page.GetByRole(AriaRole.Link, new() { Name = "Change", Exact = true }).ClickAsync();
        await clerk.Page.GetByLabel("Note").FillAsync("Urgent");
        await Expect(company).ToHaveCountAsync(0);
        await Expect(lines).ToBeVisibleAsync();
        await Expect(clerk.Page.GetByText("Extras")).ToHaveCountAsync(0);
        await clerk.Button("Save").ClickAsync();

        await Expect(clerk.Page.GetByRole(AriaRole.Heading, new() { Name = "N1" })).ToBeVisibleAsync();
        // The history below has it too, with more around it.
        await Expect(clerk.Page.GetByText("Urgent", new() { Exact = true })).ToBeVisibleAsync();
        Assert.Equal(["N1 Urgent 1"], await slipway.ReadSqlAsync(
            """SELECT code || ' ' || note || ' ' || (SELECT count(*) FROM "app-permits"."paper.lines" WHERE _record = paper._id) FROM "app-permits".paper WHERE code = 'N1'"""));
        clerk.HasNoComplaints();

        async Task ChooseCompanyAsync(ILocator field)
        {
            await field.FillAsync("A");
            var offered = clerk.Page.Locator(".ant-select-dropdown:visible .ant-select-item-option");
            await Expect(offered).ToHaveTextAsync(["A"]);
            await offered.ClickAsync();
            // It closes slowly, and would be taken for the list of the next field.
            await Expect(offered).ToHaveCountAsync(0);
        }
    }
}
