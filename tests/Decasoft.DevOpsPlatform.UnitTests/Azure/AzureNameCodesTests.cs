using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

// DOP-213: Azure answers a taken storage name as InvalidTemplateDeployment; the preview keeps the inner code instead.
[TestClass]
public sealed class AzureNameCodesTests
{
    [TestMethod]
    public void ATakenStorageNameInTheErrorsDetailsIsFound()
    {
        var body = BinaryData.FromString("""
            {"error":{"code":"InvalidTemplateDeployment","message":"The template deployment failed.","details":[
              {"code":"PreflightValidationCheckFailed","details":[{"code":"StorageAccountAlreadyTaken","message":"The storage account named testing is already taken."}]}]}}
            """);

        Assert.AreEqual(AzureErrorCodes.NameTaken, AzureNameCodes.TakenIn(body));
    }

    [TestMethod]
    public void ATakenKeyVaultNameInTheErrorsDetailsIsFoundAndReadAsATakenName()
    {
        var body = BinaryData.FromString("""
            {"error":{"code":"InvalidTemplateDeployment","details":[{"code":"VaultAlreadyExists","message":"The vault name 'kv-billing' is already in use."}]}}
            """);

        Assert.AreEqual("VaultAlreadyExists", AzureNameCodes.TakenIn(body));
        Assert.IsTrue(AzureErrorCodes.IsNameTaken("VaultAlreadyExists"));
    }

    [TestMethod]
    [DataRow("""{"error":{"code":"InvalidTemplateDeployment","details":[{"code":"SkuNotAvailable"}]}}""")]
    [DataRow("""{"error":{"code":"AuthorizationFailed"}}""")]
    [DataRow("not json")]
    [DataRow("")]
    public void AnyOtherAnswerFindsNoTakenName(string body) => Assert.IsNull(AzureNameCodes.TakenIn(BinaryData.FromString(body)));

    [TestMethod]
    public void NoBodyFindsNoTakenName() => Assert.IsNull(AzureNameCodes.TakenIn(null));
}
