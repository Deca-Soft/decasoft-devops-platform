using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Changes;

namespace Decasoft.DevOpsPlatform.AzureTests;

[TestClass]
public sealed class ChangeFeedLiveChecksTests
{
    private const string QueueAccount = "stqueue";
    private static readonly Uri QueueUri = new("https://stqueue.queue.core.windows.net/changes");
    private static readonly Guid DeliveryPrincipal = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly ChangeIngestionResult SomeDiscarded = new(Received: 4, Recorded: 1, Duplicates: 0, Poisoned: 0, Discarded: 3);

    [TestMethod]
    public void AQueueWithOnlyDiscardedNoiseSaysSoInsteadOfAskingForAChange()
    {
        var total = new ChangeIngestionResult(Received: 3, Recorded: 0, Duplicates: 0, Poisoned: 0, Discarded: 3);

        var failure = Assert.ThrowsExactly<AssertFailedException>(() => ChangeFeedLiveChecks.SomethingWasRecorded(total));

        Assert.Contains("the queue held only discarded noise", failure.Message);
    }

    [TestMethod]
    public void AQueueWithNoiseAndPoisonDoesNotBlameOnlyTheNoise()
    {
        var total = new ChangeIngestionResult(Received: 3, Recorded: 0, Duplicates: 0, Poisoned: 1, Discarded: 2);

        var failure = Assert.ThrowsExactly<AssertFailedException>(() => ChangeFeedLiveChecks.SomethingWasRecorded(total));

        Assert.DoesNotContain("only discarded noise", failure.Message);
        Assert.Contains("1 poisoned", failure.Message);
        Assert.Contains("2 discarded", failure.Message);
    }

    [TestMethod]
    public void AQueueWithNoiseAndDuplicatesDoesNotBlameOnlyTheNoise()
    {
        var total = new ChangeIngestionResult(Received: 3, Recorded: 0, Duplicates: 2, Poisoned: 0, Discarded: 1);

        var failure = Assert.ThrowsExactly<AssertFailedException>(() => ChangeFeedLiveChecks.SomethingWasRecorded(total));

        Assert.DoesNotContain("only discarded noise", failure.Message);
        Assert.Contains("2 duplicates", failure.Message);
    }

    [TestMethod]
    public void AnEmptyQueueAsksForAChangeInTheTestGroup()
    {
        var total = new ChangeIngestionResult(Received: 0, Recorded: 0, Duplicates: 0, Poisoned: 0, Discarded: 0);

        var failure = Assert.ThrowsExactly<AssertFailedException>(() => ChangeFeedLiveChecks.SomethingWasRecorded(total));

        Assert.Contains("Make a change in the test group first", failure.Message);
        Assert.DoesNotContain("only discarded noise", failure.Message);
    }

    [TestMethod]
    public void ARecordedChangePassesEvenWithNoiseDiscarded()
    {
        ChangeFeedLiveChecks.SomethingWasRecorded(SomeDiscarded);
    }

    [TestMethod]
    public void AStoredSuccessfulSasListingByTheDeliveryPrincipalFailsNamingTheRow()
    {
        var saved = new[] { TagWrite(), DeliverySasListing("evt-noise") };

        var failure = Assert.ThrowsExactly<AssertFailedException>(
            () => ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved));

        Assert.Contains("evt-noise", failure.Message);
        Assert.Contains("ServicePrincipal", failure.Message);
        Assert.Contains("Succeeded", failure.Message);
        Assert.Contains("look at it", failure.Message);
        Assert.DoesNotContain("evt-tag", failure.Message);
    }

    [TestMethod]
    public void AStoredFailedSasListingByTheDeliveryPrincipalFailsWithItsStatus()
    {
        var saved = new[] { DeliverySasListing("evt-failed", status: "Failed") };

        var failure = Assert.ThrowsExactly<AssertFailedException>(
            () => ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved));

        Assert.Contains("evt-failed", failure.Message);
        Assert.Contains("Failed", failure.Message);
    }

    [TestMethod]
    public void AStoredSasListingByTheDeliveryPrincipalOfAnotherTypeFailsWithItsType()
    {
        var saved = new[] { DeliverySasListing("evt-user", principalType: "User") };

        var failure = Assert.ThrowsExactly<AssertFailedException>(
            () => ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved));

        Assert.Contains("evt-user", failure.Message);
        Assert.Contains("User", failure.Message);
    }

    [TestMethod]
    public void TheMatchIgnoresCaseInTheOperationAndAccount()
    {
        var saved = new[]
        {
            DeliverySasListing("evt-cased", operation: ChangeNoiseRule.ListAccountSasOperation.ToUpperInvariant(), account: "STQUEUE"),
        };

        var failure = Assert.ThrowsExactly<AssertFailedException>(
            () => ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved));

        Assert.Contains("evt-cased", failure.Message);
    }

    [TestMethod]
    public void StoredListingsWithNothingDiscardedSayTheRuleNeverFired()
    {
        var total = new ChangeIngestionResult(Received: 2, Recorded: 2, Duplicates: 0, Poisoned: 0, Discarded: 0);
        var saved = new[] { TagWrite(), DeliverySasListing("evt-noise") };

        var failure = Assert.ThrowsExactly<AssertFailedException>(
            () => ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, total, saved));

        Assert.Contains("nothing was discarded", failure.Message);
    }

    [TestMethod]
    public void ASasListingByAnotherPrincipalPasses()
    {
        var saved = new[] { DeliverySasListing("evt-other", principal: Guid.Parse("22222222-2222-2222-2222-222222222222")) };

        ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved);
    }

    [TestMethod]
    public void ASasListingOnAnotherAccountPasses()
    {
        var saved = new[] { DeliverySasListing("evt-elsewhere", account: "stother") };

        ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved);
    }

    [TestMethod]
    public void AnotherOperationByTheDeliveryPrincipalOnTheQueueAccountPasses()
    {
        var saved = new[] { DeliverySasListing("evt-keys", operation: "Microsoft.Storage/storageAccounts/listKeys/action") };

        ChangeFeedLiveChecks.NoDeliverySasListingWasStored(DeliveryPrincipal, QueueUri, SomeDiscarded, saved);
    }

    private static ResourceChangeRecord TagWrite() => ResourceChangeRecord.Create(
        "/subscriptions/s/resourceGroups/rg", "evt-tag", "Microsoft.Resources.ResourceWriteSuccess",
        "Microsoft.Resources/tags/write", "/subscriptions/s/resourceGroups/rg", "Succeeded",
        Now, Now, Guid.Parse("33333333-3333-3333-3333-333333333333"), "User");

    private static ResourceChangeRecord DeliverySasListing(
        string eventId,
        Guid? principal = null,
        string principalType = "ServicePrincipal",
        string status = "Succeeded",
        string operation = ChangeNoiseRule.ListAccountSasOperation,
        string account = QueueAccount) =>
        ResourceChangeRecord.Create(
            "/subscriptions/s/resourceGroups/rg", eventId, "Microsoft.Resources.ResourceActionSuccess",
            operation, $"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/{account}",
            status, Now, Now, principal ?? DeliveryPrincipal, principalType);
}
