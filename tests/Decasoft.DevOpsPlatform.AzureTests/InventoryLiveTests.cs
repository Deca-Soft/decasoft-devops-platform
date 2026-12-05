using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>V2 (docs/16): inventory through Resource Graph against the test resource group.</summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class InventoryLiveTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ScanListsTheTestGroupResources()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        await using var scope = services.CreateAsyncScope();
        var scanner = scope.ServiceProvider.GetRequiredService<InventoryScanner>();

        var resources = new List<InventoryResource>();
        await foreach (var resource in scanner.ScanAsync(LiveAzure.Scope, TestContext.CancellationToken))
        {
            resources.Add(resource);
        }

        Assert.IsNotEmpty(resources, "The test group should contain at least the Key Vault and the storage account.");
        Assert.IsTrue(resources.All(r => r.ResourceId.Contains($"/resourceGroups/{LiveAzure.Scope.ResourceGroupName}/", StringComparison.OrdinalIgnoreCase)),
            "Every row must belong to the requested group.");
        var ordered = resources.Select(r => r.ResourceId).Order(StringComparer.OrdinalIgnoreCase).ToList();
        CollectionAssert.AreEqual(ordered, resources.Select(r => r.ResourceId).ToList(), StringComparer.OrdinalIgnoreCase);
        TestContext.WriteLine($"Resources found: {resources.Count}");
    }

    [TestMethod]
    public async Task AnotherGroupReturnsNothingFromTheTestGroup()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        await using var scope = services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IInventoryReader>();
        var missing = ResourceGroupScope.Create(LiveAzure.Scope.SubscriptionId, "rg-devopsapp-does-not-exist");

        var page = await reader.ReadPageAsync(missing, null, TestContext.CancellationToken);

        Assert.IsEmpty(page.Resources);
        Assert.IsNull(page.ContinuationToken);
    }
}
