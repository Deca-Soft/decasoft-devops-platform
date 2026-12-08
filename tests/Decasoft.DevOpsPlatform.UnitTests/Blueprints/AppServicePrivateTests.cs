using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class AppServicePrivateTests
{
    public const string WebIdentityResourceId =
        "/subscriptions/0b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c/resourceGroups/rg-devopsapp/providers/Microsoft.ManagedIdentity/userAssignedIdentities/id-devopsapp-web";

    public const string PreviewIdentityResourceId =
        "/subscriptions/0b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c/resourceGroups/rg-devopsapp/providers/Microsoft.ManagedIdentity/userAssignedIdentities/id-devopsapp-preview";

    public static Dictionary<string, string?> ValidValues(string appName = "devopsapp-web", string sku = "F1", string allowedAddresses = "20.42.1.7,52.160.9.1") => new()
    {
        ["appName"] = appName,
        ["planName"] = "asp-devopsapp",
        ["sku"] = sku,
        ["allowedAddresses"] = allowedAddresses,
        ["webIdentityResourceId"] = WebIdentityResourceId,
        ["webIdentityClientId"] = "5c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e4f",
        ["previewIdentityResourceId"] = PreviewIdentityResourceId,
        ["previewIdentityClientId"] = "6d2e3f4a-5b6c-4d7e-9f8a-0b1c2d3e4f5a",
        ["signInClientId"] = "66666666-7777-8888-9999-aaaaaaaaaaaa",
        ["entraServicePrincipalId"] = "7e3f4a5b-6c7d-4e8f-8a9b-1c2d3e4f5a6b",
        ["sqlServerName"] = "devopsapp-sql",
        ["sqlDatabaseName"] = "DevopsAppDb",
    };

    [TestMethod]
    public void ValidValuesHaveNoErrors()
    {
        using var template = Template();

        Assert.IsEmpty(template.Validate(ValidValues()));
        Assert.IsEmpty(template.Validate(ValidValues(allowedAddresses: string.Empty)));
    }

    [TestMethod]
    public void ThePlanIsOneF1LinuxInstanceAndTheSiteRunsDotNet10OnIt()
    {
        using var template = Template();

        var plan = template.Single("Microsoft.Web/serverfarms");
        var site = template.Single("Microsoft.Web/sites");

        Assert.AreEqual("linux", plan.GetProperty("kind").GetString());
        Assert.IsTrue(plan.GetProperty("properties").GetProperty("reserved").GetBoolean());
        Assert.AreEqual("[parameters('sku')]", plan.GetProperty("sku").GetProperty("name").GetString());
        Assert.AreEqual(1, plan.GetProperty("sku").GetProperty("capacity").GetInt32());
        CollectionAssert.AreEqual(new List<string> { "F1" }, ((ChoiceField)Field("sku")).AllowedValues.ToList());
        Assert.AreEqual("app,linux", site.GetProperty("kind").GetString());
        Assert.AreEqual("DOTNETCORE|10.0", site.GetProperty("properties").GetProperty("siteConfig").GetProperty("linuxFxVersion").GetString());
        Assert.AreEqual("[resourceGroup().location]", plan.GetProperty("location").GetString());
        Assert.AreEqual("[resourceGroup().location]", site.GetProperty("location").GetString());
    }

    [TestMethod]
    public void TheTemplateFixesHttpsOnlyTls12NoFtpWebSocketsAndNoAlwaysOn()
    {
        using var template = Template();

        var properties = template.Single("Microsoft.Web/sites").GetProperty("properties");
        var config = properties.GetProperty("siteConfig");

        Assert.IsTrue(properties.GetProperty("httpsOnly").GetBoolean());
        Assert.AreEqual("1.2", config.GetProperty("minTlsVersion").GetString());
        Assert.AreEqual("1.2", config.GetProperty("scmMinTlsVersion").GetString());
        Assert.AreEqual("Disabled", config.GetProperty("ftpsState").GetString());
        Assert.IsTrue(config.GetProperty("webSocketsEnabled").GetBoolean());
        Assert.IsFalse(config.GetProperty("alwaysOn").GetBoolean());
    }

    // With both off, a deploy signs in with Entra ID: no FTP or Kudu user name and password exists.
    [TestMethod]
    public void BasicPublishingCredentialsAreOffForFtpAndScm()
    {
        using var template = Template();

        var policies = template.Resources.Where(resource => resource.GetProperty("type").GetString() == "Microsoft.Web/sites/basicPublishingCredentialsPolicies").ToList();

        Assert.HasCount(2, policies);
        CollectionAssert.AreEquivalent(
            new List<string> { "[format('{0}/{1}', parameters('appName'), 'ftp')]", "[format('{0}/{1}', parameters('appName'), 'scm')]" },
            policies.Select(policy => policy.GetProperty("name").GetString()).ToList());
        Assert.IsTrue(policies.All(policy => !policy.GetProperty("properties").GetProperty("allow").GetBoolean()));
    }

    [TestMethod]
    public void TheSiteAndScmDenyByDefaultAndAllowOnlyEachListedAddress()
    {
        using var template = Template();

        var config = template.Single("Microsoft.Web/sites").GetProperty("properties").GetProperty("siteConfig");
        var loop = Assert.ContainsSingle(template.Root.GetProperty("variables").GetProperty("copy").EnumerateArray());
        var rule = loop.GetProperty("input");

        Assert.AreEqual("Deny", config.GetProperty("ipSecurityRestrictionsDefaultAction").GetString());
        Assert.AreEqual("Deny", config.GetProperty("scmIpSecurityRestrictionsDefaultAction").GetString());
        Assert.IsFalse(config.GetProperty("scmIpSecurityRestrictionsUseMain").GetBoolean());
        Assert.AreEqual("[variables('allowRules')]", config.GetProperty("ipSecurityRestrictions").GetString());
        Assert.AreEqual("[variables('allowRules')]", config.GetProperty("scmIpSecurityRestrictions").GetString());
        Assert.AreEqual("allowRules", loop.GetProperty("name").GetString());
        Assert.AreEqual("[length(parameters('allowedAddresses'))]", loop.GetProperty("count").GetString());
        Assert.AreEqual("Allow", rule.GetProperty("action").GetString());
        Assert.AreEqual("Default", rule.GetProperty("tag").GetString());
        Assert.AreEqual("[format('{0}/32', parameters('allowedAddresses')[copyIndex('allowRules')])]", rule.GetProperty("ipAddress").GetString());
    }

    // The rules hold only listed addresses, as /32, so no rule can be 0.0.0.0/0, Any or a service tag.
    [TestMethod]
    [DataRow("0.0.0.0", BlueprintErrorCodes.AddressNotPublic)]
    [DataRow("Any", BlueprintErrorCodes.ParameterCharacters)]
    [DataRow("AzureCloud", BlueprintErrorCodes.ParameterCharacters)]
    [DataRow("0.0.0.0/0", BlueprintErrorCodes.ParameterCharacters)]
    [DataRow("20.42.1.0/24", BlueprintErrorCodes.ParameterCharacters)]
    [DataRow("10.0.0.4", BlueprintErrorCodes.AddressNotPublic)]
    public void AnAllowedAddressOutsideTheFieldsRuleIsRefused(string allowedAddresses, string code)
    {
        using var template = Template();

        var error = Assert.ContainsSingle(template.Validate(ValidValues(allowedAddresses: allowedAddresses)));

        Assert.AreEqual(new BlueprintParameterError("allowedAddresses", code), error);
    }

    // Empty, the parameter is an empty array: the loop makes no rule, and public access is off as well.
    [TestMethod]
    public void WithNoAllowedAddressPublicNetworkAccessIsOff()
    {
        using var template = Template();

        var properties = template.Single("Microsoft.Web/sites").GetProperty("properties");

        Assert.AreEqual("[if(empty(parameters('allowedAddresses')), 'Disabled', 'Enabled')]", properties.GetProperty("publicNetworkAccess").GetString());
    }

    [TestMethod]
    [DataRow("DevopsApp-web", BlueprintErrorCodes.ParameterCharacters, DisplayName = "an upper-case letter")]
    [DataRow("-devopsapp", BlueprintErrorCodes.ParameterPattern, DisplayName = "a leading hyphen")]
    [DataRow("devopsapp-", BlueprintErrorCodes.ParameterPattern, DisplayName = "a trailing hyphen")]
    [DataRow("d", BlueprintErrorCodes.ParameterLength, DisplayName = "one character")]
    public void AnAppNameThatIsNotAValidHostNameIsRefused(string appName, string code)
    {
        using var template = Template();

        var error = Assert.ContainsSingle(template.Validate(ValidValues(appName: appName)));

        Assert.AreEqual(new BlueprintParameterError("appName", code), error);
    }

    [TestMethod]
    [DataRow("B1")]
    [DataRow("S1")]
    [DataRow("f1")]
    public void ASkuOtherThanF1IsRefused(string sku)
    {
        using var template = Template();

        var error = Assert.ContainsSingle(template.Validate(ValidValues(sku: sku)));

        Assert.AreEqual(new BlueprintParameterError("sku", BlueprintErrorCodes.ParameterNotAllowed), error);
    }

    [TestMethod]
    [DataRow("webIdentityClientId", "not-a-guid-not-a-guid-not-a-guid-xx", BlueprintErrorCodes.ParameterCharacters)]
    [DataRow("signInClientId", "66666666777788889999aaaaaaaaaaaaabcd", BlueprintErrorCodes.ParameterPattern)]
    [DataRow("webIdentityResourceId", "/subscriptions/0b1f6c2e-5a7d-4e8f-9c3b-2d4a6e8f0a1c/resourceGroups/rg-devopsapp/providers/Microsoft.Storage/storageAccounts/stdevopsappweb001", BlueprintErrorCodes.ParameterPattern)]
    public void AnIdentityValueOfTheWrongShapeIsRefused(string field, string value, string code)
    {
        using var template = Template();
        var values = ValidValues();
        values[field] = value;

        var error = Assert.ContainsSingle(template.Validate(values));

        Assert.AreEqual(new BlueprintParameterError(field, code), error);
    }

    // az prints resource IDs with "resourcegroups" in lower case; ARM reads them ignoring case.
    [TestMethod]
    public void AnIdentityResourceIdIsReadIgnoringCase()
    {
        using var template = Template();
        var values = ValidValues();
        values["webIdentityResourceId"] = WebIdentityResourceId.Replace("resourceGroups", "resourcegroups", StringComparison.Ordinal);

        Assert.IsEmpty(template.Validate(values));
    }

    [TestMethod]
    public void TheSiteUsesBothNamedIdentitiesAndTheTemplateCreatesNoIdentityOrRole()
    {
        using var template = Template();

        var identity = template.Single("Microsoft.Web/sites").GetProperty("identity");

        Assert.AreEqual("UserAssigned", identity.GetProperty("type").GetString());
        CollectionAssert.AreEquivalent(
            new List<string> { "[format('{0}', parameters('webIdentityResourceId'))]", "[format('{0}', parameters('previewIdentityResourceId'))]" },
            identity.GetProperty("userAssignedIdentities").EnumerateObject().Select(entry => entry.Name).ToList());
        CollectionAssert.AreEquivalent(
            new List<string> { "Microsoft.Web/serverfarms", "Microsoft.Web/sites", "Microsoft.Web/sites/basicPublishingCredentialsPolicies", "Microsoft.Web/sites/basicPublishingCredentialsPolicies" },
            template.ResourceTypes.ToList());
        CompiledTemplate.AssertNoIdentityOrRoleResource(template.ResourceTypes);
        Assert.IsTrue(Field("webIdentityResourceId").IsSecuritySensitive);
        Assert.IsTrue(Field("previewIdentityResourceId").IsSecuritySensitive);
        Assert.IsTrue(Field("allowedAddresses").IsSecuritySensitive);
    }

    [TestMethod]
    public void TheTagsOfThePlanAndTheSiteComeFromPlatformData()
    {
        using var template = Template();

        CompiledTemplate.AssertTagsComeFromPlatformData(template.Tags(template.Single("Microsoft.Web/serverfarms")));
        CompiledTemplate.AssertTagsComeFromPlatformData(template.Tags(template.Single("Microsoft.Web/sites")));
    }

    // The Web host refuses to start without these (docs/22); none is a secret, and nothing reads Key Vault.
    [TestMethod]
    public void TheAppSettingsAreTheOnesTheWebHostNeedsToStartAndHoldNoSecret()
    {
        using var template = Template();

        var settings = template.Single("Microsoft.Web/sites").GetProperty("properties").GetProperty("siteConfig").GetProperty("appSettings")
            .EnumerateArray().ToDictionary(setting => setting.GetProperty("name").GetString()!, setting => setting.GetProperty("value").GetString()!, StringComparer.Ordinal);

        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AzureAd__Instance"] = "[environment().authentication.loginEndpoint]",
            ["AzureAd__TenantId"] = "[subscription().tenantId]",
            ["AzureAd__ClientId"] = "[parameters('signInClientId')]",
            ["AzureAd__ClientCredentials__0__SourceType"] = "SignedAssertionFromManagedIdentity",
            ["AzureAd__ClientCredentials__0__ManagedIdentityClientId"] = "[parameters('webIdentityClientId')]",
            ["EntraCheck__ServicePrincipalId"] = "[parameters('entraServicePrincipalId')]",
            ["Azure__Credential"] = "ManagedIdentity",
            ["Azure__TenantId"] = "[subscription().tenantId]",
            ["Azure__ClientId"] = "[parameters('webIdentityClientId')]",
            ["Azure__Preview__Credential"] = "ManagedIdentity",
            ["Azure__Preview__ClientId"] = "[parameters('previewIdentityClientId')]",
            ["ConnectionStrings__platformdb"] = "[format('Server=tcp:{0}{1},1433;Database={2};Authentication=Active Directory Managed Identity;User Id={3};Encrypt=True;TrustServerCertificate=False;Connection Timeout=30', parameters('sqlServerName'), environment().suffixes.sqlServerHostname, parameters('sqlDatabaseName'), parameters('webIdentityClientId'))]",
            ["CircuitHub__AllowedOrigins__0"] = "[format('https://{0}.azurewebsites.net', parameters('appName'))]",
            ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true",
        };
        CollectionAssert.AreEquivalent(expected.ToList(), settings.ToList());
        Assert.IsFalse(settings.Values.Any(value => value.Contains("@Microsoft.KeyVault", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(settings.Values.Any(value => value.Contains("Password", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ANewVersionKeepsThePlanNameAndTheStackDetachesWhatItNoLongerHas()
    {
        var blueprint = Blueprint();

        CollectionAssert.AreEqual(new List<string> { "planName" }, blueprint.KeptFields.ToList());
        Assert.IsEmpty(blueprint.DeletedWhenRemoved);
        Assert.AreSame(StackSettings.Default, blueprint.StackSettings);
    }

    private static Blueprint Blueprint() =>
        BlueprintRegistry.Find("appservice-private", 1) ?? throw new AssertFailedException("appservice-private v1 is not registered.");

    private static CompiledTemplate Template() => new(Blueprint());

    private static BlueprintField Field(string name) => Assert.ContainsSingle(Blueprint().Fields.Where(field => field.Name == name));
}
