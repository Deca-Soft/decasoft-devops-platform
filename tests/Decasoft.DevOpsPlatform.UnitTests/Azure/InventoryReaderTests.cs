using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class InventoryReaderTests
{
    private static readonly ResourceGroupScope Scope =
        ResourceGroupScope.Create(Guid.Parse("11111111-2222-3333-4444-555555555555"), "rg-test");

    [TestMethod]
    public void QueryFiltersTheGroupOrdersByIdAndNeverLimits()
    {
        var query = InventoryQuery.ForResourceGroup(Scope);

        StringAssert.Contains(query, "resourceGroup =~ 'rg-test'");
        StringAssert.Contains(query, "order by id asc");
        Assert.IsFalse(query.Contains("limit", StringComparison.OrdinalIgnoreCase), "limit turns off the skip token");
        Assert.IsFalse(query.Contains("take", StringComparison.OrdinalIgnoreCase), "take turns off the skip token");
    }

    [TestMethod]
    public async Task ReadsRowsTagsAndTheNextToken()
    {
        var graph = new FakeResourceGraphClient(new ResourceGraphResponse(
            BinaryData.FromString("""
                [
                  {"id":"/subscriptions/s/resourceGroups/rg-test/providers/Microsoft.KeyVault/vaults/kv1","name":"kv1","type":"microsoft.keyvault/vaults","location":"eastus2","tags":{"owner":"team-a","cost":12}},
                  {"id":"/subscriptions/s/resourceGroups/rg-test/providers/Microsoft.Storage/storageAccounts/st1","name":"st1","type":"microsoft.storage/storageaccounts","location":"eastus2","tags":null}
                ]
                """),
            SkipToken: "next-page",
            TotalRecords: 3,
            ResultTruncated: false));
        var reader = new ResourceGraphInventoryReader(graph);

        var page = await reader.ReadPageAsync(Scope, continuationToken: "this-page", CancellationToken.None);

        Assert.HasCount(2, page.Resources);
        Assert.AreEqual("kv1", page.Resources[0].Name);
        Assert.AreEqual("team-a", page.Resources[0].Tags["OWNER"]);
        Assert.AreEqual("12", page.Resources[0].Tags["cost"]);
        Assert.IsEmpty(page.Resources[1].Tags);
        Assert.AreEqual("next-page", page.ContinuationToken);
        Assert.AreEqual(3, page.TotalRecords);
        Assert.AreEqual("this-page", graph.LastSkipToken);
        Assert.AreEqual(Scope.SubscriptionId, graph.LastSubscription);
    }

    [TestMethod]
    public async Task TruncatedResultWithoutTokenFailsInsteadOfLosingRows()
    {
        var graph = new FakeResourceGraphClient(new ResourceGraphResponse(
            BinaryData.FromString("[]"), SkipToken: null, TotalRecords: 5000, ResultTruncated: true));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => new ResourceGraphInventoryReader(graph).ReadPageAsync(Scope, null, CancellationToken.None));
    }

    [TestMethod]
    public void RowWithoutIdIsRejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(
            () => ResourceGraphInventoryReader.Parse(BinaryData.FromString("""[{"name":"x","type":"t"}]""")));
    }

    private sealed class FakeResourceGraphClient(ResourceGraphResponse response) : IResourceGraphClient
    {
        public string? LastSkipToken { get; private set; }

        public Guid? LastSubscription { get; private set; }

        public Task<ResourceGraphResponse> QueryAsync(string query, Guid? subscriptionId, string? skipToken, CancellationToken cancellationToken)
        {
            LastSkipToken = skipToken;
            LastSubscription = subscriptionId;
            return Task.FromResult(response);
        }
    }
}
