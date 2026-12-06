using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Domain.Changes;

namespace Decasoft.DevOpsPlatform.AzureTests;

[TestClass]
public sealed class ChangeFeedLiveChecksTests
{
    private const string QueueAccount = "stqueue";
    private static readonly Guid DeliveryPrincipal = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void AQueueWithOnlyDiscardedNoiseSaysSoInsteadOfAskingForAChange()
    {
        var total = new ChangeIngestionResult(Received: 3, Recorded: 0, Duplicates: 0, Poisoned: 0, Discarded: 3);

        var failure = Assert.ThrowsExactly<AssertFailedException>(() => ChangeFeedLiveChecks.SomethingWasRecorded(total));

        Assert.Contains("the queue held only discarded noise", failure.Message);
    }

    [TestMethod]
    public void AnEmptyQueueAsksForAChangeInTheTestGroup()
    {
        var total = new ChangeIngestionResult(Received: 0, Recorded: 0, Duplicates: 0, Poisoned: 0, Discarded: 0);

        var failure = Assert.ThrowsExactly<AssertFailedException>(() => ChangeFeedLiveChecks.SomethingWasRecorded(total));

        Assert.Contains("Make a change in the test group first", failure.Message);
        Assert.DoesNotContain("discarded noise", failure.Message);
    }

    [TestMethod]
    public void ARecordedChangePassesEvenWithNoiseDiscarded()
    {
        var total = new ChangeIngestionResult(Received: 4, Recorded: 1, Duplicates: 0, Poisoned: 0, Discarded: 3);

        ChangeFeedLiveChecks.SomethingWasRecorded(total);
    }

    [TestMethod]
    public void AStoredSasListingByTheDeliveryPrincipalOnTheQueueAccountFails()
    {
        var saved = new[] { TagWrite(), DeliverySasListing("evt-noise") };

        var failure = Assert.ThrowsExactly<AssertFailedException>(
            () => ChangeFeedLiveChecks.NoStoredRowIsNoise(new ChangeNoiseRule(DeliveryPrincipal, QueueAccount), saved));

        Assert.Contains("evt-noise", failure.Message);
    }

    [TestMethod]
    public void AStoredSasListingByAnotherPrincipalIsSignalAndPasses()
    {
        var saved = new[] { DeliverySasListing("evt-other", principal: Guid.Parse("22222222-2222-2222-2222-222222222222")) };

        ChangeFeedLiveChecks.NoStoredRowIsNoise(new ChangeNoiseRule(DeliveryPrincipal, QueueAccount), saved);
    }

    [TestMethod]
    public void AStoredSasListingThatFailedIsSignalAndPasses()
    {
        var saved = new[] { DeliverySasListing("evt-failed", status: "Failed") };

        ChangeFeedLiveChecks.NoStoredRowIsNoise(new ChangeNoiseRule(DeliveryPrincipal, QueueAccount), saved);
    }

    [TestMethod]
    public void WithNoDeliveryPrincipalConfiguredNoStoredRowCountsAsNoise()
    {
        var saved = new[] { DeliverySasListing("evt-noise") };

        ChangeFeedLiveChecks.NoStoredRowIsNoise(ChangeNoiseRule.None, saved);
    }

    private static ResourceChangeRecord TagWrite() => ResourceChangeRecord.Create(
        "/subscriptions/s/resourceGroups/rg", "evt-tag", "Microsoft.Resources.ResourceWriteSuccess",
        "Microsoft.Resources/tags/write", "/subscriptions/s/resourceGroups/rg", "Succeeded",
        Now, Now, Guid.Parse("33333333-3333-3333-3333-333333333333"), "User");

    private static ResourceChangeRecord DeliverySasListing(string eventId, Guid? principal = null, string status = "Succeeded") =>
        ResourceChangeRecord.Create(
            "/subscriptions/s/resourceGroups/rg", eventId, "Microsoft.Resources.ResourceActionSuccess",
            ChangeNoiseRule.ListAccountSasOperation, $"/subscriptions/s/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/{QueueAccount}",
            status, Now, Now, principal ?? DeliveryPrincipal, "ServicePrincipal");
}
