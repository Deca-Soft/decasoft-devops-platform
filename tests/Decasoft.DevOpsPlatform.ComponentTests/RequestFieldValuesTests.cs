using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Web.UI.Requests;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class RequestFieldValuesTests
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
}
