using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class KeyVaultPrivateTests
{
    public static Dictionary<string, string?> ValidValues(string vaultName = "kv-devopsapp-agents", string allowedAddresses = "20.42.1.7,52.160.9.1") => new()
    {
        ["vaultName"] = vaultName,
        ["allowedAddresses"] = allowedAddresses,
    };

    [TestMethod]
    public void ValidValuesHaveNoErrors()
    {
        using var template = Template();

        Assert.IsEmpty(template.Validate(ValidValues()));
        Assert.IsEmpty(template.Validate(ValidValues(allowedAddresses: string.Empty)));
    }

    [TestMethod]
    public void TheVaultIsStandardAndAuthorizesDataWithAzureRbacOnly()
    {
        using var template = Template();

        var vault = template.Single("Microsoft.KeyVault/vaults");
        var properties = vault.GetProperty("properties");

        Assert.AreEqual("standard", properties.GetProperty("sku").GetProperty("name").GetString());
        Assert.AreEqual("A", properties.GetProperty("sku").GetProperty("family").GetString());
        Assert.AreEqual("[subscription().tenantId]", properties.GetProperty("tenantId").GetString());
        Assert.IsTrue(properties.GetProperty("enableRbacAuthorization").GetBoolean());
        Assert.AreEqual(0, properties.GetProperty("accessPolicies").GetArrayLength());
        Assert.AreEqual("[resourceGroup().location]", vault.GetProperty("location").GetString());
    }

    // Sebs, 2026-12-08 on DOP-205: soft delete at the 7-day minimum and purge protection on, fixed in the template.
    [TestMethod]
    public void SoftDeleteAndPurgeProtectionAreOnForSevenDaysAndTheVaultServesNoOtherAzureService()
    {
        using var template = Template();

        var properties = template.Single("Microsoft.KeyVault/vaults").GetProperty("properties");

        Assert.IsTrue(properties.GetProperty("enableSoftDelete").GetBoolean());
        Assert.AreEqual(7, properties.GetProperty("softDeleteRetentionInDays").GetInt32());
        Assert.IsTrue(properties.GetProperty("enablePurgeProtection").GetBoolean());
        Assert.IsFalse(properties.GetProperty("enabledForDeployment").GetBoolean());
        Assert.IsFalse(properties.GetProperty("enabledForTemplateDeployment").GetBoolean());
        Assert.IsFalse(properties.GetProperty("enabledForDiskEncryption").GetBoolean());
        CollectionAssert.AreEquivalent(new List<string> { "vaultName", "allowedAddresses" }, template.Blueprint.Fields.Select(field => field.Name).ToList());
    }

    [TestMethod]
    public void WithNoAllowedAddressPublicNetworkAccessIsOff()
    {
        using var template = Template();

        var properties = template.Single("Microsoft.KeyVault/vaults").GetProperty("properties");

        Assert.AreEqual("[if(empty(parameters('allowedAddresses')), 'Disabled', 'Enabled')]", properties.GetProperty("publicNetworkAccess").GetString());
        Assert.IsEmpty(ParameterAddresses(string.Empty));
    }

    // bypass None: no trusted-services exception, so the identity check and the listed addresses are the only way in.
    [TestMethod]
    public void TheNetworkRulesDenyByDefaultWithNoTrustedServicesBypassAndNoVirtualNetworkRule()
    {
        using var template = Template();

        var acls = template.Single("Microsoft.KeyVault/vaults").GetProperty("properties").GetProperty("networkAcls");

        Assert.AreEqual("Deny", acls.GetProperty("defaultAction").GetString());
        Assert.AreEqual("None", acls.GetProperty("bypass").GetString());
        Assert.AreEqual(0, acls.GetProperty("virtualNetworkRules").GetArrayLength());
    }

    [TestMethod]
    public void TwoAllowedAddressesMakeTwoIpRules()
    {
        using var template = Template();

        var loop = Assert.ContainsSingle(template.Single("Microsoft.KeyVault/vaults").GetProperty("properties").GetProperty("networkAcls").GetProperty("copy").EnumerateArray());

        Assert.AreEqual("ipRules", loop.GetProperty("name").GetString());
        Assert.AreEqual("[length(parameters('allowedAddresses'))]", loop.GetProperty("count").GetString());
        Assert.AreEqual("[parameters('allowedAddresses')[copyIndex('ipRules')]]", loop.GetProperty("input").GetProperty("value").GetString());
        CollectionAssert.AreEqual(new List<string?> { "20.42.1.7", "52.160.9.1" }, ParameterAddresses("20.42.1.7,52.160.9.1"));
    }

    // Key Vault IP rules take public IPv4 only: https://learn.microsoft.com/azure/key-vault/general/network-security#firewall-settings
    [TestMethod]
    [DataRow("10.0.0.4", BlueprintErrorCodes.AddressNotPublic)]
    [DataRow("192.168.1.10", BlueprintErrorCodes.AddressNotPublic)]
    [DataRow("2001:db8::1", BlueprintErrorCodes.ParameterCharacters)]
    public void AnAddressKeyVaultWouldRefuseIsRefusedFirst(string allowedAddresses, string code)
    {
        using var template = Template();

        var error = Assert.ContainsSingle(template.Validate(ValidValues(allowedAddresses: allowedAddresses)));

        Assert.AreEqual(new BlueprintParameterError("allowedAddresses", code), error);
    }

    [TestMethod]
    [DataRow("1kv-devopsapp", BlueprintErrorCodes.ParameterPattern, DisplayName = "starts with a digit")]
    [DataRow("kv--devopsapp", BlueprintErrorCodes.ParameterPattern, DisplayName = "two hyphens together")]
    [DataRow("kv-devopsapp-", BlueprintErrorCodes.ParameterPattern, DisplayName = "ends with a hyphen")]
    [DataRow("-kv-devopsapp", BlueprintErrorCodes.ParameterPattern, DisplayName = "starts with a hyphen")]
    [DataRow("kv", BlueprintErrorCodes.ParameterLength, DisplayName = "2 characters")]
    [DataRow("kv-devopsapp-agents-0001", null, DisplayName = "24 characters")]
    [DataRow("kv-devopsapp-agents-00001", BlueprintErrorCodes.ParameterLength, DisplayName = "25 characters")]
    [DataRow("KV-devopsapp", BlueprintErrorCodes.ParameterCharacters, DisplayName = "an upper-case letter")]
    [DataRow("kv_devopsapp", BlueprintErrorCodes.ParameterCharacters, DisplayName = "an underscore")]
    public void AVaultNameIsHeldToKeyVaultsNamingRule(string vaultName, string? code)
    {
        using var template = Template();

        var errors = template.Validate(ValidValues(vaultName: vaultName));

        if (code is null)
        {
            Assert.IsEmpty(errors);
        }
        else
        {
            Assert.AreEqual(new BlueprintParameterError("vaultName", code), Assert.ContainsSingle(errors));
        }
    }

    [TestMethod]
    public void TheTemplateHoldsNoSecretIdentityOrRole()
    {
        using var template = Template();

        var vault = template.Single("Microsoft.KeyVault/vaults");

        CollectionAssert.AreEqual(new List<string> { "Microsoft.KeyVault/vaults" }, template.ResourceTypes.ToList());
        CompiledTemplate.AssertNoIdentityOrRoleResource(template.ResourceTypes);
        Assert.IsFalse(vault.TryGetProperty("identity", out _));
        Assert.IsFalse(vault.TryGetProperty("resources", out _));
        Assert.IsFalse(template.Root.GetProperty("parameters").EnumerateObject().Any(parameter => parameter.Value.GetProperty("type").GetString() is "securestring" or "secureObject"));
    }

    [TestMethod]
    public void TheVaultsTagsComeFromPlatformData()
    {
        using var template = Template();

        CompiledTemplate.AssertTagsComeFromPlatformData(template.Tags(template.Single("Microsoft.KeyVault/vaults")));
    }

    private static List<string?> ParameterAddresses(string allowedAddresses)
    {
        var prepared = PreparedDeployment.Prepare(
            BlueprintFiles.Gate(),
            DeploymentFixture.Inputs(ValidValues(allowedAddresses: allowedAddresses)) with { BlueprintKey = "keyvault-private" });
        using var file = System.Text.Json.JsonDocument.Parse(prepared.ParametersJson);
        return [.. file.RootElement.GetProperty("allowedAddresses").GetProperty("value").EnumerateArray().Select(address => address.GetString())];
    }

    private static CompiledTemplate Template() =>
        new(BlueprintRegistry.Find("keyvault-private", 1) ?? throw new AssertFailedException("keyvault-private v1 is not registered."));
}
