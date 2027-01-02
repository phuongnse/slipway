using Microsoft.Playwright;
using Slipway.Tests.Server;
using static Microsoft.Playwright.Assertions;

namespace Slipway.Tests.Screen;

public class StudioTests
{
    private static readonly (string, string) _phone = ("entities/company.json",
        """
        { "label": { "vi": "Doanh nghiệp", "en": "Company" }, "fields": [
          { "name": "code", "label": { "vi": "Mã số", "en": "Code" }, "type": "text", "required": true, "unique": true, "maxLength": 20 },
          { "name": "name", "label": { "vi": "Tên", "en": "Name" }, "type": "text", "required": true, "maxLength": 200 },
          { "name": "phone", "label": { "vi": "Điện thoại", "en": "Phone" }, "type": "text", "maxLength": 20 }] }
        """);

    [Fact]
    public async Task Whoever_may_release_sees_what_changed_is_told_what_is_in_the_way_and_goes_back()
    {
        await using var slipway = await Installation.StartWithStudioAsync();
        await slipway.ChangeAsync(_phone);
        await slipway.RunSqlAsync("""INSERT INTO "app-permits".company (_id, _version, code, name, phone) VALUES (gen_random_uuid(), 1, 'A1', 'First', '123')""");
        using (await slipway.InStudioAsync("officer", "release"))
        {
        }

        await using var builder = await OpenPage.SignInAsync(slipway, "officer", address: "/studio");
        await Expect(builder.Page).ToHaveTitleAsync("Studio · permits");
        await Expect(builder.Row("Changed: Data “Company”")).ToContainTextAsync("In use");
        await Expect(builder.Row("The first release")).ToContainTextAsync("With a command");

        await builder.Button("Go back to release 1").ClickAsync();
        await Expect(builder.Dialog).ToContainTextAsync("Records stay as they are.");
        // The browser calls it a failure when something is refused, so this comes before.
        builder.HasNoComplaints();
        await builder.Dialog.GetByRole(AriaRole.Button, new() { Name = "Go back", Exact = true }).ClickAsync();
        var told = builder.Dialog.GetByRole(AriaRole.Alert);
        await Expect(told).ToContainTextAsync("Nothing was released");
        await Expect(told.GetByRole(AriaRole.Listitem)).ToHaveTextAsync(["“Phone” has a value in 1 record of “Company”, and this release does not have that field."]);

        // The same question once more, when nothing is in the way any longer.
        await slipway.RunSqlAsync("""UPDATE "app-permits".company SET phone = NULL""");
        await builder.Dialog.GetByRole(AriaRole.Button, new() { Name = "Go back", Exact = true }).ClickAsync();
        await Expect(builder.Dialog).ToHaveCountAsync(0);
        await Expect(builder.Page.GetByText("Release 3 is in use now. It is the same as release 1.")).ToBeVisibleAsync();
        await Expect(builder.FirstCells).ToHaveTextAsync(["3", "2", "1"]);
        await Expect(builder.Row("In use")).ToContainTextAsync("officer");
        await Expect(builder.Button("Go back to release 2")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Without_a_right_somebody_is_told_by_which_name_they_can_be_given_one()
    {
        await using var slipway = await Installation.StartWithStudioAsync();
        await using var officer = await OpenPage.SignInAsync(slipway, "officer", "vi-VN", address: "/studio");
        await Expect(officer.Page.GetByText("officer, bạn chưa có quyền nào trong Studio cho permits.")).ToBeVisibleAsync();

        Assert.Equal(0, (await slipway.CommandAsync("allow", "change", "officer")).Code);
        await officer.Page.ReloadAsync();

        // To see them is part of each right. To go back is not.
        await Expect(officer.Row("Bản đầu tiên")).ToContainTextAsync("Đang dùng");
        await slipway.ChangeAsync(_phone);
        await officer.Page.ReloadAsync();
        await Expect(officer.FirstCells).ToHaveTextAsync(["2", "1"]);
        await Expect(officer.Button("Quay lại bản 1")).ToHaveCountAsync(0);

        await officer.Button("Đăng xuất").ClickAsync();
        await Expect(officer.Page.Locator("#password")).ToBeVisibleAsync();
        officer.HasNoComplaints();
    }
}
