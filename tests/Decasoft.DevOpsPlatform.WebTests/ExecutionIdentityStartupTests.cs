using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

// The execution identity's settings as the host validates them at start (DOP-170, docs/24 §13): unset is allowed anywhere, and Run
// is then refused; set, it is never the inventory's or the preview's identity, except AzureCli in Development, where runs, previews'
// reads and the inventory may all be the developer.
[TestClass]
public sealed class ExecutionIdentityStartupTests
{
    [TestMethod]
    [DataRow(WebHostFactory.TestingEnvironment)]
    [DataRow("Development")]
    public void TheHostStartsWithoutAnExecutionIdentity(string environment)
    {
        using var factory = new WebHostFactory(environment, settings: new Dictionary<string, string> { ["Azure:Execution:Credential"] = "None" });

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    public void AnExecutionIdentityThatIsThePreviewsStopsTheHostNamingBothSettings()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Azure:Preview:Credential"] = "ManagedIdentity",
            ["Azure:Preview:ClientId"] = "00000000-0000-0000-0000-0000000000c3",
            ["Azure:Execution:Credential"] = "ManagedIdentity",
            ["Azure:Execution:ClientId"] = "00000000-0000-0000-0000-0000000000c3",
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:Execution:ClientId names the identity of Azure:Preview", exception.Message);
    }

    [TestMethod]
    public void TheHostStartsInDevelopmentWithRunsSigningInAsTheDevelopersAzureCli()
    {
        using var factory = new WebHostFactory("Development", settings: new Dictionary<string, string>
        {
            ["Azure:Execution:Credential"] = "AzureCli",
            ["Azure:Execution:TenantId"] = WebHostFactory.TenantId,
        });

        using var client = factory.CreateHttpsClient();

        Assert.IsInstanceOfType<AzureCliCredential>(factory.Services.GetRequiredKeyedService<TokenCredential>("execution"));
        Assert.IsNotInstanceOfType<AzureCliCredential>(factory.Services.GetRequiredKeyedService<TokenCredential>("preview"));
    }

    [TestMethod]
    public void TheDevelopersAzureCliWithoutItsTenantStopsTheHost()
    {
        using var factory = new WebHostFactory("Development", settings: new Dictionary<string, string> { ["Azure:Execution:Credential"] = "AzureCli" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:Execution:TenantId is required for AzureCli.", exception.Message);
    }

    [TestMethod]
    public void TheDevelopersAzureCliStopsTheHostOutsideDevelopment()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { ["Azure:Execution:Credential"] = "AzureCli" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:Execution:Credential AzureCli is only for Development", exception.Message);
    }

    [TestMethod]
    public void AnExecutionIdentityWithoutItsClientIdStopsTheHost()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { ["Azure:Execution:Credential"] = "ManagedIdentity" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:Execution:ClientId is required.", exception.Message);
    }
}
