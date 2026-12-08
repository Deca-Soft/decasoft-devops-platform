using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.UnitTests.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class SqlDatabasePrivateTests
{
    public static Dictionary<string, string?> ValidValues(string serverName = "devopsapp-sql", string allowedAddresses = "20.42.1.7,52.160.9.1") => new()
    {
        ["serverName"] = serverName,
        ["databaseName"] = "DevopsAppDb",
        ["adminGroupObjectId"] = "3f2e1d0c-9b8a-4c7d-8e6f-5a4b3c2d1e0f",
        ["adminGroupName"] = "DevopsApp SQL admins",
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
    public void TheServerAllowsEntraIdOnlyWithTheNamedGroupAsAdministratorAndHoldsNoSqlLogin()
    {
        using var template = Template();

        var server = template.Single("Microsoft.Sql/servers");
        var properties = server.GetProperty("properties");
        var administrators = properties.GetProperty("administrators");

        Assert.IsTrue(administrators.GetProperty("azureADOnlyAuthentication").GetBoolean());
        Assert.AreEqual("ActiveDirectory", administrators.GetProperty("administratorType").GetString());
        Assert.AreEqual("Group", administrators.GetProperty("principalType").GetString());
        Assert.AreEqual("[parameters('adminGroupObjectId')]", administrators.GetProperty("sid").GetString());
        Assert.AreEqual("[parameters('adminGroupName')]", administrators.GetProperty("login").GetString());
        Assert.AreEqual("[subscription().tenantId]", administrators.GetProperty("tenantId").GetString());
        Assert.IsFalse(properties.TryGetProperty("administratorLogin", out _));
        Assert.IsFalse(properties.TryGetProperty("administratorLoginPassword", out _));
        Assert.DoesNotContain("administratorLogin", template.Blueprint.ReadTemplateJson());
        Assert.IsTrue(Field("adminGroupObjectId").IsSecuritySensitive);
        Assert.IsTrue(Field("adminGroupName").IsSecuritySensitive);
    }

    [TestMethod]
    public void TheServersMinimumTlsIs12()
    {
        using var template = Template();

        Assert.AreEqual("1.2", template.Single("Microsoft.Sql/servers").GetProperty("properties").GetProperty("minimalTlsVersion").GetString());
    }

    // Free offer limits: https://learn.microsoft.com/azure/azure-sql/database/free-offer
    [TestMethod]
    public void TheDatabaseIsServerlessGeneralPurposeOnTheFreeOfferAndPausesAtItsLimit()
    {
        using var template = Template();

        var database = template.Single("Microsoft.Sql/servers/databases");
        var sku = database.GetProperty("sku");
        var properties = database.GetProperty("properties");

        Assert.AreEqual("GP_S_Gen5", sku.GetProperty("name").GetString());
        Assert.AreEqual("GeneralPurpose", sku.GetProperty("tier").GetString());
        Assert.AreEqual(2, sku.GetProperty("capacity").GetInt32());
        Assert.IsTrue(properties.GetProperty("useFreeLimit").GetBoolean());
        Assert.AreEqual("AutoPause", properties.GetProperty("freeLimitExhaustionBehavior").GetString());
        Assert.AreEqual(32L * 1024 * 1024 * 1024, properties.GetProperty("maxSizeBytes").GetInt64());
        Assert.IsFalse(template.Blueprint.Fields.Any(field => field.Name.Contains("free", StringComparison.OrdinalIgnoreCase) || field.Name.Contains("sku", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain("BillOverUsage", template.Blueprint.ReadTemplateJson());
    }

    [TestMethod]
    public void WithNoAllowedAddressPublicNetworkAccessIsOffAndNoFirewallRuleIsMade()
    {
        using var template = Template();

        var server = template.Single("Microsoft.Sql/servers");
        var rules = template.Single("Microsoft.Sql/servers/firewallRules");

        Assert.AreEqual("[if(empty(parameters('allowedAddresses')), 'Disabled', 'Enabled')]", server.GetProperty("properties").GetProperty("publicNetworkAccess").GetString());
        Assert.AreEqual("[length(parameters('allowedAddresses'))]", rules.GetProperty("copy").GetProperty("count").GetString());
        Assert.IsEmpty(ParameterAddresses(string.Empty));
    }

    // One rule per address, each a single address: start equals end, and the list holds no 0.0.0.0 ("Allow Azure services").
    [TestMethod]
    public void TwoAllowedAddressesMakeTwoRulesEachStartingAndEndingAtItsAddress()
    {
        using var template = Template();

        var rule = template.Single("Microsoft.Sql/servers/firewallRules").GetProperty("properties");

        Assert.AreEqual("[parameters('allowedAddresses')[copyIndex()]]", rule.GetProperty("startIpAddress").GetString());
        Assert.AreEqual("[parameters('allowedAddresses')[copyIndex()]]", rule.GetProperty("endIpAddress").GetString());
        CollectionAssert.AreEqual(new List<string> { "20.42.1.7", "52.160.9.1" }, ParameterAddresses("20.42.1.7,52.160.9.1"));
    }

    [TestMethod]
    [DataRow("0.0.0.0")]
    [DataRow("20.42.1.7,0.0.0.0")]
    public void NoFirewallRuleCanStartOrEndAtZero(string allowedAddresses)
    {
        using var template = Template();

        var error = Assert.ContainsSingle(template.Validate(ValidValues(allowedAddresses: allowedAddresses)));

        Assert.AreEqual(new BlueprintParameterError("allowedAddresses", BlueprintErrorCodes.AddressNotPublic), error);
    }

    [TestMethod]
    [DataRow("not-a-guid", BlueprintErrorCodes.ParameterCharacters)]
    [DataRow("3f2e1d0c9b8a4c7d8e6f5a4b3c2d1e0f", BlueprintErrorCodes.ParameterLength)]
    [DataRow("3f2e1d0c-9b8a-4c7d-8e6f5a4b3c2d1e0f-", BlueprintErrorCodes.ParameterPattern)]
    public void AnAdministratorObjectIdThatIsNotAGuidIsRefused(string objectId, string code)
    {
        using var template = Template();
        var values = ValidValues();
        values["adminGroupObjectId"] = objectId;

        var error = Assert.ContainsSingle(template.Validate(values));

        Assert.AreEqual(new BlueprintParameterError("adminGroupObjectId", code), error);
    }

    [TestMethod]
    [DataRow("DevopsApp-sql", BlueprintErrorCodes.ParameterCharacters, DisplayName = "an upper-case letter")]
    [DataRow("devopsapp-sql-", BlueprintErrorCodes.ParameterPattern, DisplayName = "a trailing hyphen")]
    [DataRow("devopsapp_sql", BlueprintErrorCodes.ParameterCharacters, DisplayName = "an underscore")]
    public void AServerNameThatIsNotAValidServerNameIsRefused(string serverName, string code)
    {
        using var template = Template();

        var error = Assert.ContainsSingle(template.Validate(ValidValues(serverName: serverName)));

        Assert.AreEqual(new BlueprintParameterError("serverName", code), error);
    }

    // The system-assigned identity lets the server read Entra ID for CREATE USER ... FROM EXTERNAL PROVIDER; it is the
    // server's own, not a resource, and the template creates no role, no user-assigned identity and no database user.
    [TestMethod]
    public void TheServerHasOnlyItsSystemAssignedIdentityAndTheTemplateCreatesNoRoleOrDatabaseUser()
    {
        using var template = Template();

        var identity = template.Single("Microsoft.Sql/servers").GetProperty("identity");

        Assert.AreEqual("SystemAssigned", identity.GetProperty("type").GetString());
        Assert.HasCount(1, identity.EnumerateObject());
        CollectionAssert.AreEquivalent(
            new List<string> { "Microsoft.Sql/servers", "Microsoft.Sql/servers/databases", "Microsoft.Sql/servers/firewallRules" },
            template.ResourceTypes.ToList());
        CompiledTemplate.AssertNoIdentityOrRoleResource(template.ResourceTypes);
        Assert.DoesNotContain("CREATE USER", template.Blueprint.ReadTemplateJson(), StringComparison.OrdinalIgnoreCase);
        Assert.IsTrue(template.Resources.All(resource => resource.GetProperty("type").GetString() == "Microsoft.Sql/servers" || !resource.TryGetProperty("identity", out _)));
    }

    // A firewall rule a new version drops is deleted, not left open (docs/06); the stack deletes nothing else.
    [TestMethod]
    public void TheStackDeletesOnlyTheFirewallRulesANewVersionNoLongerHas()
    {
        var blueprint = Blueprint();

        Assert.AreEqual(ActionOnUnmanage.DeleteResources, blueprint.StackSettings.ActionOnUnmanage);
        Assert.AreEqual(DenySettingsMode.None, blueprint.StackSettings.DenySettingsMode);
        CollectionAssert.AreEqual(new List<string> { "Microsoft.Sql/servers/firewallRules" }, blueprint.DeletedWhenRemoved.ToList());
    }

    [TestMethod]
    public void ANewVersionKeepsTheDatabaseNameSoTheStackCanNeverDeleteTheDatabase()
    {
        CollectionAssert.AreEqual(new List<string> { "databaseName" }, Blueprint().KeptFields.ToList());
    }

    // https://learn.microsoft.com/azure/azure-resource-manager/bicep/loops#deploy-in-batches
    [TestMethod]
    public void FirewallRulesAreDeployedOneAtATime()
    {
        using var template = Template();

        var copy = template.Single("Microsoft.Sql/servers/firewallRules").GetProperty("copy");

        Assert.AreEqual("serial", copy.GetProperty("mode").GetString());
        Assert.AreEqual(1, copy.GetProperty("batchSize").GetInt32());
        Assert.Contains("@batchSize(1)", template.Blueprint.ReadBicep());
    }

    [TestMethod]
    public void TheTagsOfTheServerAndTheDatabaseComeFromPlatformData()
    {
        using var template = Template();

        CompiledTemplate.AssertTagsComeFromPlatformData(template.Tags(template.Single("Microsoft.Sql/servers")));
        CompiledTemplate.AssertTagsComeFromPlatformData(template.Tags(template.Single("Microsoft.Sql/servers/databases")));
    }

    private static List<string?> ParameterAddresses(string allowedAddresses)
    {
        var prepared = PreparedDeployment.Prepare(
            BlueprintFiles.Gate(),
            DeploymentFixture.Inputs(ValidValues(allowedAddresses: allowedAddresses)) with { BlueprintKey = "sql-database-private" });
        using var file = System.Text.Json.JsonDocument.Parse(prepared.ParametersJson);
        return [.. file.RootElement.GetProperty("allowedAddresses").GetProperty("value").EnumerateArray().Select(address => address.GetString())];
    }

    private static Blueprint Blueprint() =>
        BlueprintRegistry.Find("sql-database-private", 1) ?? throw new AssertFailedException("sql-database-private v1 is not registered.");

    private static CompiledTemplate Template() => new(Blueprint());

    private static BlueprintField Field(string name) => Assert.ContainsSingle(Blueprint().Fields.Where(field => field.Name == name));
}
