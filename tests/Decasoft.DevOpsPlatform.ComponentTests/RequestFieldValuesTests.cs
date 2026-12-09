using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Web.UI.Requests;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class RequestFieldValuesTests : ComponentTest
{
    private static readonly BlueprintDto Blueprint = new(
        "appservice-private",
        1,
        "Private App Service web app (F1 Linux)",
        [],
        [
            new BlueprintFieldDto("appName", IsInstance: true, Choices: null, MinLength: 2, MaxLength: 60, BlueprintRegistry.LowerCaseLettersDigitsAndHyphens,
                BlueprintRegistry.NoEdgeHyphenPattern, BlueprintRegistry.NoEdgeHyphenHint),
            new BlueprintFieldDto("allowedAddresses", IsInstance: false, Choices: null, MinLength: 0, MaxLength: 31, AddressListField.AllowedCharacters, MaxAddresses: 2),
        ]);

    private static readonly BlueprintDto Sql = new(
        "sql-database-private",
        1,
        "Private Azure SQL database (free offer, Entra ID only)",
        [],
        [
            new BlueprintFieldDto("serverName", IsInstance: true, Choices: null, MinLength: 1, MaxLength: 63, BlueprintRegistry.LowerCaseLettersDigitsAndHyphens,
                BlueprintRegistry.NoEdgeHyphenPattern, BlueprintRegistry.NoEdgeHyphenHint),
            new BlueprintFieldDto("databaseName", IsInstance: false, Choices: null, MinLength: 1, MaxLength: 128, BlueprintRegistry.LettersDigitsHyphensAndUnderscores),
        ]);

    [TestMethod]
    public void AnAddressListStartsEmptyAndEmptyIsValid()
    {
        var values = new RequestFieldValues(Blueprint, instanceName: "devopsapp-web");

        Assert.AreEqual(string.Empty, values["allowedAddresses"]);
        Assert.IsTrue(values.Validate());
    }

    [TestMethod]
    [DataRow("20.42.1.7, 52.160.9.1", "Use single IPv4 addresses such as 20.42.1.7, separated by commas, with no spaces or ranges.")]
    [DataRow("0.0.0.0", "Use public addresses only: private, loopback, reserved and 0.0.0.0 addresses are refused.")]
    [DataRow("20.42.1.7,20.42.1.7", "List each address once.")]
    [DataRow("20.42.1.7,20.42.1.8,20.42.1.9", "List at most 2 addresses.")]
    public void AnAddressListTheServerWouldRefuseIsRefusedWithItsReason(string addresses, string message)
    {
        var values = new RequestFieldValues(Blueprint, instanceName: "devopsapp-web");
        values.Set("allowedAddresses", addresses);

        Assert.IsFalse(values.Validate());
        Assert.AreEqual(message, values.Error("allowedAddresses"));
    }

    [TestMethod]
    public void ATextFieldThatBreaksItsRuleShowsTheRuleInWords()
    {
        var values = new RequestFieldValues(Blueprint, instanceName: "devopsapp-");

        Assert.IsFalse(values.Validate());
        Assert.AreEqual(BlueprintRegistry.NoEdgeHyphenHint, values.Error("appName"));
    }

    [TestMethod]
    public void TheHintsNameTheRuleAndTheAddressFormat()
    {
        Assert.AreEqual("2 to 60 characters: lower-case letters, digits and hyphens. Start and end with a letter or digit.", RequestFieldValues.Hint(Blueprint.Fields[0]));
        Assert.AreEqual("Up to 2 public IPv4 addresses separated by commas, with no spaces. Empty allows no address.", RequestFieldValues.Hint(Blueprint.Fields[1]));
    }

    // stack-devopsapp.e1.sql-database-private.<server> leaves 50 of the stack name's 90 characters for the server name.
    [TestMethod]
    public void AnInstanceLongerThanTheStackNameLeavesRoomForIsRefusedWithTheLengthThatFits()
    {
        var values = new RequestFieldValues(Sql, instanceName: new string('a', 55), instanceMaxLength: StackName.MaxInstanceLength("devopsapp", 1, "sql-database-private"));

        Assert.IsFalse(values.Validate());
        Assert.AreEqual(
            "Use at most 50 characters here: the deployment stack's name also holds the project key, the environment and the blueprint.",
            values.Error("serverName"));
    }

    [TestMethod]
    public void TheInstanceHintPromisesNoMoreThanFits()
    {
        var values = new RequestFieldValues(Sql, new Dictionary<string, string?> { ["databaseName"] = "DevopsAppDb" }, new string('a', 50), StackName.MaxInstanceLength("devopsapp", 1, "sql-database-private"));

        Assert.IsTrue(values.Validate());
        Assert.AreEqual("1 to 50 characters: lower-case letters, digits and hyphens. Start and end with a letter or digit.", values.HintFor(Sql.Fields[0]));
        Assert.AreEqual("1 to 128 characters: letters, digits, hyphens and underscores.", values.HintFor(Sql.Fields[1]));
    }

    [TestMethod]
    [DataRow("sqlServerName", "SQL server name")]
    [DataRow("sqlDatabaseName", "SQL database name")]
    [DataRow("signInClientId", "Sign-in client ID")]
    [DataRow("webIdentityResourceId", "Web identity resource ID")]
    [DataRow("webIdentityClientId", "Web identity client ID")]
    [DataRow("previewIdentityClientId", "Preview identity client ID")]
    [DataRow("entraServicePrincipalId", "Entra service principal ID")]
    [DataRow("adminGroupObjectId", "Admin group object ID")]
    [DataRow("sku", "SKU")]
    [DataRow("accountName", "Account name")]
    [DataRow("allowedAddresses", "Allowed addresses")]
    public void LabelsSpellAcronymsAndSignInAsEnglishDoes(string name, string label)
    {
        Assert.AreEqual(label, RequestFieldValues.Label(new BlueprintFieldDto(name, IsInstance: false, Choices: null, MinLength: 1, MaxLength: 1, "a")));
    }
}
