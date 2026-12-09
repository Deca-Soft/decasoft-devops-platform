using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.UnitTests.Blueprints;

[TestClass]
public sealed class BlueprintFieldTests
{
    private static readonly AddressListField Addresses = new("allowedAddresses", maxAddresses: 4);

    private static readonly TextField NoEdgeHyphen = new(
        "appName", 2, 60, BlueprintRegistry.LowerCaseLettersDigitsAndHyphens, isSecuritySensitive: false,
        BlueprintRegistry.NoEdgeHyphenPattern, "Start and end with a letter or digit.");

    [TestMethod]
    [DataRow("", DisplayName = "empty: no address is allowed")]
    [DataRow("20.42.1.7")]
    [DataRow("20.42.1.7,52.160.9.255")]
    [DataRow("1.0.0.1,8.8.8.8,223.255.255.254,100.63.255.255")]
    public void AnEmptyListOrSinglePublicAddressesSeparatedByCommasAreValid(string value)
    {
        Assert.IsNull(Addresses.Check(value));
    }

    [TestMethod]
    public void AMissingAddressListIsRefused()
    {
        Assert.AreEqual(BlueprintErrorCodes.ParameterMissing, Addresses.Check(null));
    }

    [TestMethod]
    [DataRow("20.42.1.7, 52.160.9.1", DisplayName = "a space after the comma")]
    [DataRow("20.42.1.7/32", DisplayName = "a CIDR range")]
    [DataRow("20.42.1.7;52.160.9.1", DisplayName = "a semicolon")]
    [DataRow("2001:db8::1", DisplayName = "an IPv6 address")]
    [DataRow("Any", DisplayName = "Any")]
    [DataRow("AzureCloud", DisplayName = "a service tag")]
    [DataRow("20.42.1.7\n", DisplayName = "a trailing new line, never trimmed")]
    public void AnAddressListWithOtherCharactersIsRefused(string value)
    {
        Assert.AreEqual(BlueprintErrorCodes.ParameterCharacters, Addresses.Check(value));
    }

    [TestMethod]
    [DataRow("20.42.1", DisplayName = "three parts")]
    [DataRow("20.42.1.7.9", DisplayName = "five parts")]
    [DataRow("20.42.1.256", DisplayName = "a part over 255")]
    [DataRow("20.042.1.7", DisplayName = "a leading zero")]
    [DataRow("20.42.1.7,", DisplayName = "a trailing comma")]
    [DataRow(",20.42.1.7", DisplayName = "a leading comma")]
    [DataRow("20.42.1.7,,52.160.9.1", DisplayName = "an empty entry")]
    [DataRow("20..1.7", DisplayName = "an empty part")]
    public void AnEntryThatIsNotOneIpv4AddressIsRefused(string value)
    {
        Assert.AreEqual(BlueprintErrorCodes.AddressInvalid, Addresses.Check(value));
    }

    // 0.0.0.0 is SQL's "Allow Azure services"; the others are never a client on the internet, and Key Vault refuses them.
    [TestMethod]
    [DataRow("0.0.0.0")]
    [DataRow("0.1.2.3")]
    [DataRow("10.1.2.3")]
    [DataRow("100.64.0.1")]
    [DataRow("127.0.0.1")]
    [DataRow("169.254.169.254")]
    [DataRow("172.16.0.1")]
    [DataRow("172.31.255.255")]
    [DataRow("192.0.0.8")]
    [DataRow("192.0.2.10")]
    [DataRow("192.168.1.1")]
    [DataRow("198.18.0.1")]
    [DataRow("198.51.100.7")]
    [DataRow("203.0.113.9")]
    [DataRow("224.0.0.1")]
    [DataRow("240.0.0.1")]
    [DataRow("255.255.255.255")]
    [DataRow("20.42.1.7,10.0.0.4")]
    public void AnAddressThatIsNotPublicIsRefused(string value)
    {
        Assert.AreEqual(BlueprintErrorCodes.AddressNotPublic, Addresses.Check(value));
    }

    [TestMethod]
    public void AnAddressListedTwiceIsRefused()
    {
        Assert.AreEqual(BlueprintErrorCodes.AddressRepeated, Addresses.Check("20.42.1.7,52.160.9.1,20.42.1.7"));
    }

    [TestMethod]
    public void MoreAddressesThanTheFieldTakesAreRefused()
    {
        Assert.AreEqual(BlueprintErrorCodes.TooManyAddresses, Addresses.Check("20.42.1.1,20.42.1.2,20.42.1.3,20.42.1.4,20.42.1.5"));
    }

    [TestMethod]
    public void TheListSplitsIntoItsAddressesAndAnEmptyListIntoNone()
    {
        CollectionAssert.AreEqual(new List<string> { "20.42.1.7", "52.160.9.1" }, AddressListField.Split("20.42.1.7,52.160.9.1").ToList());
        Assert.IsEmpty(AddressListField.Split(string.Empty));
    }

    [TestMethod]
    public void AnAddressListIsAlwaysSecuritySensitiveAndItsLongestTextFitsItsLength()
    {
        Assert.IsTrue(Addresses.IsSecuritySensitive);
        Assert.AreEqual((4 * 16) - 1, Addresses.MaxLength);
        Assert.IsNull(Addresses.Check("200.200.200.201,200.200.200.202,200.200.200.203,200.200.200.204"));
    }

    [TestMethod]
    [DataRow("-app", DisplayName = "a leading hyphen")]
    [DataRow("app-", DisplayName = "a trailing hyphen")]
    public void ATextFieldWithARuleRefusesAValueThatBreaksIt(string value)
    {
        Assert.AreEqual(BlueprintErrorCodes.ParameterPattern, NoEdgeHyphen.Check(value));
    }

    [TestMethod]
    public void ATextFieldChecksItsCharactersAndLengthBeforeItsRule()
    {
        Assert.AreEqual(BlueprintErrorCodes.ParameterCharacters, NoEdgeHyphen.Check("-App"));
        Assert.AreEqual(BlueprintErrorCodes.ParameterLength, NoEdgeHyphen.Check("-"));
        Assert.IsNull(NoEdgeHyphen.Check("devopsapp-web"));
    }

    [TestMethod]
    public void ARuleWithoutAHintForPeopleIsRefused()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new TextField("name", 1, 5, "abc", isSecuritySensitive: false, "^a+$", patternHint: null));
    }
}
