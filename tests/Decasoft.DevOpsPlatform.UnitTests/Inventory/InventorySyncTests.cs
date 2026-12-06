using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventorySyncTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly ResourceGroupScope Scope = ResourceGroupScope.Create(Guid.Parse("11111111-1111-1111-1111-111111111111"), "rg-test");

    [TestMethod]
    public async Task AFirstScanAddsEveryResourceAndCompletes()
    {
        var store = new FakeInventoryStore();

        var outcomes = await Coordinator(store, [[Resource("a"), Resource("b")], [Resource("c")]]).SyncAsync([Scope], CancellationToken.None);

        Assert.AreEqual("a,b,c", string.Join(',', store.Items.Select(i => i.Name).Order()));
        Assert.IsTrue(outcomes.Single().Succeeded);
        Assert.AreEqual(3, outcomes.Single().ItemsSeen);
        Assert.AreEqual(InventoryScanStatus.Completed, store.Scans.Single().Status);
    }

    [TestMethod]
    public async Task ASecondScanUpdatesInPlaceAndDeletesWhatAzureNoLongerReports()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);

        var outcomes = await Coordinator(store, [[Resource("a", location: "northeurope")]]).SyncAsync([Scope], CancellationToken.None);

        var item = store.Items.Single();
        Assert.AreEqual("a", item.Name);
        Assert.AreEqual("northeurope", item.Location);
        Assert.AreEqual(1, outcomes.Single().ItemsRemoved);
    }

    [TestMethod]
    public async Task TheSameResourceInOneBatchIsStoredOnce()
    {
        var store = new FakeInventoryStore();

        await Coordinator(store, [[Resource("a")], [Resource("A")]]).SyncAsync([Scope], CancellationToken.None);

        Assert.HasCount(1, store.Items);
    }

    [TestMethod]
    public async Task TheSameResourceInTwoBatchesIsStoredOnce()
    {
        // Resource Graph can repeat a row when resources change while paging. The second copy lands in a
        // later batch, so it must be found through the stored hash, not the in-memory dedupe.
        var store = new FakeInventoryStore();
        var firstPage = Enumerable.Range(0, InventorySyncCoordinator.BatchSize - 1).Select(n => Resource($"r{n}")).Append(Resource("a")).ToList();

        await Coordinator(store, [firstPage, [Resource("A")]]).SyncAsync([Scope], CancellationToken.None);

        Assert.AreEqual(1, store.Items.Count(i => string.Equals(i.Name, "a", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual("A", store.Items.Single(i => string.Equals(i.Name, "a", StringComparison.OrdinalIgnoreCase)).Name);
    }

    [TestMethod]
    public async Task AnEmptyResultForAGroupWithRowsDeletesNothing()
    {
        // Resource Graph returns nothing (no error) when the identity lost read access.
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);

        var outcomes = await Coordinator(store, [[]]).SyncAsync([Scope], CancellationToken.None);

        Assert.IsFalse(outcomes.Single().Succeeded);
        Assert.HasCount(2, store.Items);
        Assert.AreEqual(InventoryScanStatus.Failed, store.Scans[^1].Status);
    }

    [TestMethod]
    public async Task RemovingMostOfALargeGroupIsRefused()
    {
        var store = new FakeInventoryStore();
        var all = Enumerable.Range(0, 10).Select(n => Resource($"r{n}")).ToList();
        await Coordinator(store, [all]).SyncAsync([Scope], CancellationToken.None);

        var outcomes = await Coordinator(store, [all.Take(4).ToList()]).SyncAsync([Scope], CancellationToken.None);

        Assert.IsFalse(outcomes.Single().Succeeded, "6 of 10 is over half.");
        Assert.HasCount(10, store.Items);
    }

    [TestMethod]
    public async Task RemovingAFewRowsOfALargeGroupIsAccepted()
    {
        var store = new FakeInventoryStore();
        var all = Enumerable.Range(0, 10).Select(n => Resource($"r{n}")).ToList();
        await Coordinator(store, [all]).SyncAsync([Scope], CancellationToken.None);

        var outcomes = await Coordinator(store, [all.Take(7).ToList()]).SyncAsync([Scope], CancellationToken.None);

        Assert.IsTrue(outcomes.Single().Succeeded);
        Assert.AreEqual(3, outcomes.Single().ItemsRemoved);
    }

    [TestMethod]
    public async Task AResourceTheTableCantHoldIsSkippedAndAKnownOneIsKept()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);
        var tooLong = new string('x', InventoryItem.NameMaxLength + 1);

        // "a" now comes back with a name the column can't hold; "new" is new and also too long.
        var outcomes = await Coordinator(store,
            [[Resource("a") with { Name = tooLong }, Resource("b"), Resource("new") with { Name = tooLong }]]).SyncAsync([Scope], CancellationToken.None);

        Assert.IsTrue(outcomes.Single().Succeeded, "One bad resource doesn't fail the scan.");
        Assert.AreEqual("a,b", string.Join(',', store.Items.Select(i => i.Name).Order()), "a keeps its last good name and isn't deleted.");
    }

    [TestMethod]
    public async Task AnHttpTimeoutMarksTheScanFailed()
    {
        // Azure.Core reports a timeout as TaskCanceledException although nobody cancelled the job.
        var store = new FakeInventoryStore();
        var reader = new FakeInventoryReader([[Resource("a")]]) { FailOnPage = 0, Failure = new TaskCanceledException("timeout") };

        var outcomes = await Coordinator(store, reader).SyncAsync([Scope, Scope with { }], CancellationToken.None);

        Assert.HasCount(2, outcomes, "The other resource groups still run.");
        Assert.IsTrue(outcomes.All(o => !o.Succeeded));
        Assert.IsTrue(store.Scans.All(s => s.Status == InventoryScanStatus.Failed));
    }

    [TestMethod]
    public async Task WhenMarkingAScanFailedAlsoFailsTheNextGroupStillRuns()
    {
        // Saves: 1 starts rg-a's scan, 2 marks it failed and throws, then rg-b starts, writes its batch and completes.
        var store = new FakeInventoryStore { FailOnSave = 2 };
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var failing = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-a");
        var healthy = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-b");
        var reader = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-b"] = 2 }) { Failing = new HashSet<string> { "rg-a" } };

        var outcomes = await Coordinator(store, reader, logger).SyncAsync([failing, healthy], CancellationToken.None);

        Assert.HasCount(2, outcomes);
        Assert.IsFalse(outcomes[0].Succeeded);
        Assert.IsTrue(outcomes[1].Succeeded);
        Assert.AreEqual(InventoryScanStatus.Running, store.Scans.Single(s => s.ResourceGroup == "rg-a").Status, "The failed save changed nothing.");
        Assert.HasCount(2, store.Items);
        var markFailure = Assert.ContainsSingle(e => e.State.Any(p => p.Key == "ErrorType" && Equals(p.Value, nameof(TimeoutException))), logger.Entries);
        Assert.IsNull(markFailure.Exception, "Invariant 11: the exception, and its message, stay out of the log.");
        Assert.IsFalse(logger.Entries.SelectMany(e => e.State).Any(p => p.Value is string text && text.Contains("did not answer", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AScanWhoseIdItsGroupsRowsAlreadyPassedIsRefusedAndDeletesNothing()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);
        store.TruncateScans();
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        var outcome = Assert.ContainsSingle(await Coordinator(store, new FakeInventoryReader([[Resource("a")]]), logger).SyncAsync([Scope], CancellationToken.None));

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("a,b", string.Join(',', store.Items.Select(i => i.Name).Order()));
        var refused = Assert.ContainsSingle(store.Scans);
        Assert.AreEqual(InventoryScanStatus.Failed, refused.Status, "Never left Running.");
        Assert.AreEqual(InventoryScan.ScanIdNotNewerCode, refused.FailureCode);
        Assert.AreEqual(refused.Id, outcome.ScanId);
        var entry = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(LogLevel.Error, entry.Level, "Only an administrator can fix it.");
        Assert.AreEqual(InventoryScan.ScanIdNotNewerCode, entry.State.SingleOrDefault(p => p.Key == "ErrorCode").Value);
        Assert.IsNull(entry.Exception);
    }

    [TestMethod]
    public async Task AnotherGroupsNewerRowsDoNotRefuseAScan()
    {
        var store = new FakeInventoryStore();
        var other = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-other");
        await Coordinator(store, [[Resource("x", scope: other)]]).SyncAsync([other], CancellationToken.None);
        await Coordinator(store, [[Resource("x", scope: other)]]).SyncAsync([other], CancellationToken.None);
        store.TruncateScans();

        var outcome = Assert.ContainsSingle(await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None));

        Assert.IsTrue(outcome.Succeeded, "Only rows of the scanned group decide what its scan deletes.");
    }

    [TestMethod]
    public async Task AScanOlderThanAnotherRecordOfItsGroupIsRefused()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None);
        store.ReseedScans(1001);
        var failing = new FakeGroupsInventoryReader(new Dictionary<string, int>()) { Failing = new HashSet<string> { Scope.ResourceGroupName } };
        await Coordinator(store, failing).SyncAsync([Scope], CancellationToken.None);
        store.ReseedScans(2);

        var outcome = Assert.ContainsSingle(await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None));

        Assert.IsFalse(outcome.Succeeded, "Scan 1001's failure would otherwise stay the group's newest record.");
        var refused = store.Scans.Single(s => s.Id == 2);
        Assert.AreEqual($"{InventoryScanStatus.Failed}|{InventoryScan.ScanIdNotNewerCode}", $"{refused.Status}|{refused.FailureCode}");
    }

    [TestMethod]
    public async Task WhenTheNewestCheckFailsTheScanIsMarkedFailedNotLeftRunning()
    {
        var store = new FakeInventoryStore { NewestCheckFailure = new TimeoutException("The database did not answer.") };

        var outcome = Assert.ContainsSingle(await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None));

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(Assert.ContainsSingle(store.Scans).Id, outcome.ScanId);
        Assert.AreEqual($"{InventoryScanStatus.Failed}|{InventoryScan.ScanErrorCode}", $"{store.Scans[0].Status}|{store.Scans[0].FailureCode}");
        Assert.IsEmpty(store.Items);
    }

    [TestMethod]
    public async Task AStartRefusedWithADomainErrorLogsItsCodeButNotItsMessage()
    {
        var store = new FakeInventoryStore { FailOnSave = 1, SaveFailure = new DomainException("inventory.test_refusal", DomainErrorKind.Rule, "secret detail") };
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        var outcome = Assert.ContainsSingle(await Coordinator(store, new FakeInventoryReader([[Resource("a")]]), logger).SyncAsync([Scope], CancellationToken.None));

        Assert.IsNull(outcome.ScanId);
        var entry = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(LogLevel.Error, entry.Level);
        Assert.AreEqual("inventory.test_refusal", entry.State.SingleOrDefault(p => p.Key == "ErrorCode").Value);
        Assert.IsFalse(entry.State.Any(p => p.Value is string text && text.Contains("secret detail", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task WhenStartingAScanFailsTheNextGroupStillRuns()
    {
        var store = new FakeInventoryStore { FailOnSave = 1 };
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var failing = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-a");
        var healthy = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-b");
        var reader = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 2 });

        var outcomes = await Coordinator(store, reader, logger).SyncAsync([failing, healthy], CancellationToken.None);

        Assert.HasCount(2, outcomes);
        Assert.IsFalse(outcomes[0].Succeeded);
        Assert.IsNull(outcomes[0].ScanId);
        Assert.IsTrue(outcomes[1].Succeeded);
        Assert.AreEqual(outcomes[1].ScanId, Assert.ContainsSingle(store.DeletedForScans), "Only rg-b's completed scan deleted anything.");
        Assert.HasCount(2, store.Items);
        var startFailure = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(nameof(TimeoutException), startFailure.State.SingleOrDefault(p => p.Key == "ErrorType").Value);
        Assert.IsNull(startFailure.Exception, "Invariant 11: the exception, and its message, stay out of the log.");
        Assert.IsFalse(startFailure.State.Any(p => p.Value is string text && text.Contains("did not answer", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task WhenStartingAScanFailsWhileTheHostStopsNoOtherGroupStarts()
    {
        using var stopping = new CancellationTokenSource();
        var store = new FakeInventoryStore { FailOnSave = 1, OnSaveFailure = stopping.Cancel };
        var failing = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-a");
        var healthy = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-b");
        var reader = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-a"] = 1, ["rg-b"] = 2 });

        await Assert.ThrowsAsync<TimeoutException>(() => Coordinator(store, reader).SyncAsync([failing, healthy], stopping.Token));

        Assert.IsFalse(store.Scans.Any(s => s.ResourceGroup == "rg-b"), "rg-b never started.");
    }

    [TestMethod]
    public async Task WhenMarkingAScanFailedFailsWhileTheHostStopsNoOtherGroupStarts()
    {
        using var stopping = new CancellationTokenSource();
        var store = new FakeInventoryStore { FailOnSave = 2, OnSaveFailure = stopping.Cancel };
        var failing = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-a");
        var healthy = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-b");
        var reader = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-b"] = 2 }) { Failing = new HashSet<string> { "rg-a" } };

        await Assert.ThrowsAsync<TimeoutException>(() => Coordinator(store, reader).SyncAsync([failing, healthy], stopping.Token));

        Assert.IsFalse(store.Scans.Any(s => s.ResourceGroup == "rg-b"), "rg-b never started.");
    }

    [TestMethod]
    public async Task AScanThatFailedIsMarkedFailedEvenIfTheHostStartsStoppingMeanwhile()
    {
        using var stopping = new CancellationTokenSource();
        var store = new FakeInventoryStore { OnScanLoaded = stopping.Cancel };
        var reader = new FakeGroupsInventoryReader(new Dictionary<string, int>()) { Failing = new HashSet<string> { Scope.ResourceGroupName } };

        var outcomes = await Coordinator(store, reader).SyncAsync([Scope], stopping.Token);

        Assert.IsFalse(outcomes.Single().Succeeded);
        Assert.AreEqual(InventoryScanStatus.Failed, store.Scans.Single().Status);
    }

    [TestMethod]
    public async Task ARefusedRemovalStoresAndLogsItsCodeButNotItsMessage()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await Coordinator(store, new FakeInventoryReader([[]]), logger).SyncAsync([Scope], CancellationToken.None);

        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, store.Scans[^1].FailureCode);
        Assert.AreEqual(LogLevel.Warning, logger.Entries.Single().Level);
        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, LoggedValue(logger, "ErrorCode"));
        Assert.IsNull(logger.Entries.Single().Exception, "The exception, and its message, stay out of the log.");
        Assert.IsFalse(logger.Entries.Single().State.Any(p => p.Value is string text && text.Contains("would delete", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AnAzureFailureStoresTheGenericCodeAndLogsOnlyTheErrorType()
    {
        var store = new FakeInventoryStore();
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var reader = new FakeInventoryReader([[Resource("a")]]) { FailOnPage = 0 };

        await Coordinator(store, reader, logger).SyncAsync([Scope], CancellationToken.None);

        Assert.AreEqual(InventoryScan.ScanErrorCode, store.Scans.Single().FailureCode);
        Assert.AreEqual(nameof(InvalidOperationException), LoggedValue(logger, "ErrorType"));
        Assert.IsNull(LoggedValue(logger, "ErrorCode"));
        Assert.IsNull(logger.Entries.Single().Exception, "Azure messages can carry resource names and request details.");
    }

    [TestMethod]
    public async Task ADomainErrorThatIsNotARuleIsLoggedAsAFailureNotARefusal()
    {
        var store = new FakeInventoryStore();
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var duplicate = new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
        var reader = new FakeInventoryReader([[Resource("a")]]) { FailOnPage = 0, Failure = duplicate };

        await Coordinator(store, reader, logger).SyncAsync([Scope], CancellationToken.None);

        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, store.Scans.Single().FailureCode);
        Assert.AreEqual(PersistenceErrorCodes.DuplicateKey, LoggedValue(logger, "ErrorCode"));
        Assert.DoesNotContain("refused", (string)LoggedValue(logger, "{OriginalFormat}")!);
    }

    [TestMethod]
    public async Task ARefusalIsLoggedAsARefusal()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None);
        var logger = new RecordingLogger<InventorySyncCoordinator>();

        await Coordinator(store, new FakeInventoryReader([[]]), logger).SyncAsync([Scope], CancellationToken.None);

        Assert.Contains("refused", (string)LoggedValue(logger, "{OriginalFormat}")!);
    }

    [TestMethod]
    public async Task ADomainCodeLongerThanTheColumnStoresTheGenericCodeAndLogsOnlyTheType()
    {
        var store = new FakeInventoryStore();
        var logger = new RecordingLogger<InventorySyncCoordinator>();
        var longCode = new DomainException(new string('c', InventoryScan.FailureCodeMaxLength + 1), DomainErrorKind.Rule, "Too long.");
        var reader = new FakeInventoryReader([[Resource("a")]]) { FailOnPage = 0, Failure = longCode };

        await Coordinator(store, reader, logger).SyncAsync([Scope], CancellationToken.None);

        Assert.AreEqual(InventoryScan.ScanErrorCode, store.Scans.Single().FailureCode);
        Assert.AreEqual(nameof(DomainException), LoggedValue(logger, "ErrorType"));
        Assert.IsNull(LoggedValue(logger, "ErrorCode"));
    }

    [TestMethod]
    public async Task ARefusedGroupIsShownAlthoughAnotherGroupWasScannedAfterIt()
    {
        var store = new FakeInventoryStore();
        var refused = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-a");
        var healthy = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-b");
        await Coordinator(store, [[Resource("a1", scope: refused), Resource("a2", scope: refused)]]).SyncAsync([refused], CancellationToken.None);
        await Coordinator(store, [[]]).SyncAsync([refused], CancellationToken.None);
        await Coordinator(store, [[Resource("b1", scope: healthy)]]).SyncAsync([healthy], CancellationToken.None);

        var queries = new InventoryQueries(store, store, new RoleAuthorizer(new FakeCurrentUser(AppRoles.Viewer)));
        var latest = await queries.GetLatestScanAsync(CancellationToken.None);
        var perGroup = await queries.ListLatestFailedScanPerGroupAsync(CancellationToken.None);
        var failedLines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest, perGroup, isConfigured: true);

        Assert.AreEqual(InventoryScanStatus.Completed, latest?.Status, "rg-b was scanned last.");
        var line = Assert.ContainsSingle(failedLines);
        Assert.StartsWith("The last scan of rg-a stopped at", line);
    }

    [TestMethod]
    public async Task AGroupWhoseNewestScanSucceededIsNotShownAsFailed()
    {
        var store = new FakeInventoryStore();
        var other = ResourceGroupScope.Create(Scope.SubscriptionId, "rg-b");
        await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None);
        await Coordinator(store, new FakeInventoryReader([[Resource("a")]]) { FailOnPage = 0 }).SyncAsync([Scope], CancellationToken.None);
        await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None);
        await Coordinator(store, [[Resource("b1", scope: other)]]).SyncAsync([other], CancellationToken.None);

        var queries = new InventoryQueries(store, store, new RoleAuthorizer(new FakeCurrentUser(AppRoles.Viewer)));
        var failedLines = InventoryViewModelMapper.DescribeOtherFailedGroups(
            await queries.GetLatestScanAsync(CancellationToken.None), await queries.ListLatestFailedScanPerGroupAsync(CancellationToken.None), isConfigured: true);

        Assert.IsEmpty(failedLines);
    }

    [TestMethod]
    public async Task ACompletedScanHasNoFailureCode()
    {
        var store = new FakeInventoryStore();

        await Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], CancellationToken.None);

        Assert.IsNull(store.Scans.Single().FailureCode);
    }

    [TestMethod]
    public async Task ShuttingDownStartsNoScan()
    {
        var store = new FakeInventoryStore();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Coordinator(store, [[Resource("a")]]).SyncAsync([Scope], cancelled.Token));
        Assert.IsEmpty(store.Scans);
    }

    [TestMethod]
    public async Task AFailedScanDeletesNothingAndIsMarkedFailed()
    {
        var store = new FakeInventoryStore();
        await Coordinator(store, [[Resource("a"), Resource("b")]]).SyncAsync([Scope], CancellationToken.None);

        var reader = new FakeInventoryReader([[Resource("a")], [Resource("c")]]) { FailOnPage = 1 };
        var outcomes = await Coordinator(store, reader).SyncAsync([Scope], CancellationToken.None);

        Assert.IsFalse(outcomes.Single().Succeeded);
        Assert.AreEqual(InventoryScanStatus.Failed, store.Scans[^1].Status);
        Assert.AreEqual("a,b", string.Join(',', store.Items.Select(i => i.Name).Order()), "b stays: the run that missed it didn't finish.");
        Assert.HasCount(1, store.DeletedForScans, "Only the first, completed scan deleted.");
    }

    [TestMethod]
    public async Task ResourcesAreWrittenInBatches()
    {
        var store = new FakeInventoryStore();
        var page = Enumerable.Range(0, InventorySyncCoordinator.BatchSize * 2 + 1).Select(n => Resource($"r{n}")).ToList();

        await Coordinator(store, [page]).SyncAsync([Scope], CancellationToken.None);

        // Start + 3 batches + complete.
        Assert.AreEqual(5, store.Saves);
        Assert.HasCount(page.Count, store.Items);
    }

    [TestMethod]
    public void TagsAreStoredInAStableOrder()
    {
        var json = InventorySync.TagsToJson(new Dictionary<string, string> { ["owner"] = "sebs", ["env"] = "test" });

        Assert.AreEqual("""{"env":"test","owner":"sebs"}""", json);
    }

    [TestMethod]
    public void BlankFilterTextMeansNoFilter()
    {
        var filter = InventoryQueries.Normalize(new InventoryItemFilter("  rg  ", " ", null));

        Assert.AreEqual(new InventoryItemFilter("rg", null, null), filter);
    }

    private static InventorySyncCoordinator Coordinator(FakeInventoryStore store, IReadOnlyList<IReadOnlyList<InventoryResource>> pages) =>
        Coordinator(store, new FakeInventoryReader(pages));

    private static InventorySyncCoordinator Coordinator(FakeInventoryStore store, IInventoryReader reader, ILogger<InventorySyncCoordinator>? logger = null)
    {
        var sync = new InventorySync(store, store, store, store, store, store, new FakeTimeProvider(Now));
        var runner = new FakeOperationRunner(sync, new InventoryScanner(reader));
        return new InventorySyncCoordinator(runner, new FakeTimeProvider(Now), logger ?? NullLogger<InventorySyncCoordinator>.Instance);
    }

    private static object? LoggedValue(RecordingLogger<InventorySyncCoordinator> logger, string key) =>
        logger.Entries.Single().State.SingleOrDefault(p => p.Key == key).Value;

    private static InventoryResource Resource(string name, string location = "westeurope", ResourceGroupScope? scope = null)
    {
        scope ??= Scope;
        return new(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/{name}",
            name,
            "Microsoft.Web/sites",
            location,
            new Dictionary<string, string>());
    }
}
