using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Scopes;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class ScopeDirectoryTests
{
    private const string SubscriptionType = "microsoft.resources/subscriptions";
    private const string GroupType = "microsoft.resources/subscriptions/resourcegroups";

    private static readonly Guid Development = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Production = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheQueryReadsSubscriptionsAndGroupsFromResourceContainersInAStableOrderWithoutALimit()
    {
        var query = ResourceGraphScopeDirectory.Query;

        StringAssert.StartsWith(query, "resourcecontainers");
        StringAssert.Contains(query, $"type =~ '{SubscriptionType}'");
        StringAssert.Contains(query, $"type =~ '{GroupType}'");
        StringAssert.Contains(query, "order by type asc, sortName asc, id asc");
        Assert.IsFalse(query.Contains("limit", StringComparison.OrdinalIgnoreCase), "limit turns off the skip token");
        Assert.IsFalse(query.Contains("take", StringComparison.OrdinalIgnoreCase), "take turns off the skip token");
    }

    [TestMethod]
    public async Task OneQueryOverEverySubscriptionGivesBothListsOrderedByNameThenId()
    {
        var graph = new ScriptedGraph(Page(
            [
                Group(Production, "rg-sandbox"),
                Subscription(Production, "Decasoft"),
                Group(Development, "rg-sandbox"),
                Subscription(Development, "Decasoft"),
                Group(Development, "RG-App"),
                Subscription(Development, "Ana's sandbox"),
            ]));

        var scopes = await new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken);

        Assert.AreEqual(
            $"Ana's sandbox {Development:D}|Decasoft {Development:D}|Decasoft {Production:D}",
            string.Join('|', scopes.Subscriptions.Select(s => $"{s.Name} {s.SubscriptionId:D}")));
        Assert.AreEqual(
            $"RG-App {Development:D}|rg-sandbox {Development:D}|rg-sandbox {Production:D}",
            string.Join('|', scopes.ResourceGroups.Select(g => $"{g.Name} {g.SubscriptionId:D}")));
        Assert.IsFalse(scopes.MoreThanListed);
        var call = Assert.ContainsSingle(graph.Calls);
        Assert.AreEqual(ResourceGraphScopeDirectory.Query, call.Query);
        Assert.IsNull(call.Subscription, "Every subscription the identity can read, not one.");
        Assert.IsNull(call.SkipToken);
    }

    [TestMethod]
    public async Task TheNextPageIsReadWithTheSkipTokenUntilThereIsNone()
    {
        var graph = new ScriptedGraph(
            Page([Subscription(Development, "Decasoft Development")], skipToken: "page-2"),
            Page([Group(Development, "rg-app-dev")]));

        var scopes = await new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken);

        Assert.AreEqual("null|page-2", string.Join('|', graph.Calls.Select(c => c.SkipToken ?? "null")));
        Assert.AreEqual("rg-app-dev", Assert.ContainsSingle(scopes.ResourceGroups).Name);
        Assert.IsFalse(scopes.MoreThanListed);
    }

    [TestMethod]
    public async Task MoreSubscriptionsThanTheCapAreCutAndSaid()
    {
        var graph = new ScriptedGraph(Page(
            [.. Enumerable.Range(0, IAzureScopeDirectory.MaxSubscriptions + 1).Select(i => Subscription(Guid.NewGuid(), $"sub-{i:D3}"))]));

        var scopes = await new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken);

        Assert.HasCount(IAzureScopeDirectory.MaxSubscriptions, scopes.Subscriptions);
        Assert.AreEqual("sub-099", scopes.Subscriptions[^1].Name);
        Assert.IsTrue(scopes.MoreThanListed);
    }

    [TestMethod]
    public async Task MoreGroupsThanTheCapAreCutSaidAndNoFurtherPageIsRead()
    {
        var groups = Enumerable.Range(0, IAzureScopeDirectory.MaxResourceGroups + 1).Select(i => Group(Development, $"rg-{i:D4}")).ToList();
        var graph = new ScriptedGraph(
            Page([Subscription(Development, "Decasoft Development"), .. groups.Take(999)], skipToken: "page-2"),
            Page([.. groups.Skip(999)], skipToken: "page-3"),
            Page([Group(Development, "rg-never-read")]));

        var scopes = await new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken);

        Assert.HasCount(IAzureScopeDirectory.MaxResourceGroups, scopes.ResourceGroups);
        Assert.AreEqual("rg-0999", scopes.ResourceGroups[^1].Name);
        Assert.IsTrue(scopes.MoreThanListed);
        Assert.HasCount(2, graph.Calls, "The groups are past their cap after the second page, and every subscription comes before them.");
    }

    [TestMethod]
    public async Task ReadingStopsAfterThePageCapAndSaysMoreExist()
    {
        var graph = new ScriptedGraph(
            [.. Enumerable.Range(0, ResourceGraphScopeDirectory.MaxPages + 1).Select(i => Page([Subscription(Guid.NewGuid(), $"sub-{i}")], skipToken: $"page-{i + 2}"))]);

        var scopes = await new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken);

        Assert.HasCount(ResourceGraphScopeDirectory.MaxPages, graph.Calls);
        Assert.HasCount(ResourceGraphScopeDirectory.MaxPages, scopes.Subscriptions);
        Assert.IsTrue(scopes.MoreThanListed);
    }

    [TestMethod]
    public async Task ATruncatedAnswerWithoutASkipTokenFailsInsteadOfLosingRows()
    {
        var graph = new ScriptedGraph(new ResourceGraphResponse(BinaryData.FromString("[]"), SkipToken: null, TotalRecords: 5000, ResultTruncated: true));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    [DataRow("""[{"id":"/subscriptions/x","name":"Decasoft","type":"microsoft.resources/subscriptions","subscriptionId":"not-a-guid"}]""")]
    [DataRow("""[{"id":"/subscriptions/x/resourceGroups/rg","type":"microsoft.resources/subscriptions/resourcegroups","subscriptionId":"00000000-0000-0000-0000-0000000000a1"}]""")]
    [DataRow("""[{"id":"/subscriptions/x","name":"Decasoft","type":"microsoft.web/sites","subscriptionId":"00000000-0000-0000-0000-0000000000a1"}]""")]
    [DataRow("""{"rows":[]}""")]
    public async Task AnAnswerItCannotFullyReadFails(string rows)
    {
        var graph = new ScriptedGraph(new ResourceGraphResponse(BinaryData.FromString(rows), SkipToken: null, TotalRecords: 1, ResultTruncated: false));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new ResourceGraphScopeDirectory(graph).ListAsync(TestContext.CancellationToken));
    }

    private static Dictionary<string, string> Subscription(Guid subscriptionId, string name) => new()
    {
        ["id"] = $"/subscriptions/{subscriptionId:D}",
        ["name"] = name,
        ["type"] = SubscriptionType,
        ["subscriptionId"] = subscriptionId.ToString("D"),
    };

    private static Dictionary<string, string> Group(Guid subscriptionId, string name) => new()
    {
        ["id"] = $"/subscriptions/{subscriptionId:D}/resourceGroups/{name}",
        ["name"] = name,
        ["type"] = GroupType,
        ["subscriptionId"] = subscriptionId.ToString("D"),
    };

    private static ResourceGraphResponse Page(IReadOnlyList<Dictionary<string, string>> rows, string? skipToken = null) =>
        new(BinaryData.FromString(JsonSerializer.Serialize(rows)), skipToken, TotalRecords: rows.Count, ResultTruncated: false);

    private sealed class ScriptedGraph(params ResourceGraphResponse[] pages) : IResourceGraphClient
    {
        private readonly Queue<ResourceGraphResponse> _pages = new(pages);

        public List<(string Query, Guid? Subscription, string? SkipToken)> Calls { get; } = [];

        public Task<ResourceGraphResponse> QueryAsync(string query, Guid? subscriptionId, string? skipToken, CancellationToken cancellationToken)
        {
            Calls.Add((query, subscriptionId, skipToken));
            return Task.FromResult(_pages.Dequeue());
        }
    }
}
