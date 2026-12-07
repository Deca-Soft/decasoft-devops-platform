using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

// The preview identity's settings as Program.cs validates them at start.
[TestClass]
public sealed class PreviewIdentityStartupTests
{
    [TestMethod]
    [DataRow(WebHostFactory.TestingEnvironment)]
    [DataRow("Production")]
    public void OutsideDevelopmentTheHostRefusesToStartWithoutThePreviewIdentity(string environment)
    {
        using var factory = new WebHostFactory(environment, settings: new Dictionary<string, string> { ["Azure:Preview:Credential"] = "None" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:Preview:Credential is required outside Development", exception.Message);
    }

    [TestMethod]
    public void InDevelopmentTheHostStartsWithoutThePreviewIdentity()
    {
        using var factory = new WebHostFactory("Development", settings: new Dictionary<string, string> { ["Azure:Preview:Credential"] = "None" });

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    public void APreviewIdentityInAnotherTenantThanSignInStopsTheHost()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Azure:Preview:Credential"] = "CertificateFromUserStore",
            ["Azure:Preview:TenantId"] = "11111111-1111-1111-1111-111111111111",
            ["Azure:Preview:ClientId"] = "00000000-0000-0000-0000-0000000000c2",
            ["Azure:Preview:CertificateThumbprint"] = "0000000000000000000000000000000000000000",
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:Preview:TenantId must be AzureAd:TenantId", exception.Message);
    }

    [TestMethod]
    public void APreviewManagedIdentityStartsTheHostWithoutATenant()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Azure:Preview:Credential"] = "ManagedIdentity",
            ["Azure:Preview:ClientId"] = "00000000-0000-0000-0000-0000000000c3",
        });

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }
}
