using Decasoft.DevOpsPlatform.Infrastructure.Azure;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class AzureAdapterOptionsValidatorTests
{
    private static readonly Uri QueueUri = new("https://stqueue.queue.core.windows.net/resource-changes");

    private static readonly Uri PoisonQueueUri = new("https://stqueue.queue.core.windows.net/resource-changes-poison");

    [TestMethod]
    [DataRow(AzureCredentialKind.None)]
    [DataRow(AzureCredentialKind.AzureCli)]
    public void AnEmptyDeliveryPrincipalFailsTheStart(AzureCredentialKind credential)
    {
        var options = Options(credential, Guid.Empty, QueueUri, PoisonQueueUri);

        var result = new AzureAdapterOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:ChangeFeedDeliveryPrincipalId", result.FailureMessage);
    }

    [TestMethod]
    [DataRow(AzureCredentialKind.None)]
    [DataRow(AzureCredentialKind.AzureCli)]
    public void ADeliveryPrincipalWithoutTheChangeQueueFailsTheStart(AzureCredentialKind credential)
    {
        var options = Options(credential, Guid.Parse("11111111-1111-1111-1111-111111111111"), queueUri: null, poisonQueueUri: null);

        var result = new AzureAdapterOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:ChangeQueueUri", result.FailureMessage);
    }

    [TestMethod]
    [DataRow("https://127.0.0.1:10001/devstoreaccount1/resource-changes")]
    [DataRow("https://localhost/resource-changes")]
    [DataRow("https://stqueue.blob.core.windows.net/resource-changes")]
    public void ADeliveryPrincipalWithAQueueHostThatNamesNoAccountFailsTheStart(string queueUri)
    {
        var options = Options(AzureCredentialKind.AzureCli, Guid.Parse("11111111-1111-1111-1111-111111111111"), new Uri(queueUri), PoisonQueueUri);

        var result = new AzureAdapterOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:ChangeQueueUri", result.FailureMessage);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("11111111-1111-1111-1111-111111111111")]
    public void AnUnsetOrRealDeliveryPrincipalIsAccepted(string? principalId)
    {
        var options = Options(AzureCredentialKind.AzureCli, principalId is null ? null : Guid.Parse(principalId), QueueUri, PoisonQueueUri);

        var result = new AzureAdapterOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod]
    [DataRow("https://stqueue.queue.core.windows.net/resource-changes", "stqueue")]
    [DataRow("https://StQueue.QUEUE.core.chinacloudapi.cn/resource-changes", "stqueue")]
    [DataRow("https://127.0.0.1:10001/devstoreaccount1/resource-changes", null)]
    [DataRow("https://stqueue.blob.core.windows.net/resource-changes", null)]
    [DataRow("https://queue.core.windows.net/resource-changes", null)]
    public void TheQueueAccountIsTheFirstLabelOfAQueueHost(string queueUri, string? account)
    {
        Assert.AreEqual(account, AzureAdapterOptions.StorageAccountOf(new Uri(queueUri)));
    }

    private static AzureAdapterOptions Options(AzureCredentialKind credential, Guid? principalId, Uri? queueUri, Uri? poisonQueueUri) => new()
    {
        Credential = credential,
        TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
        ChangeQueueUri = queueUri,
        ChangePoisonQueueUri = poisonQueueUri,
        ChangeFeedDeliveryPrincipalId = principalId,
    };
}
