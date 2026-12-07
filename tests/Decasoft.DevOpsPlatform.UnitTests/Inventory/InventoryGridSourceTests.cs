using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryGridSourceTests
{
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Guid.Parse("11111111-1111-1111-1111-111111111111"), "rg-a");
    private static readonly InventoryItemFilter AllRows = new();

    [TestMethod]
    public async Task TheNextPageOfTheSameFilterReusesTheCount()
    {
        var (grid, runner, _) = await GridOverAsync(60);
        await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);

        var second = await grid.LoadAsync(AllRows, Page(50), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual(InventoryGridOutcome.Loaded, second.Outcome);
        Assert.HasCount(10, second.Rows);
        Assert.AreEqual(60, second.Total);
        Assert.AreEqual(1, runner.Counts);
    }

    [TestMethod]
    public async Task AnEmptyListCountsTheHiddenRowsItLeftOutOnce()
    {
        var (grid, runner, store) = await GridOverAsync(0);
        AddHidden(store, 2);

        var first = await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);
        var again = await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);
        var shown = await grid.LoadAsync(AllRows with { IncludeHidden = true }, Page(0), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual("0|2", $"{first.Total}|{first.HiddenTotal}");
        Assert.AreEqual("0|2", $"{again.Total}|{again.HiddenTotal}", "Kept with the count for the same filter.");
        Assert.AreEqual("2|0", $"{shown.Total}|{shown.HiddenTotal}");
        Assert.AreEqual(3, runner.Counts, "The visible count, the hidden one, and the count with hidden types shown.");
    }

    [TestMethod]
    public async Task AListWithVisibleRowsNeverCountsTheHiddenOnes()
    {
        var (grid, runner, store) = await GridOverAsync(3);
        AddHidden(store, 2);

        var page = await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual("3|0", $"{page.Total}|{page.HiddenTotal}");
        Assert.AreEqual(1, runner.Counts);
    }

    [TestMethod]
    public async Task TheRowsShowLastSeenInTheZoneTheComponentGives()
    {
        var (grid, _, _) = await GridOverAsync(1);

        var page = await grid.LoadAsync(AllRows, Page(0), timeZoneId: "America/UTC/Buenos_Aires", CancellationToken.None);

        var lastSeen = Assert.ContainsSingle(page.Rows).LastSeen;
        Assert.AreEqual("Dec 5, 05:00", lastSeen.Text);
        Assert.AreEqual("2026-12-05 08:00:00 UTC", lastSeen.UtcTitle);
    }

    [TestMethod]
    public async Task AnotherFilterIsCountedAgain()
    {
        var (grid, runner, _) = await GridOverAsync(60);
        await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);

        var filtered = await grid.LoadAsync(new InventoryItemFilter(NameContains: "rg-a-1"), Page(0), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual(11, filtered.Total, "rg-a-1 and rg-a-10 to rg-a-19.");
        Assert.AreEqual(2, runner.Counts);
    }

    [TestMethod]
    public async Task AShortPageBeforeTheCountedEndCountsAgain()
    {
        var (grid, runner, store) = await GridOverAsync(60);
        await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);
        store.Items.RemoveRange(0, 5);

        var second = await grid.LoadAsync(AllRows, Page(50), timeZoneId: null, CancellationToken.None);
        var third = await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);

        Assert.HasCount(5, second.Rows);
        Assert.AreEqual(55, second.Total, "A scan removed rows since the first count.");
        Assert.AreEqual(55, third.Total, "The new count is kept for the next page.");
        Assert.AreEqual(2, runner.Counts);
    }

    [TestMethod]
    public async Task AFailedLoadReportsAnErrorAndTheNextLoadCountsAgain()
    {
        var (grid, runner, _) = await GridOverAsync(60);
        await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);
        runner.BeforeNextOperation = () => throw new TimeoutException("The database did not answer.");

        var failed = await grid.LoadAsync(AllRows, Page(50), timeZoneId: null, CancellationToken.None);
        var next = await grid.LoadAsync(AllRows, Page(50), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual(InventoryGridOutcome.Failed, failed.Outcome);
        Assert.IsEmpty(failed.Rows);
        Assert.AreEqual(InventoryGridOutcome.Loaded, next.Outcome);
        Assert.AreEqual(2, runner.Counts);
    }

    [TestMethod]
    public async Task AReplacedRequestThatFailsReportsNoErrorAndKeepsTheCount()
    {
        var (grid, runner, _) = await GridOverAsync(60);
        await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);
        using var replaced = new CancellationTokenSource();
        runner.BeforeNextOperation = () =>
        {
            replaced.Cancel();
            throw new TimeoutException("The database did not answer.");
        };

        var failed = await grid.LoadAsync(AllRows, Page(50), timeZoneId: null, replaced.Token);
        await grid.LoadAsync(AllRows, Page(50), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual(InventoryGridOutcome.Superseded, failed.Outcome);
        Assert.AreEqual(1, runner.Counts, "Only the current request may forget the count.");
    }

    [TestMethod]
    public async Task ARequestReplacedAfterItsReadsAnsweredIsCancelledAndKeepsNoCount()
    {
        var (grid, runner, _) = await GridOverAsync(60);
        using var replaced = new CancellationTokenSource();
        runner.AfterNextList = replaced.Cancel;

        await Assert.ThrowsAsync<OperationCanceledException>(() => grid.LoadAsync(AllRows, Page(0), timeZoneId: null, replaced.Token));
        await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual(2, runner.Counts, "The replaced request's count was never published.");
    }

    [TestMethod]
    public async Task ARefusedLoadCarriesTheMessageToShow()
    {
        var (grid, _, _) = await GridOverAsync(60, roles: []);

        var refused = await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, CancellationToken.None);

        Assert.AreEqual(InventoryGridOutcome.Refused, refused.Outcome);
        Assert.AreEqual(DomainErrorTranslator.Forbidden, refused.Refusal);
        Assert.IsEmpty(refused.Rows);
    }

    [TestMethod]
    public async Task AReplacedRequestThatIsRefusedReportsNothing()
    {
        var (grid, runner, _) = await GridOverAsync(60, roles: []);
        using var replaced = new CancellationTokenSource();
        runner.BeforeNextOperation = replaced.Cancel;

        var refused = await grid.LoadAsync(AllRows, Page(0), timeZoneId: null, replaced.Token);

        Assert.AreEqual(InventoryGridOutcome.Superseded, refused.Outcome);
        Assert.IsNull(refused.Refusal);
    }

    private static PageRequest<InventoryItemSort> Page(int startIndex) => new(startIndex, 50, InventoryItemSort.Name, Descending: false);

    private static void AddHidden(FakeInventoryStore store, int count) =>
        store.Items.AddRange(Enumerable.Range(0, count).Select(n => InventoryItem.Create(
            $"/subscriptions/{GroupA.SubscriptionId}/resourceGroups/{GroupA.ResourceGroupName}/providers/Microsoft.Insights/metricAlerts/alert-{n}",
            GroupA.SubscriptionId, GroupA.ResourceGroupName, $"alert-{n}", "Microsoft.Insights/metricAlerts", "global", "{}", scanId: 1,
            new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero))));

    private static async Task<(InventoryGridSource Grid, QueriesRunner Runner, FakeInventoryStore Store)> GridOverAsync(int rows, string[]? roles = null)
    {
        var store = new FakeInventoryStore();
        var sync = new InventorySync(store, store, store, store, store, store, new FakeTimeProvider(new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero)));
        var scanner = new InventoryScanner(new FakeGroupsInventoryReader(new Dictionary<string, int> { [GroupA.ResourceGroupName] = rows }));
        await new InventorySyncCoordinator(new FakeOperationRunner(sync, scanner), TimeProvider.System, NullLogger<InventorySyncCoordinator>.Instance)
            .SyncAsync([GroupA], CancellationToken.None);
        var queries = InventoryReads.Queries(store, roles ?? [AppRoles.Admin]);
        var runner = new QueriesRunner(queries);
        return (new InventoryGridSource(runner, NullLogger.Instance), runner, store);
    }

    private sealed class QueriesRunner(InventoryQueries queries) : IOperationRunner
    {
        public int Counts { get; private set; }

        public Action? BeforeNextOperation { get; set; }

        public Action? AfterNextList { get; set; }

        public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
            where TService : notnull
        {
            var isCount = typeof(TResult) == typeof(int);
            if (isCount)
            {
                Counts++;
            }

            var before = BeforeNextOperation;
            BeforeNextOperation = null;
            before?.Invoke();
            var result = await operation((TService)(object)queries, cancellationToken);
            if (!isCount && AfterNextList is { } after)
            {
                AfterNextList = null;
                after();
            }

            return result;
        }

        public Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
            where TService : notnull => operation((TService)(object)queries, cancellationToken);
    }
}
