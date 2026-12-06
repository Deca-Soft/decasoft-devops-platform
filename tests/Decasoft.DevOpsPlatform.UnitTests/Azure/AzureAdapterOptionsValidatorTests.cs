using Decasoft.DevOpsPlatform.Infrastructure.Azure;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class AzureAdapterOptionsValidatorTests
{
    [TestMethod]
    [DataRow(AzureCredentialKind.None)]
    [DataRow(AzureCredentialKind.AzureCli)]
    public void AnEmptyDeliveryPrincipalFailsTheStart(AzureCredentialKind credential)
    {
        var options = new AzureAdapterOptions
        {
            Credential = credential,
            TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            ChangeFeedDeliveryPrincipalId = Guid.Empty,
        };

        var result = new AzureAdapterOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:ChangeFeedDeliveryPrincipalId", result.FailureMessage);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("11111111-1111-1111-1111-111111111111")]
    public void AnUnsetOrRealDeliveryPrincipalIsAccepted(string? principalId)
    {
        var options = new AzureAdapterOptions
        {
            Credential = AzureCredentialKind.AzureCli,
            TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            ChangeFeedDeliveryPrincipalId = principalId is null ? null : Guid.Parse(principalId),
        };

        var result = new AzureAdapterOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(result.Succeeded);
    }
}
