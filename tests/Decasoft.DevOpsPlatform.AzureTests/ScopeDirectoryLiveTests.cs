using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>DOP-95: the subscription and resource group lists of Add and Edit environment, read through Resource Graph.</summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class ScopeDirectoryLiveTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheListsHoldTheTestGroupUnderItsSubscriptionOnceEachInNameOrder()
    {
        LiveAzure.RequireEnabled();
        await using var services = LiveAzure.BuildServices();
        await using var scope = services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IAzureScopeDirectory>();

        var scopes = await directory.ListAsync(TestContext.CancellationToken);

        Assert.ContainsSingle(scopes.ResourceGroups.Where(g =>
            g.SubscriptionId == LiveAzure.Scope.SubscriptionId && ResourceGroupNames.Same(g.Name, LiveAzure.Scope.ResourceGroupName)));
        Assert.AreEqual(scopes.ResourceGroups.Count, scopes.ResourceGroups.DistinctBy(g => (g.SubscriptionId, ResourceGroupNames.KeyOf(g.Name))).Count());
        Assert.AreEqual(scopes.Subscriptions.Count, scopes.Subscriptions.DistinctBy(s => s.SubscriptionId).Count());
        var names = scopes.ResourceGroups.Select(g => g.Name.ToLowerInvariant()).ToList();
        CollectionAssert.AreEqual(names.Order(StringComparer.Ordinal).ToList(), names, "The query's order, by lower-case name.");
        TestContext.WriteLine($"Subscriptions: {scopes.Subscriptions.Count}; groups: {scopes.ResourceGroups.Count}; more: {scopes.MoreThanListed}");
    }
}
