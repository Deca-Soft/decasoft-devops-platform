using System.Globalization;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

public sealed partial class RequestFlowTests
{
    private const string NoProposal = "The proposal builds here as you answer.";

    [TestMethod]
    public async Task ChoosingAnotherProjectResetsTheEnvironmentToItsPromptAndEmptiesTheProposal()
    {
        var (page, circuit) = await OpenNewRequestOverASlowCircuitAsync();
        var environment = page.GetByTestId(TestIds.NewRequestEnvironment);

        await page.GetByTestId(TestIds.NewRequestProject).SelectOptionAsync(new SelectOptionValue { Label = "billing" });
        await circuit.SettleAsync();

        await Expect(environment).ToHaveValueAsync(string.Empty);
        await Expect(environment.Locator("option")).ToHaveCountAsync(3);
        await Expect(page.GetByTestId(TestIds.NewRequestProposal)).ToContainTextAsync(NoProposal);
    }

    [TestMethod]
    public async Task AnEnvironmentPickedFromTheListShownBeforeTwoProjectChangesArriveIsTheOneShownAndProposed()
    {
        var (page, circuit) = await OpenNewRequestOverASlowCircuitAsync();
        var project = page.GetByTestId(TestIds.NewRequestProject);
        var environment = page.GetByTestId(TestIds.NewRequestEnvironment);
        var production = Inventory.Projects.Environments.Single(e => e.ProjectId == Platform.Id && e.ResourceGroup == InMemoryInventory.DefaultGroup);
        var productionId = production.Id.ToString(CultureInfo.InvariantCulture);
        circuit.Hold();
        var settled = circuit.RenderBatchesSent;

        await project.SelectOptionAsync(new SelectOptionValue { Label = "billing" });
        var first = await circuit.RendersAfterAsync(settled);
        await project.SelectOptionAsync(new SelectOptionValue { Label = "platform" });
        var second = await circuit.RendersAfterAsync(first);
        await environment.SelectOptionAsync(new SelectOptionValue { Value = productionId });
        await circuit.RendersAfterAsync(second);
        circuit.ReleaseAll();
        await circuit.SettleAsync();

        await Expect(environment).ToHaveValueAsync(productionId);
        await page.GetByTestId(TestIds.NewRequestBlueprint).SelectOptionAsync(new SelectOptionValue { Label = "Private storage account" });
        await Expect(page.GetByTestId(TestIds.NewRequestProposal)).ToContainTextAsync(InMemoryInventory.DefaultGroup);
    }

    /// <summary>An Admin, who sees both projects, on the new request form over a slow circuit with platform's dev environment chosen.</summary>
    private async Task<(IPage Page, DelayedCircuit Circuit)> OpenNewRequestOverASlowCircuitAsync()
    {
        var page = await OpenAsync(DesktopWidth);
        SeedScope();
        AddDevEnvironment();
        await SignInAsync(page, "admin");
        await GoToAsync(page, "/requests/new");
        var circuit = await SlowDownCircuitAsync(page);
        await page.GetByTestId(TestIds.NewRequestProject).SelectOptionAsync(new SelectOptionValue { Label = "platform" });
        await page.GetByTestId(TestIds.NewRequestEnvironment).SelectOptionAsync(new SelectOptionValue { Label = $"{DevEnvironment} · Development" });
        await page.GetByTestId(TestIds.NewRequestBlueprint).SelectOptionAsync(new SelectOptionValue { Label = "Private storage account" });
        await Expect(page.GetByTestId(TestIds.NewRequestProposal)).ToContainTextAsync(DevResourceGroup);
        await circuit.SettleAsync();
        return (page, circuit);
    }
}
