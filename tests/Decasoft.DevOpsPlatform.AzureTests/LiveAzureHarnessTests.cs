using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>The live tests skip unless enabled, so a harness that cannot build would stay hidden; this runs in CI.</summary>
[TestClass]
public sealed class LiveAzureHarnessTests
{
    private static readonly Dictionary<string, string?> PlaceholderSettings = new()
    {
        ["Azure:TenantId"] = "00000000-0000-0000-0000-000000000001",
        ["Azure:Credential"] = "AzureCli",
        ["Azure:ChangeQueueUri"] = "https://placeholder.queue.core.windows.net/changes",
        ["Azure:ChangePoisonQueueUri"] = "https://placeholder.queue.core.windows.net/changes-poison",
    };

    [TestMethod]
    public async Task TheLiveTestContainerBuildsAndResolvesWhatTheLiveTestsUse()
    {
        await using var services = LiveAzure.BuildServicesFrom(PlaceholderSettings);
        await using var scope = services.CreateAsyncScope();

        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<InventoryScanner>());
        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<IInventoryReader>());
        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<IAzureScopeDirectory>());
        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<ChangeFeedIngestion>());
        Assert.AreSame(
            scope.ServiceProvider.GetRequiredService<InMemoryChangeStore>(),
            scope.ServiceProvider.GetRequiredService<IResourceChangeRecordRepository>());
        Assert.IsNotNull(services.GetRequiredService<IPreviewService>());
        Assert.IsNull(services.GetRequiredService<ChangeNoiseRule>().DeliveryPrincipalId, "Unset by default: nothing is discarded.");
    }

    [TestMethod]
    public async Task TheConfiguredDeliveryPrincipalReachesTheNoiseRule()
    {
        await using var services = LiveAzure.BuildServicesFrom(new Dictionary<string, string?>(PlaceholderSettings)
        {
            ["Azure:ChangeFeedDeliveryPrincipalId"] = "11111111-1111-1111-1111-111111111111",
        });

        var rule = services.GetRequiredService<ChangeNoiseRule>();
        Assert.AreEqual(Guid.Parse("11111111-1111-1111-1111-111111111111"), rule.DeliveryPrincipalId);
        Assert.AreEqual("placeholder", rule.QueueStorageAccount, "The account of Azure:ChangeQueueUri.");
    }

    [TestMethod]
    public async Task ADeliveryPrincipalThatIsNotAGuidFailsTheOptions()
    {
        await using var services = LiveAzure.BuildServicesFrom(new Dictionary<string, string?>(PlaceholderSettings)
        {
            ["Azure:ChangeFeedDeliveryPrincipalId"] = "not-a-guid",
        });

        Assert.ThrowsExactly<InvalidOperationException>(() => services.GetRequiredService<IOptions<AzureAdapterOptions>>().Value);
    }

    [TestMethod]
    public async Task AnEmptyDeliveryPrincipalFailsTheOptions()
    {
        await using var services = LiveAzure.BuildServicesFrom(new Dictionary<string, string?>(PlaceholderSettings)
        {
            ["Azure:ChangeFeedDeliveryPrincipalId"] = "00000000-0000-0000-0000-000000000000",
        });

        Assert.ThrowsExactly<OptionsValidationException>(() => services.GetRequiredService<IOptions<AzureAdapterOptions>>().Value);
    }
}
