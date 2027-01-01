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

        await agent.Page.GotoAsync("/permits/office/companies");
        await Expect(agent.Page.Locator("tbody tr[data-row-key]")).ToHaveCountAsync(1);
        await Expect(agent.Page.GetByRole(AriaRole.Columnheader)).ToHaveTextAsync(["Code", "Company", "Status", "Reason"]);
        await agent.Page.GetByRole(AriaRole.Link, new() { Name = "P1", Exact = true }).ClickAsync();

        // The second row refers to a company of others.
        await Expect(agent.Page.GetByRole(AriaRole.Table, new() { Name = "Lines" }).Locator("tbody tr[data-row-key]")).ToContainTextAsync(["A", "(not for you to see)"]);
        await Expect(agent.Row("Propose").GetByText("Somebody else", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(agent.Row("Send back").GetByText("programme-keeper", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(agent.Page.GetByText("Proposed by")).ToBeHiddenAsync();

        await agent.Page.GotoAsync($"/permits/office/paper/{await Agents.IdAsync(slipway, "paper", "code", "P2")}");
        await Expect(agent.Page.GetByText("This is no longer there.")).ToBeVisibleAsync();
        await Expect(agent.Page.GetByText("P2")).ToBeHiddenAsync();
    }
}
