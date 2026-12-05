using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class InventoryScannerTests
{
    private static readonly ResourceGroupScope Scope =
        ResourceGroupScope.Create(Guid.Parse("11111111-2222-3333-4444-555555555555"), "rg-test");

    [TestMethod]
    public async Task WalksEveryPageInOrder()
    {
        var reader = new PagedReader(
            Page(["a", "b"], next: "t1"),
            Page(["c"], next: "t2"),
            Page(["d"], next: null));

        var names = await Collect(new InventoryScanner(reader));

        Assert.AreEqual("a,b,c,d", string.Join(',', names));
        Assert.AreEqual("<null>,t1,t2", string.Join(',', reader.TokensReceived.Select(t => t ?? "<null>")));
    }

    [TestMethod]
    public async Task SameTokenTwiceStopsTheScan()
    {
        var reader = new PagedReader(
            Page(["a"], next: "loop"),
            Page(["b"], next: "loop"));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Collect(new InventoryScanner(reader)));
    }

    [TestMethod]
    public async Task PageLimitStopsAnEndlessScan()
    {
        var reader = new EndlessReader();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Collect(new InventoryScanner(reader)));
        Assert.AreEqual(InventoryScanner.MaxPages, reader.Calls);
    }

    private static InventoryPage Page(string[] names, string? next) =>
        new([.. names.Select(n => new InventoryResource($"/id/{n}", n, "t", "eastus2", new Dictionary<string, string>()))], next, 0);

    private static async Task<List<string>> Collect(InventoryScanner scanner)
    {
        var names = new List<string>();
        await foreach (var resource in scanner.ScanAsync(Scope, CancellationToken.None))
        {
            names.Add(resource.Name);
        }

        return names;
    }

    private sealed class PagedReader(params InventoryPage[] pages) : IInventoryReader
    {
        private int _next;

        public List<string?> TokensReceived { get; } = [];

        public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            TokensReceived.Add(continuationToken);
            return Task.FromResult(pages[_next++]);
        }
    }

    private sealed class EndlessReader : IInventoryReader
    {
        public int Calls { get; private set; }

        public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Page([], next: $"token-{Calls}"));
        }
    }
}
