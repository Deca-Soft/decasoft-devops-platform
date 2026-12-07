using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryScanDescriptionTests
{
    private static readonly DateTimeOffset Started = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherSubscription = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string BuenosAires = "America/UTC/Buenos_Aires";

    [TestMethod]
    public void ARefusedRemovalSaysWhyAndThatNothingWasDeleted()
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed(InventoryScan.RemovalImplausibleCode), isConfigured: true, timeZoneId: null).Plain;

        Assert.AreEqual(
            "The last scan of rg-test stopped at Dec 5, 08:01 UTC: it would have removed most or all of the group's resources, which usually means lost read access. Nothing was deleted.",
            line);
    }

    [TestMethod]
    public void AScanRefusedForItsIdSaysAnAdministratorMustFixTheCounter()
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed(InventoryScan.ScanIdNotNewerCode), isConfigured: true, timeZoneId: null).Plain;

        Assert.AreEqual(
            "The last scan of rg-test stopped at Dec 5, 08:01 UTC: the inventory's scan id counter went back, so a scan can't tell which resources are gone. Nothing was deleted; an administrator must fix the scan id counter (see docs/17, \"Database\").",
            line);
    }

    [TestMethod]
    [DataRow(InventoryScan.ScanErrorCode)]
    [DataRow("inventory.scan_not_found")]
    [DataRow(null)]
    public void AnyOtherFailureGetsTheGenericLine(string? failureCode)
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed(failureCode), isConfigured: true, timeZoneId: null).Plain;

        Assert.AreEqual("The last scan of rg-test failed at Dec 5, 08:01 UTC; the list shows the previous data.", line);
    }

    [TestMethod]
    public void TheCodeItselfIsNeverShown()
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed("inventory.something_new"), isConfigured: true, timeZoneId: null).Plain;

        Assert.DoesNotContain("inventory.", line);
    }

    [TestMethod]
    public void EveryGroupRemovedInTheLatestRunIsNamedWithTheTotal()
    {
        IReadOnlyList<InventoryScanDto> latestPerGroup =
        [
            Removal("rg-old", 4, Started),
            Removal("rg-b", 5, Started.AddHours(1)),
            Removal("rg-a", 7, Started.AddHours(1)),
            Removal("rg-empty", 0, Started.AddHours(1)),
        ];

        var line = InventoryViewModelMapper.DescribeLatestRemoval(latestPerGroup, isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual("Removed 12 resources of rg-a, rg-b at Dec 5, 09:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", line);
    }

    [TestMethod]
    public void WhileHiddenTypesAreLeftOutTheRemovalLineSaysItsCountMayIncludeThem()
    {
        IReadOnlyList<InventoryScanDto> latestPerGroup = [Removal("rg-a", 7, Started)];

        var hiding = InventoryViewModelMapper.DescribeLatestRemoval(latestPerGroup, isConfigured: true, timeZoneId: null, hidingTypes: true)?.Plain;
        var showing = InventoryViewModelMapper.DescribeLatestRemoval(latestPerGroup, isConfigured: true, timeZoneId: null, hidingTypes: false)?.Plain;

        Assert.AreEqual(
            "Removed 7 resources of rg-a at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups). The count may include hidden types.",
            hiding);
        Assert.AreEqual("Removed 7 resources of rg-a at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", showing);
    }

    [TestMethod]
    public void AManyGroupRemovalNamesTheFirstFiveAndCountsTheRest()
    {
        IReadOnlyList<InventoryScanDto> latestPerGroup = [.. Enumerable.Range(1, 7).Select(i => Removal($"rg-{i}", 1, Started))];

        var line = InventoryViewModelMapper.DescribeLatestRemoval(latestPerGroup, isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual("Removed 7 resources of rg-1, rg-2, rg-3, rg-4, rg-5 and 2 more at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", line);
    }

    [TestMethod]
    public void ARemovalRunAsLongAsTheCapGivesExactCounts()
    {
        IReadOnlyList<InventoryScanDto> run = [.. Enumerable.Range(1, InventoryScan.LatestPerGroupMaxCount).Select(i => Removal($"rg-{i:D3}", 1, Started))];

        var line = InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual("Removed 100 resources of rg-001, rg-002, rg-003, rg-004, rg-005 and 95 more at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", line);
    }

    [TestMethod]
    public void ARemovalRunLongerThanTheCapCountsOnlyTheCapAndSaysAtLeast()
    {
        IReadOnlyList<InventoryScanDto> run = [.. Enumerable.Range(1, InventoryScan.LatestPerGroupMaxCount + 1).Select(i => Removal($"rg-{i:D3}", 1, Started))];

        var line = InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual("Removed at least 100 resources of rg-001, rg-002, rg-003, rg-004, rg-005 and at least 95 more at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", line);
    }

    [TestMethod]
    public void FailedGroupsAsManyAsTheCapGetNoCutLine()
    {
        IReadOnlyList<InventoryScanDto> failed = [.. Enumerable.Range(1, InventoryScan.LatestPerGroupMaxCount).Select(_ => Failed(null))];

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, failed, isConfigured: true, timeZoneId: null);

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount, lines);
        Assert.IsFalse(lines.Any(l => l.StartsWith("Only the first", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void FailedGroupsPastTheCapShowTheCapAndEndWithALineSayingTheListIsCut()
    {
        IReadOnlyList<InventoryScanDto> failed = [.. Enumerable.Range(1, InventoryScan.LatestPerGroupMaxCount + 1).Select(_ => Failed(null))];

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, failed, isConfigured: true, timeZoneId: null);

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount + 1, lines);
        Assert.AreEqual("Only the first 100 failed resource groups are listed; more have failed.", lines[^1]);
    }

    [TestMethod]
    public void FailedGroupsUnderTheCapGetNoCutLine()
    {
        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, [Failed(null)], isConfigured: true, timeZoneId: null);

        Assert.StartsWith("The last scan of rg-test failed at", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public void AGroupNameRemovedFromTwoSubscriptionsNamesEachSubscription()
    {
        IReadOnlyList<InventoryScanDto> run =
        [
            Removal("rg-a", 1, Started),
            Removal("rg-dup", 2, Started, OtherSubscription),
            Removal("RG-DUP", 3, Started),
        ];

        var line = InventoryViewModelMapper.DescribeLatestRemoval(run, isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual(
            "Removed 6 resources of rg-a, RG-DUP (subscription 11111111-1111-1111-1111-111111111111), rg-dup (subscription 22222222-2222-2222-2222-222222222222) at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups).",
            line);
    }

    [TestMethod]
    public void AGroupNameSeenOnceIsNotQualifiedWithItsSubscription()
    {
        var line = InventoryViewModelMapper.DescribeLatestRemoval([Removal("rg-a", 1, Started), Removal("rg-b", 1, Started, OtherSubscription)], isConfigured: true, timeZoneId: null)?.Plain;

        Assert.AreEqual("Removed 2 resources of rg-a, rg-b at Dec 5, 08:00 UTC (no longer a project environment or in Inventory:ResourceGroups).", line);
    }

    [TestMethod]
    public void AGroupNameFailingInTwoSubscriptionsNamesEachSubscription()
    {
        IReadOnlyList<InventoryScanDto> failed = [Failed("rg-dup", Subscription), Failed("RG-DUP", OtherSubscription), Failed("rg-x", Subscription)];

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, failed, isConfigured: true, timeZoneId: null);

        Assert.HasCount(3, lines);
        Assert.AreEqual("The last scan of rg-dup (subscription 11111111-1111-1111-1111-111111111111) failed at Dec 5, 08:01 UTC; the list shows the previous data.", lines[0]);
        Assert.AreEqual("The last scan of RG-DUP (subscription 22222222-2222-2222-2222-222222222222) failed at Dec 5, 08:01 UTC; the list shows the previous data.", lines[1]);
        Assert.AreEqual("The last scan of rg-x failed at Dec 5, 08:01 UTC; the list shows the previous data.", lines[2]);
    }

    [TestMethod]
    public void TheSameGroupNameFailingInAnotherSubscriptionThanTheLatestScanKeepsItsLine()
    {
        var latest = Failed("rg-dup", Subscription);

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest, [Failed("rg-dup", Subscription), Failed("rg-dup", OtherSubscription)], isConfigured: true, timeZoneId: null);

        Assert.AreEqual(
            "The last scan of rg-dup (subscription 22222222-2222-2222-2222-222222222222) failed at Dec 5, 08:01 UTC; the list shows the previous data.",
            Assert.ContainsSingle(lines),
            "Only the latest scan's own record is left out; its own line names the same group, so this one names its subscription.");
    }

    [TestMethod]
    public void ARemovalThatDeletedNothingShowsNoLine()
    {
        var line = InventoryViewModelMapper.DescribeLatestRemoval([Removal("rg-a", 0, Started)], isConfigured: true, timeZoneId: null)?.Plain;

        Assert.IsNull(line);
    }

    [TestMethod]
    public void EachGroupTheLatestRunMissedSaysItCouldNotBeScannedAndHowOldItsDataIs()
    {
        var completed = new InventoryScanDto(Subscription, "rg-missed", InventoryScanStatus.Completed, Started, Started.AddMinutes(2), 3, 0, null, InventoryScanKind.Scan);
        var stuck = new InventoryScanDto(Subscription, "rg-stuck", InventoryScanStatus.Running, Started.AddHours(6), null, 0, 0, null, InventoryScanKind.Scan);
        var unscanned = Unscanned(
            new InventoryUnscannedGroupDto(Subscription, "rg-missed", completed),
            new InventoryUnscannedGroupDto(Subscription, "rg-new", LatestScan: null),
            new InventoryUnscannedGroupDto(Subscription, "rg-stuck", stuck));

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, [], unscanned, isConfigured: true, timeZoneId: null);

        Assert.HasCount(3, lines);
        Assert.AreEqual("rg-missed couldn't be scanned in the latest run; the list shows its data from Dec 5, 08:02 UTC.", lines[0]);
        Assert.AreEqual("rg-new hasn't been scanned yet; the list has no data for it.", lines[1]);
        Assert.AreEqual("rg-stuck couldn't be scanned: its scan started at Dec 5, 14:00 UTC never finished; the list shows its data from then or earlier.", lines[2]);
    }

    [TestMethod]
    public void AnUnscannedGroupNamedLikeAFailedGroupOfAnotherSubscriptionNamesBothSubscriptions()
    {
        var unscanned = Unscanned(new InventoryUnscannedGroupDto(OtherSubscription, "RG-DUP", LatestScan: null));

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, [Failed("rg-dup", Subscription)], unscanned, isConfigured: true, timeZoneId: null);

        Assert.HasCount(2, lines);
        Assert.AreEqual("The last scan of rg-dup (subscription 11111111-1111-1111-1111-111111111111) failed at Dec 5, 08:01 UTC; the list shows the previous data.", lines[0]);
        Assert.AreEqual("RG-DUP (subscription 22222222-2222-2222-2222-222222222222) hasn't been scanned yet; the list has no data for it.", lines[1]);
    }

    [TestMethod]
    public void AnUnscannedGroupNamedLikeTheRunningLatestScanNamesItsSubscription()
    {
        var latest = new InventoryScanDto(Subscription, "rg-dup", InventoryScanStatus.Running, Started, null, 0, 0, null, InventoryScanKind.Scan);

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest, [], Unscanned(new InventoryUnscannedGroupDto(OtherSubscription, "rg-dup", LatestScan: null)), isConfigured: true, timeZoneId: null);

        Assert.AreEqual("rg-dup (subscription 22222222-2222-2222-2222-222222222222) hasn't been scanned yet; the list has no data for it.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public void ARunningLatestScanListedAsUnscannedIsShownOnceInTheScanLineAsNeverFinished()
    {
        var latest = new InventoryScanDto(Subscription, "rg-a", InventoryScanStatus.Running, Started, null, 0, 0, null, InventoryScanKind.Scan);
        var unscanned = Unscanned(
            new InventoryUnscannedGroupDto(Subscription, "RG-A", latest),
            new InventoryUnscannedGroupDto(Subscription, "rg-b", LatestScan: null));

        var scanLine = InventoryViewModelMapper.DescribeScan(latest, unscanned, isConfigured: true, timeZoneId: null).Plain;
        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest, [], unscanned, isConfigured: true, timeZoneId: null);

        Assert.AreEqual("The last scan of rg-a started at Dec 5, 08:00 UTC and never finished; the list shows its data from then or earlier.", scanLine);
        Assert.AreEqual("rg-b hasn't been scanned yet; the list has no data for it.", Assert.ContainsSingle(lines), "The scan line already names rg-a.");
    }

    [TestMethod]
    public void ARunningLatestScanNotListedAsUnscannedIsStillScanning()
    {
        var latest = new InventoryScanDto(Subscription, "rg-a", InventoryScanStatus.Running, Started, null, 0, 0, null, InventoryScanKind.Scan);

        var scanLine = InventoryViewModelMapper.DescribeScan(latest, Unscanned(new InventoryUnscannedGroupDto(OtherSubscription, "rg-a", LatestScan: null)), isConfigured: true, timeZoneId: null).Plain;

        Assert.AreEqual("Scanning rg-a since Dec 5, 08:00 UTC…", scanLine);
    }

    [TestMethod]
    public void AGroupNamedLikeTheLatestScanInAnotherSubscriptionStillNamesBoth()
    {
        var latest = new InventoryScanDto(Subscription, "rg-a", InventoryScanStatus.Running, Started, null, 0, 0, null, InventoryScanKind.Scan);
        var unscanned = Unscanned(
            new InventoryUnscannedGroupDto(Subscription, "rg-a", latest),
            new InventoryUnscannedGroupDto(OtherSubscription, "rg-a", LatestScan: null));

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest, [], unscanned, isConfigured: true, timeZoneId: null);

        Assert.AreEqual("rg-a (subscription 22222222-2222-2222-2222-222222222222) hasn't been scanned yet; the list has no data for it.", Assert.ContainsSingle(lines));
    }

    [TestMethod]
    public void MoreConfiguredGroupsThanTheCheckCoversEndWithALineSayingSo()
    {
        var unscanned = new InventoryUnscannedGroupsDto([new InventoryUnscannedGroupDto(Subscription, "rg-new", LatestScan: null)], MoreConfiguredThanChecked: true);

        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, [], unscanned, isConfigured: true, timeZoneId: null);

        Assert.HasCount(2, lines);
        Assert.AreEqual("Only the first 100 inventoried resource groups are checked for a scan the latest run missed.", lines[1]);
    }

    [TestMethod]
    public void WithoutAConfiguredGroupNoUnscannedLineIsShown()
    {
        var lines = InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, [], Unscanned(new InventoryUnscannedGroupDto(Subscription, "rg-new", LatestScan: null)), isConfigured: false, timeZoneId: null);

        Assert.IsEmpty(lines);
    }

    [TestMethod]
    public void EachGroupLineSaysWhetherItFailedWasMissedOrIsNotScannedYet()
    {
        var completed = new InventoryScanDto(Subscription, "rg-missed", InventoryScanStatus.Completed, Started, Started.AddMinutes(2), 3, 0, null, InventoryScanKind.Scan);
        var stuck = new InventoryScanDto(Subscription, "rg-stuck", InventoryScanStatus.Running, Started.AddHours(6), null, 0, 0, null, InventoryScanKind.Scan);
        var unscanned = new InventoryUnscannedGroupsDto(
            [
                new InventoryUnscannedGroupDto(Subscription, "rg-missed", completed),
                new InventoryUnscannedGroupDto(Subscription, "rg-new", LatestScan: null),
                new InventoryUnscannedGroupDto(Subscription, "rg-stuck", stuck),
            ],
            MoreConfiguredThanChecked: true);

        var lines = InventoryViewModelMapper.DescribeOtherGroups(latest: null, [Failed("rg-failed", Subscription)], unscanned, isConfigured: true, timeZoneId: null);

        CollectionAssert.AreEqual(
            new[] { InventoryStatusKind.Failed, InventoryStatusKind.Missed, InventoryStatusKind.NotScannedYet, InventoryStatusKind.Missed, InventoryStatusKind.Information },
            lines.Select(line => line.Kind).ToArray(),
            string.Join(Environment.NewLine, lines));
        CollectionAssert.AreEqual(
            InventoryViewModelMapper.DescribeOtherFailedGroups(latest: null, [Failed("rg-failed", Subscription)], unscanned, isConfigured: true, timeZoneId: null).ToArray(),
            lines.Select(line => line.Text.Plain).ToArray());
    }

    [TestMethod]
    public void EveryLineShowsItsTimesInTheViewersZoneEachWithItsExactUtcTime()
    {
        var unscanned = Unscanned(new InventoryUnscannedGroupDto(Subscription, "rg-missed",
            new InventoryScanDto(Subscription, "rg-missed", InventoryScanStatus.Completed, Started, Started.AddMinutes(2), 3, 0, null, InventoryScanKind.Scan)));

        var scanLine = InventoryViewModelMapper.DescribeScan(Failed(null), unscanned, isConfigured: true, BuenosAires);
        var groupLine = Assert.ContainsSingle(InventoryViewModelMapper.DescribeOtherGroups(latest: null, [], unscanned, isConfigured: true, BuenosAires));
        var removalLine = InventoryViewModelMapper.DescribeLatestRemoval([Removal("rg-a", 2, Started)], isConfigured: true, BuenosAires);

        Assert.AreEqual("The last scan of rg-test failed at Dec 5, 05:01; the list shows the previous data.", scanLine.Plain);
        Assert.AreEqual("2026-12-05 08:01:00 UTC", Assert.ContainsSingle(part => part.Time is not null, scanLine.Parts).Time!.UtcTitle);
        Assert.AreEqual("rg-missed couldn't be scanned in the latest run; the list shows its data from Dec 5, 05:02.", groupLine.Text.Plain);
        Assert.AreEqual("2026-12-05 08:02:00 UTC", Assert.ContainsSingle(part => part.Time is not null, groupLine.Text.Parts).Time!.UtcTitle);
        Assert.AreEqual("Removed 2 resources of rg-a at Dec 5, 05:00 (no longer a project environment or in Inventory:ResourceGroups).", removalLine?.Plain);
        Assert.AreEqual("2026-12-05 08:00:00 UTC", Assert.ContainsSingle(part => part.Time is not null, removalLine!.Parts).Time!.UtcTitle);
    }

    [TestMethod]
    public void ALineWithoutATimeHasNoTimePart()
    {
        var line = InventoryViewModelMapper.DescribeScan(scan: null, isConfigured: true, BuenosAires);

        Assert.AreEqual("Not scanned yet. The first scan runs on Scan now or at the next scheduled run.", line.Plain);
        Assert.IsTrue(line.Parts.All(part => part.Time is null));
    }

    private static InventoryUnscannedGroupsDto Unscanned(params InventoryUnscannedGroupDto[] groups) => new(groups, MoreConfiguredThanChecked: false);

    private static InventoryScanDto Failed(string? failureCode) =>
        new(Subscription, "rg-test", InventoryScanStatus.Failed, Started, Started.AddMinutes(1), ItemsSeen: 0, ItemsRemoved: 0, failureCode, InventoryScanKind.Scan);

    private static InventoryScanDto Failed(string resourceGroup, Guid subscriptionId) =>
        new(subscriptionId, resourceGroup, InventoryScanStatus.Failed, Started, Started.AddMinutes(1), ItemsSeen: 0, ItemsRemoved: 0, FailureCode: null, InventoryScanKind.Scan);

    private static InventoryScanDto Removal(string resourceGroup, int removed, DateTimeOffset at, Guid? subscriptionId = null) =>
        new(subscriptionId ?? Subscription, resourceGroup, InventoryScanStatus.Completed, at, at, ItemsSeen: 0, ItemsRemoved: removed, FailureCode: null, InventoryScanKind.Removal);
}
