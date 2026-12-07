using System.Globalization;
using System.Net;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class InventoryScopePageTests
{
    private const string InA = "app-alpha";
    private const string InB = "app-beta";
    private const string Unmapped = "app-sandbox";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("Requester")]
    [DataRow("Viewer")]
    public async Task AMemberOfASeesOnlyAsGroups(string role)
    {
        var html = await RenderHtmlAsync(role, member: true);

        Assert.Contains(InA, html);
        Assert.DoesNotContain(InB, html);
        Assert.DoesNotContain(Unmapped, html);
        Assert.DoesNotContain("rg-beta", html, "Not even the other group's name, in a row, a status line or a filter.");
    }

    [TestMethod]
    [DataRow("Approver")]
    [DataRow("BackupApprover")]
    public async Task AnApproverSeesEveryMappedGroupAndNoUnmappedOne(string role)
    {
        var html = await RenderHtmlAsync(role, member: false);

        Assert.Contains(InA, html);
        Assert.Contains(InB, html);
        Assert.DoesNotContain(Unmapped, html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryUnmapped}\"", html);
    }

    [TestMethod]
    public async Task AnAdminAlsoSeesUnmappedGroupsMarkedInTheGridAndOnTheCard()
    {
        var html = await RenderHtmlAsync("Admin", member: false);

        Assert.Contains(InA, html);
        Assert.Contains(InB, html);
        Assert.Contains(Unmapped, html);
        Assert.AreEqual(2, CountOf(html, $"data-testid=\"{TestIds.InventoryUnmapped}\""), "One chip in the grid's resource group cell and one on the phone card, for the unmapped row only.");
    }

    [TestMethod]
    [DataRow("Requester")]
    [DataRow("Viewer")]
    public async Task AMemberSeesASharedGroupMarkedButNoOtherProjectsName(string role)
    {
        var html = await RenderHtmlAsync(role, SharedSeeded(member: true));

        Assert.AreEqual(2, CountOf(html, $"data-testid=\"{TestIds.InventoryShared}\""), "One chip in the grid and one on the phone card, for the shared row.");
        Assert.AreEqual(2, CountOf(html, "title=\"Also used by other projects\""));
        Assert.DoesNotContain("gamma", html, "The other project's name is outside a member's scope.");
    }

    [TestMethod]
    [DataRow("Admin")]
    [DataRow("Approver")]
    [DataRow("BackupApprover")]
    public async Task ThoseWhoSeeEveryMappedGroupSeeTheProjectsThatShareIt(string role)
    {
        var html = await RenderHtmlAsync(role, SharedSeeded(member: false));

        Assert.AreEqual(2, CountOf(html, $"data-testid=\"{TestIds.InventoryShared}\""), "Only rg-alpha is shared: one chip in the grid, one on the card.");
        Assert.AreEqual(2, CountOf(html, "title=\"Used by alpha and gamma\""));
    }

    [TestMethod]
    public async Task ARequesterReadsASharedGroupWithoutAnyProjectName()
    {
        var inventory = SharedSeeded(member: true);
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var rows = await circuit.Runner.RunAsync<InventoryQueries, IReadOnlyList<InventoryItemDto>>(
            (q, ct) => q.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), ct), TestContext.CancellationToken);

        Assert.AreEqual(SharedGroupDto.Unnamed, Assert.ContainsSingle(rows).Sharing);
    }

    [TestMethod]
    public async Task AViewerWithNoMembershipSeesAnEmptyInventoryThatSaysWhy()
    {
        var html = await RenderHtmlAsync("Viewer", member: false);

        Assert.Contains($"data-testid=\"{TestIds.InventoryEmpty}\"", html);
        Assert.Contains("You aren't in any project yet", html);
        Assert.Contains("Ask an Admin to add you to a project.", html);
        Assert.DoesNotContain(InA, html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryScanLine}\"", html, "No scan status for groups the user can't see.");
    }

    [TestMethod]
    [DataRow("Requester", "rg-beta")]
    [DataRow("Approver", "rg-sandbox")]
    public async Task FilteringByAnOutOfScopeGroupGivesTheSameAnswerAsAGroupThatDoesNotExist(string role, string outOfScope)
    {
        var inventory = Seeded(member: true);
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var hidden = await ReadAsync(circuit, new InventoryItemFilter(outOfScope));
        var missing = await ReadAsync(circuit, new InventoryItemFilter("rg-does-not-exist"));

        Assert.AreEqual(missing, hidden);
        Assert.AreEqual((0, 0), hidden);
    }

    [TestMethod]
    public async Task TheTypeListHasOnlyTheTypesOfVisibleGroups()
    {
        var inventory = Seeded(member: true);
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var types = await circuit.Runner.RunAsync<InventoryQueries, IReadOnlyList<string>>((q, ct) => q.ListTypesAsync(includeHidden: false, ct), TestContext.CancellationToken);

        Assert.AreEqual("Microsoft.Web/sites", Assert.ContainsSingle(types));
    }

    [TestMethod]
    public async Task AMemberDoesNotSeeTheFailedScanOfAnotherProjectsGroup()
    {
        var failed = InventoryScan.Start(InMemoryInventory.Subscription, "rg-beta", DateTimeOffset.Parse("2026-12-05T10:00:00Z", CultureInfo.InvariantCulture));
        failed.Fail(0, InventoryScan.ScanErrorCode, DateTimeOffset.Parse("2026-12-05T10:01:00Z", CultureInfo.InvariantCulture));
        var inventory = Seeded(member: true).WithScan(failed);
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var latest = await circuit.Runner.RunAsync<InventoryQueries, InventoryScanDto?>((q, ct) => q.GetLatestScanAsync(ct), TestContext.CancellationToken);
        var perGroup = await circuit.Runner.RunAsync<InventoryQueries, IReadOnlyList<InventoryScanDto>>((q, ct) => q.ListLatestFailedScanPerGroupAsync(ct), TestContext.CancellationToken);

        Assert.IsNull(latest);
        Assert.IsEmpty(perGroup);
    }

    [TestMethod]
    public async Task AMembershipAddedWhileThePageIsOpenShowsAtTheNextLoadWithAFreshCount()
    {
        var inventory = Seeded(member: false);
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        Assert.Contains($"data-testid=\"{TestIds.InventoryEmpty}\"", await page.HtmlAsync(), "Arranged: no membership, nothing to see.");
        inventory.Projects.AddMember(inventory.Projects.Projects.Single(p => p.Key == "alpha"), Guid.Parse(LocalEntra.DefaultObjectId));

        await page.InvokeAsync(() => PressRefreshAsync(inventoryPage));
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains(InA, html);
        Assert.DoesNotContain($"data-testid=\"{TestIds.InventoryEmpty}\"", html);
        Assert.Contains(">1</strong> items", html, "The paginator shows the count read after the change, not the cached 0.");
        await using var nextCircuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        await using var reloaded = await RenderedPage.RenderAsync<Inventory>(nextCircuit, "/inventory");
        Assert.Contains(InA, WebUtility.HtmlDecode(await reloaded.HtmlAsync()));
    }

    private static InMemoryInventory Seeded(bool member)
    {
        var inventory = new InMemoryInventory()
            .WithResource(InA, resourceGroup: "rg-alpha")
            .WithResource(InB, type: "Microsoft.KeyVault/vaults", resourceGroup: "rg-beta")
            .WithResource(Unmapped, type: "Microsoft.Storage/storageAccounts", resourceGroup: "rg-sandbox");
        Guid[] members = member ? [Guid.Parse(LocalEntra.DefaultObjectId)] : [];
        return inventory.WithProject("alpha", ["RG-ALPHA"], members).WithProject("beta", ["rg-beta"]);
    }

    // Gamma maps alpha's group too; nobody signed in is a member of it.
    private static InMemoryInventory SharedSeeded(bool member) => Seeded(member).WithProject("gamma", ["rg-alpha"]);

    private Task<string> RenderHtmlAsync(string role, bool member) => RenderHtmlAsync(role, Seeded(member));

    private async Task<string> RenderHtmlAsync(string role, InMemoryInventory inventory)
    {
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        await using var page = await RenderedPage.RenderAsync<Inventory>(circuit, "/inventory");
        return WebUtility.HtmlDecode(await page.HtmlAsync());
    }

    private static async Task<(int Count, int Rows)> ReadAsync(TestCircuit circuit, InventoryItemFilter filter)
    {
        var count = await circuit.Runner.RunAsync<InventoryQueries, int>((q, ct) => q.CountAsync(filter, ct), CancellationToken.None);
        var rows = await circuit.Runner.RunAsync<InventoryQueries, IReadOnlyList<InventoryItemDto>>(
            (q, ct) => q.ListPageAsync(filter, new PageRequest<InventoryItemSort>(0, 50, InventoryItemSort.Name, false), ct), CancellationToken.None);
        return (count, rows.Count);
    }

    private static int CountOf(string html, string text)
    {
        var count = 0;
        for (var at = html.IndexOf(text, StringComparison.Ordinal); at >= 0; at = html.IndexOf(text, at + text.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // The Refresh button's handler; HtmlRenderer has no events to click it with.
    private static Task PressRefreshAsync(Inventory page) =>
        (Task)typeof(Inventory).GetMethod("RefreshAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
}
