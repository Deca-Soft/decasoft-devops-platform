using Decasoft.DevOpsPlatform.Hosts.Web;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class ExecutionIdentityHostValidatorTests
{
    [TestMethod]
    public void TheDevelopersAzureCliIsAcceptedInDevelopment() =>
        Assert.IsTrue(Validate("Development", PreviewCredentialKind.AzureCli).Succeeded);

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Staging")]
    [DataRow(WebHostFactory.TestingEnvironment)]
    public void TheDevelopersAzureCliIsRefusedOutsideDevelopment(string environment)
    {
        var result = Validate(environment, PreviewCredentialKind.AzureCli);

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Execution:Credential AzureCli is only for Development", result.FailureMessage);
    }

    [TestMethod]
    [DataRow(PreviewCredentialKind.None)]
    [DataRow(PreviewCredentialKind.ManagedIdentity)]
    [DataRow(PreviewCredentialKind.CertificateFromUserStore)]
    public void TheOtherKindsAreLeftToTheIdentityRules(PreviewCredentialKind credential) =>
        Assert.IsTrue(Validate("Production", credential).Succeeded);

    private static ValidateOptionsResult Validate(string environment, PreviewCredentialKind credential) =>
        new ExecutionIdentityHostValidator(new HostingEnvironment { EnvironmentName = environment })
            .Validate(name: null, new ExecutionIdentityOptions { Credential = credential });
}
