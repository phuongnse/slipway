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
        await using var applicant = await OpenPage.SignInAsync(slipway, "first-company", address: "/trade-permits/companies");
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
}
