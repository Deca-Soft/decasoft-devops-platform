using System.Net;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class EntraConfigurationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task WithOnlyTheCommittedDevelopmentSettingsSignInGoesToMicrosoft()
    {
        await using var factory = new WebHostFactory("Development", editAzureAd: settings => settings.Clear());
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            response.Headers.Location!.AbsoluteUri);
    }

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
    [DataRow("Production", "https://localhost:7190/")]
    [DataRow("Staging", "https://localhost:7190/")]
    [DataRow("Testing", "https://127.0.0.1:7190/")]
    [DataRow("Development", "https://localhost:7190/")]
    [DataRow("Development", "https://sign-in.example.invalid/")]
    [DataRow("Production", "https://login.microsoftonline.com.example.invalid/")]
    [DataRow("Production", "https://login.microsoftonline.com:8443/")]
    [DataRow("Production", "https://login.microsoftonline.com/other/")]
    public void TheHostRefusesASignInInstanceOtherThanMicrosoft(string environment, string instance)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => settings["AzureAd:Instance"] = instance);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Instance", exception.Message);
    }

    [TestMethod]
    [DataRow("Production", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Staging", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Testing", "https://127.0.0.1:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Production", "https://login.microsoftonline.com.example.invalid/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Production", "https://login.microsoftonline.com:8443/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Production", "http://login.microsoftonline.com/" + WebHostFactory.TenantId + "/v2.0")]
    public void OutsideDevelopmentTheHostRefusesAnAuthorityOtherThanMicrosoft(string environment, string authority)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => UseAuthorityAlone(settings, authority));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("https://sign-in.example.invalid/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("https://localhost.example.invalid/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("https://10.0.0.5:7190/" + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("http://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    public void InDevelopmentTheHostRefusesAnAuthorityThatIsNeitherMicrosoftNorLocal(string authority)
    {
        using var factory = new WebHostFactory("Development", editAzureAd: settings => UseAuthorityAlone(settings, authority));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("Development", WebHostFactory.LoginHost + "organizations/v2.0")]
    [DataRow("Development", WebHostFactory.LoginHost + "common/v2.0")]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId)]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0?p=other")]
    [DataRow("Production", WebHostFactory.LoginHost + "00000000-0000-0000-0000-000000000000/v2.0")]
    public void TheHostRefusesAnAuthorityThatIsNotOneTenantsV2Endpoint(string environment, string authority)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => UseAuthorityAlone(settings, authority));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("Production", WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0")]
    [DataRow("Development", "https://localhost:7190/" + WebHostFactory.TenantId + "/v2.0")]
    public void TheHostRefusesAnAuthorityNextToAnInstanceAndTenant(string environment, string authority)
    {
        using var factory = new WebHostFactory(environment, editAzureAd: settings => settings["AzureAd:Authority"] = authority);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("AzureAd:Authority", exception.Message);
    }

    [TestMethod]
    [DataRow("https://localhost:7190/")]
    [DataRow("https://127.0.0.1:7190/")]
    public void InDevelopmentTheHostStartsWithALocalAuthority(string root)
    {
        using var factory = new WebHostFactory("Development", editAzureAd: settings =>
            UseAuthorityAlone(settings, root + WebHostFactory.TenantId + "/v2.0"));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    public void OutsideDevelopmentTheHostStartsWithTheMicrosoftAuthorityAlone()
    {
        using var factory = new WebHostFactory("Production", editAzureAd: settings =>
            UseAuthorityAlone(settings, WebHostFactory.LoginHost + WebHostFactory.TenantId + "/v2.0"));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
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

    // Empty, not removed: in Development appsettings.Development.json would fill them back in.
    private static void UseAuthorityAlone(IDictionary<string, string> settings, string authority)
    {
        settings["AzureAd:Instance"] = string.Empty;
        settings["AzureAd:TenantId"] = string.Empty;
        settings["AzureAd:Authority"] = authority;
    }
}
