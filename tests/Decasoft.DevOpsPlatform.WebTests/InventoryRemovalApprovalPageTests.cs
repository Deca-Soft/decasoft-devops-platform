using System.Net;
using System.Reflection;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.WebTests;

// The inventory page's refused removals, rendered in a circuit of the real host for a user signed in through the real callback.
[TestClass]
public sealed class InventoryRemovalApprovalPageTests
{
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly DateTimeOffset RefusedAt = DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("Viewer", false)]
    [DataRow("Requester", false)]
    [DataRow("Approver", false)]
    [DataRow("BackupApprover", false)]
    [DataRow("Admin", true)]
    public async Task ARefusedRemovalIsShownOnlyToAnAdminWhoCanApproveIt(string role, bool shown)
    {
        var inventory = new InMemoryInventory()
            .WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId))
            .WithRefusal(GroupRefusal());
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = await page.HtmlAsync();

        Assert.AreEqual(shown, WebUtility.HtmlDecode(html).Contains("The last scan of rg-test would remove 6 of its 10 resources", StringComparison.Ordinal));
        Assert.AreEqual(shown, html.Contains($"data-testid=\"{TestIds.InventoryApproveRemoval}\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TheUnconfiguredGroupsRefusalIsShownWithTheGroupsItWouldRemove()
    {
        var inventory = new InMemoryInventory().WithRefusal(InventoryRemovalRefusal.ForUnconfiguredGroups(
            Guid.NewGuid(), InventoryRemovalRefusalReason.Implausible, 11, 10,
            InventoryRemovalRefusal.HashGroups([new InventoryGroupCount(Subscription, "rg-old", 10)]), $"{Subscription:D}/rg-old:10", inventoryRunId: 1, RefusedAt));
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Removing the resource groups that are no longer a project environment or in Inventory:ResourceGroups (rg-old) was refused at <time datetime=\"2026-12-05T10:00:00Z\" title=\"2026-12-05 10:00:00 UTC\">Dec 5, 10:00 UTC</time>: it would delete 10 of 11 resources", html);
    }

    [TestMethod]
    public async Task AnAdminsApprovalIsRecordedAndThePageShowsItInsteadOfTheButton()
    {
        var inventory = new InMemoryInventory().WithRefusal(GroupRefusal());
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;

        await page.InvokeAsync(() => PressApproveAsync(inventoryPage, Shown(inventoryPage).Single()));
        var html = await page.HtmlAsync();

        Assert.AreEqual(InventoryRemovalRefusalStatus.Approved, inventory.Refusals.Single().Status);
        var entry = Assert.ContainsSingle(inventory.Audit);
        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, entry.Action);
        Assert.IsNotNull(entry.ActorUserId, "The ledger names the signed-in Admin.");
        Assert.Contains("An Admin approved this removal at", WebUtility.HtmlDecode(html));
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryApproveRemoval}\"", html);
    }

    [TestMethod]
    public async Task ApprovingARefusalThatChangedSinceThePageLoadedSaysSoAndApprovesNothing()
    {
        var refusal = GroupRefusal();
        var inventory = new InMemoryInventory().WithRefusal(refusal);
        using var entra = new LocalEntra { Roles = ["Admin"] };
        await using var factory = CreateFactory(entra, inventory);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        var shown = Shown(inventoryPage).Single();
        refusal.Refuse(InventoryRemovalRefusalReason.Implausible, 10, 7, InventoryRemovalRefusal.HashRows([InventoryItem.HashResourceId("/other")]), null, inventoryRunId: 2, RefusedAt);

        await page.InvokeAsync(() => PressApproveAsync(inventoryPage, shown));
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.AreEqual(InventoryRemovalRefusalStatus.Refused, refusal.Status);
        Assert.IsEmpty(inventory.Audit);
        Assert.Contains("This refused removal changed after the page loaded it, so it wasn't approved.", html);
        Assert.Contains("would remove 7 of its 10 resources", html, "The page shows the refusal as it is now.");
    }

    private static InventoryRemovalRefusal GroupRefusal() =>
        InventoryRemovalRefusal.ForGroupScan(
            Guid.NewGuid(), Subscription, "rg-test", 10, 6, InventoryRemovalRefusal.HashRows([InventoryItem.HashResourceId("/gone")]), inventoryRunId: 1, RefusedAt);

    // HtmlRenderer has no events to click with: the handler is called, then the page re-rendered, as an EventCallback does.
    private static async Task PressApproveAsync(Inventory page, InventoryRemovalRefusalViewModel refusal)
    {
        await (Task)typeof(Inventory).GetMethod("ApproveAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, [refusal])!;
        typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
    }

    private static IReadOnlyList<InventoryRemovalRefusalViewModel> Shown(Inventory page) =>
        (IReadOnlyList<InventoryRemovalRefusalViewModel>)typeof(Inventory).GetField("refusals", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;

    private static WebHostFactory CreateFactory(LocalEntra entra, InMemoryInventory inventory) =>
        new(localEntra: entra, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            InMemoryInventory.ReplaceUnitOfWork(services);
        });
}
