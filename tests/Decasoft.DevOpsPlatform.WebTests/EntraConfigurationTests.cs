using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class EntraConfigurationTests
{
    [TestMethod]
    public void TheHostRefusesToStartWithoutEntraConfiguration()
    {
        using var factory = new WebHostFactory(editAzureAd: settings => settings.Clear());

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd", exception.Message);
    }

    [TestMethod]
    [DataRow("AzureAd:TenantId", "common")]
    [DataRow("AzureAd:TenantId", "organizations")]
    [DataRow("AzureAd:TenantId", "consumers")]
    [DataRow("AzureAd:TenantId", "not-a-guid")]
    [DataRow("AzureAd:TenantId", "00000000-0000-0000-0000-000000000000")]
    [DataRow("AzureAd:ClientId", "not-a-guid")]
    [DataRow("AzureAd:Instance", "http://login.microsoftonline.com/")]
    [DataRow("AzureAd:Instance", "login.microsoftonline.com")]
    public void TheHostRefusesToStartWithAnInvalidEntraSetting(string key, string value)
    {
        using var factory = new WebHostFactory(editAzureAd: settings => settings[key] = value);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    [TestMethod]
    [DataRow("AzureAd:TenantId")]
    [DataRow("AzureAd:ClientId")]
    [DataRow("AzureAd:Instance")]
    public void TheHostRefusesToStartWithoutAnEntraSetting(string key)
    {
        using var factory = new WebHostFactory(editAzureAd: settings => settings.Remove(key));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(key, exception.Message);
    }

    [TestMethod]
    public void TheHostRefusesToStartWithoutAClientCredential()
    {
        using var factory = new WebHostFactory(editAzureAd: settings =>
        {
            foreach (var key in settings.Keys.Where(key => key.StartsWith("AzureAd:ClientCredentials:", StringComparison.Ordinal)).ToArray())
            {
                settings.Remove(key);
            }
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:ClientCredentials", exception.Message);
    }
}
