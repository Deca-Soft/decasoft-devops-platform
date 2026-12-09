using Decasoft.DevOpsPlatform.Hosts.Web;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class ExecutionIdentityHostValidatorTests
{
    private static readonly Guid SignInTenant = Guid.Parse(WebHostFactory.TenantId);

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
    public void TheDevelopersAzureCliIsRefusedOnAppServiceEvenInDevelopment()
    {
        var result = Validate("Development", PreviewCredentialKind.AzureCli, onAppService: true);

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Execution:Credential AzureCli is refused on App Service (WEBSITE_SITE_NAME is set).", result.FailureMessage);
    }

    [TestMethod]
    public void TheDevelopersAzureCliInAnotherTenantThanSignInIsRefused()
    {
        var result = Validate("Development", PreviewCredentialKind.AzureCli, tenant: Guid.Parse("11111111-1111-1111-1111-111111111111"));

        Assert.IsTrue(result.Failed);
        Assert.Contains("Azure:Execution:TenantId must be AzureAd:TenantId", result.FailureMessage);
    }

    [TestMethod]
    [DataRow(PreviewCredentialKind.None)]
    [DataRow(PreviewCredentialKind.ManagedIdentity)]
    [DataRow(PreviewCredentialKind.CertificateFromUserStore)]
    public void TheOtherKindsAreLeftToTheIdentityRules(PreviewCredentialKind credential) =>
        Assert.IsTrue(Validate("Production", credential, onAppService: true).Succeeded);

    private static ValidateOptionsResult Validate(string environment, PreviewCredentialKind credential, bool onAppService = false, Guid? tenant = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(onAppService ? new Dictionary<string, string?> { ["WEBSITE_SITE_NAME"] = "devopsapp-dev-web" } : [])
            .Build();
        var signIn = Options.Create(new EntraSignInOptions { TenantId = WebHostFactory.TenantId });

        return new ExecutionIdentityHostValidator(new HostingEnvironment { EnvironmentName = environment }, configuration, signIn)
            .Validate(name: null, new ExecutionIdentityOptions { Credential = credential, TenantId = tenant ?? SignInTenant });
    }
}
