using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

public class ApplicantsTests
{
    [Fact]
    public async Task Somebody_from_a_company_follows_its_applications_as_soon_as_it_is_there()
    {
        await using var slipway = await Installation.StartSampleAsync();
        await using var applicant = await OpenPage.SignInAsync(slipway, "first-company", address: "/apps/trade-permits/companies");
        await Expect(applicant.Page.GetByText("“Company” DN-0001 is not here yet.")).ToBeVisibleAsync();

        await slipway.RunSqlAsync(
            """
            INSERT INTO "app-trade-permits".company (_id, _version, code, name) VALUES (gen_random_uuid(), 1, 'DN-0001', 'First'), (gen_random_uuid(), 1, 'DN-0002', 'Second');
            INSERT INTO "app-trade-permits".programme (_id, _version, name, direction, days) VALUES (gen_random_uuid(), 1, 'Coffee', 'export', 90);
            INSERT INTO "app-trade-permits".application (_id, _version, number, company, programme, status, reason, assessment)
              SELECT gen_random_uuid(), 1, 'D-' || company.code, company._id, programme._id, 'rejected', 'Too late', 'For officers only' FROM "app-trade-permits".company, "app-trade-permits".programme
            """);
        await applicant.Page.ReloadAsync();

        await Expect(applicant.FirstCells).ToHaveTextAsync(["D-DN-0001"]);
        await applicant.Page.GetByRole(AriaRole.Link, new() { Name = "D-DN-0001" }).ClickAsync();
        await Expect(applicant.Page.GetByText("Too late")).ToBeVisibleAsync();
        await Expect(applicant.Page.GetByText("Assessment")).ToHaveCountAsync(0);
        await Expect(applicant.Page.GetByRole(AriaRole.Button)).ToHaveTextAsync(["Sign out"]);
        applicant.HasNoComplaints();
    }

    [Fact]
    public async Task Somebody_from_a_company_enters_an_application_and_completes_it()
    {
        await using var slipway = await Installation.StartSampleAsync();
        await slipway.RunSqlAsync(
            """
            INSERT INTO "app-trade-permits".company (_id, _version, code, name) VALUES (gen_random_uuid(), 1, 'DN-0001', 'First');
            INSERT INTO "app-trade-permits".programme (_id, _version, name, direction, days) VALUES (gen_random_uuid(), 1, 'Coffee', 'export', 90);
            INSERT INTO "app-trade-permits".product (_id, _version, code, name) VALUES (gen_random_uuid(), 1, 'P', 'Beans')
            """);
        await using var applicant = await OpenPage.SignInAsync(slipway, "first-company", address: "/apps/trade-permits/companies");
        var page = applicant.Page;

        // The company is there already, so nobody chooses it.
        await page.GetByRole(AriaRole.Link, new() { Name = "Add" }).ClickAsync();
        await Expect(page.Locator(".ant-select").Filter(new() { Has = page.GetByLabel("Company") }).Locator(".ant-select-content")).ToHaveTextAsync("DN-0001 · First");
        await ChooseAsync("Programme", "Coffee");
        await ChooseAsync("Product, row 1", "P · Beans");
        await page.GetByLabel("Quantity (kg), row 1").FillAsync("5");
        await applicant.Button("Save").ClickAsync();
        await Expect(page.GetByText("Submitted", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Change" })).ToHaveCountAsync(0);

        await slipway.RunSqlAsync("""UPDATE "app-trade-permits".application SET status = 'incomplete', missing = 'How much is it?', _version = 2""");
        await page.ReloadAsync();
        await Expect(page.GetByText("How much is it?")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Change" }).ClickAsync();
        await Expect(page.GetByLabel("Quantity (kg), row 1")).ToHaveValueAsync("5");
        await Expect(page.GetByLabel("Company")).ToHaveCountAsync(0);
        var late = await page.Context.NewPageAsync();
        await late.GotoAsync(page.Url);
        await Expect(late.GetByLabel("Quantity (kg), row 1")).ToHaveValueAsync("5");
        await page.GetByLabel("Quantity (kg), row 1").FillAsync("6");
        await applicant.Button("Save").ClickAsync();
        await applicant.Button("Submit again").ClickAsync();
        await applicant.Dialog.GetByRole(AriaRole.Button, new() { Name = "Submit again" }).ClickAsync();

        await Expect(page.GetByText("Submitted", new() { Exact = true })).ToBeVisibleAsync();

        // A colleague who still has the form open is told that it is too late, and not that they may not do it.
        await late.GetByLabel("Quantity (kg), row 1").FillAsync("7");
        await late.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(late.GetByText("This cannot be done now, since the record has changed.")).ToBeVisibleAsync();
        Assert.Equal(["submitted 6"], await slipway.ReadSqlAsync(
            """SELECT status || ' ' || quantity FROM "app-trade-permits".application JOIN "app-trade-permits"."application.lines" ON _record = application._id"""));
        applicant.HasNoComplaints();

        async Task ChooseAsync(string field, string text)
        {
            await page.GetByLabel(field).FillAsync(text[..1]);
            await page.Locator(".ant-select-item-option").Filter(new() { HasText = text }).ClickAsync();
        }
    }
}
