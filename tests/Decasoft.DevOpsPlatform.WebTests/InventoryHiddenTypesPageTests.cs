using System.Net;
using System.Reflection;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.WebTests;

// The inventory page rendered in a circuit scope of the real host; the checkbox's handler is called as its change would.
[TestClass]
public sealed class InventoryHiddenTypesPageTests
{
    private const string HiddenTypeOption = "value=\"Microsoft.Insights/metricAlerts\"";
    private const string TypesError = "The resource types couldn't be loaded. Try again in a moment.";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ATickDuringARefreshKeepsTheTypeListItAskedFor()
    {
        var inventory = Seeded();
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        Assert.DoesNotContain(HiddenTypeOption, await page.HtmlAsync(), "Arranged: hidden types start left out.");
        inventory.DuringNextTypeList = () => page.InvokeAsync(() => SetShowHiddenAsync(inventoryPage, true));

        await page.InvokeAsync(() => PressRefreshAsync(inventoryPage));
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(HiddenTypeOption, html, "The refresh read the list without hidden types before the tick; its answer must not replace the newer one.");
    }

    [TestMethod]
    public async Task AFailedReadOfAListNoLongerWantedShowsNoError()
    {
        var inventory = Seeded();
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        inventory.DuringNextTypeList = async () =>
        {
            await page.InvokeAsync(() => SetShowHiddenAsync(inventoryPage, false));
            throw new TimeoutException("The database did not answer.");
        };

        await page.InvokeAsync(() => SetShowHiddenAsync(inventoryPage, true));
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.DoesNotContain(TypesError, html);
        Assert.DoesNotContain(HiddenTypeOption, html);
    }

    [TestMethod]
    public async Task AScopeHoldingOnlyHiddenTypesSaysSoInsteadOfWaitingForAScan()
    {
        var inventory = new InMemoryInventory()
            .WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId))
            .WithResource("alert-one", "Microsoft.Insights/metricAlerts")
            .WithResource("alert-two", "Microsoft.Insights/metricAlerts");
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Only hidden types here", html);
        Assert.Contains("There are 2 resources of hidden types here. Tick Show hidden types to list them.", html);
        Assert.DoesNotContain("No resources yet", html);
    }

    private static InMemoryInventory Seeded() =>
        new InMemoryInventory()
            .WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId))
            .WithResource("app-one")
            .WithResource("alert-one", "Microsoft.Insights/metricAlerts");

    // What the checkbox's bind does on a change: the field first, then its :after handler.
    private static Task SetShowHiddenAsync(Inventory page, bool value)
    {
        typeof(Inventory).GetField("showHidden", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, value);
        return HandleAsync(page, "ShowHiddenChangedAsync");
    }

    private static Task PressRefreshAsync(Inventory page) => HandleAsync(page, "RefreshAsync");

    // As Blazor runs an event handler: the handler, then a render of the component.
    private static async Task HandleAsync(Inventory page, string handler)
    {
        await (Task)typeof(Inventory).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
        typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
    }
}
