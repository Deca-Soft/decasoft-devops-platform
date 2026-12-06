using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// V4 (docs/16): Event Grid system topic on the test group → Storage queue → platform.
/// Needs DEVOPSAPP_TEST_CHANGE_QUEUE_URI and DEVOPSAPP_TEST_CHANGE_POISON_QUEUE_URI, and a recent change
/// in the test group (for example a tag edit) so the queue isn't empty. Optional:
/// DEVOPSAPP_TEST_CHANGE_DELIVERY_PRINCIPAL_ID, Event Grid's delivery identity, to discard its SAS listings.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CICondition(ConditionMode.Exclude)]
public sealed class ChangeFeedLiveTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task DrainsTheQueueAndRecordsEachEventOnce()
    {
        LiveAzure.RequireEnabled();
        var queueUri = LiveAzure.Required("DEVOPSAPP_TEST_CHANGE_QUEUE_URI");
        var deliveryPrincipal = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_CHANGE_DELIVERY_PRINCIPAL_ID");
        await using var services = LiveAzure.BuildServices(new Dictionary<string, string?>
        {
            ["Azure:ChangeQueueUri"] = queueUri,
            ["Azure:ChangePoisonQueueUri"] = LiveAzure.Required("DEVOPSAPP_TEST_CHANGE_POISON_QUEUE_URI"),
            ["Azure:ChangeFeedDeliveryPrincipalId"] = deliveryPrincipal,
        });
        await using var scope = services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<ChangeFeedIngestion>();
        var store = scope.ServiceProvider.GetRequiredService<InMemoryChangeStore>();

        var total = new ChangeIngestionResult(0, 0, 0, 0, 0);
        for (var batch = 0; batch < 20; batch++)
        {
            var result = await ingestion.IngestBatchAsync(ChangeFeedIngestion.MaxBatchSize, TestContext.CancellationToken);
            total = new ChangeIngestionResult(
                total.Received + result.Received, total.Recorded + result.Recorded, total.Duplicates + result.Duplicates,
                total.Poisoned + result.Poisoned, total.Discarded + result.Discarded);
            if (result.Received == 0)
            {
                break;
            }
        }

        TestContext.WriteLine($"Received {total.Received}, recorded {total.Recorded}, duplicates {total.Duplicates}, poisoned {total.Poisoned}");
        TestContext.WriteLine($"Discarded as delivery noise {total.Discarded}");
        foreach (var group in store.Saved.GroupBy(r => r.OperationName).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            TestContext.WriteLine($"  {group.Key}: {group.Count()}");
        }

        Assert.AreEqual(0, total.Poisoned);
        ChangeFeedLiveChecks.SomethingWasRecorded(total);
        if (Guid.TryParse(deliveryPrincipal, out var principal))
        {
            ChangeFeedLiveChecks.NoDeliverySasListingWasStored(principal, new Uri(queueUri), total, store.Saved);
        }
        else
        {
            TestContext.WriteLine("DEVOPSAPP_TEST_CHANGE_DELIVERY_PRINCIPAL_ID unset: the delivery-noise checks were skipped.");
        }

        Assert.AreEqual(store.Saved.Count, store.Saved.Select(r => (r.EventSource, r.EventId)).Distinct().Count());
        Assert.IsTrue(store.Saved.All(r => r.EventSource.EndsWith($"/resourceGroups/{LiveAzure.Scope.ResourceGroupName}", StringComparison.OrdinalIgnoreCase)));
    }
}
