using System.Buffers.Binary;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Deployments;

namespace Decasoft.DevOpsPlatform.UnitTests.Deployments;

/// <summary>RFC 8785 (JSON Canonicalization Scheme); the expected texts are the RFC's own examples and Appendix B.</summary>
[TestClass]
public sealed class CanonicalJsonTests
{
    [TestMethod]
    public void TheRfcExampleCanonicalizesAndHashesAsPublished()
    {
        const string input = """
            {
              "numbers": [333333333.33333329, 1E30, 4.50, 2e-3, 0.000000000000000000000000001],
              "string": "\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"\/",
              "literals": [null, true, false]
            }
            """;

        var canonical = Canonical(input);

        Assert.AreEqual("""{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""", canonical);
        Assert.AreEqual("2d5e01a318d0f0879ab568c4be289c8b1f64ef8921a53c6277d5e069978baacb", Sha256(input));
    }

    // Names sort by UTF-16 code unit, so the emoji's surrogates come before U+FB33.
    [TestMethod]
    public void NamesSortByUtf16CodeUnits()
    {
        const string input = """
            {
              "\u20ac": "Euro Sign",
              "\r": "Carriage Return",
              "\ufb33": "Hebrew Letter Dalet With Dagesh",
              "1": "One",
              "\ud83d\ude00": "Emoji: Grinning Face",
              "\u0080": "Control",
              "\u00f6": "Latin Small Letter O With Diaeresis"
            }
            """;

        var canonical = Canonical(input);

        Assert.AreEqual(
            "{\"\\r\":\"Carriage Return\",\"1\":\"One\",\"\u0080\":\"Control\",\"\u00f6\":\"Latin Small Letter O With Diaeresis\",\"\u20ac\":\"Euro Sign\",\"\ud83d\ude00\":\"Emoji: Grinning Face\",\"\ufb33\":\"Hebrew Letter Dalet With Dagesh\"}",
            canonical);
        Assert.AreEqual("5e321556d22018a9656991a9e94f77ec175fa193e52a2429d312f8419ec8b08c", Sha256(input));
    }

    [TestMethod]
    [DataRow("0000000000000000", "0")]
    [DataRow("8000000000000000", "0")]
    [DataRow("0000000000000001", "5e-324")]
    [DataRow("8000000000000001", "-5e-324")]
    [DataRow("7fefffffffffffff", "1.7976931348623157e+308")]
    [DataRow("ffefffffffffffff", "-1.7976931348623157e+308")]
    [DataRow("4340000000000000", "9007199254740992")]
    [DataRow("c340000000000000", "-9007199254740992")]
    [DataRow("4430000000000000", "295147905179352830000")]
    [DataRow("44b52d02c7e14af5", "9.999999999999997e+22")]
    [DataRow("44b52d02c7e14af6", "1e+23")]
    [DataRow("44b52d02c7e14af7", "1.0000000000000001e+23")]
    [DataRow("444b1ae4d6e2ef4e", "999999999999999700000")]
    [DataRow("444b1ae4d6e2ef4f", "999999999999999900000")]
    [DataRow("444b1ae4d6e2ef50", "1e+21")]
    [DataRow("3eb0c6f7a0b5ed8c", "9.999999999999997e-7")]
    [DataRow("3eb0c6f7a0b5ed8d", "0.000001")]
    [DataRow("41b3de4355555553", "333333333.3333332")]
    [DataRow("41b3de4355555554", "333333333.33333325")]
    [DataRow("41b3de4355555555", "333333333.3333333")]
    [DataRow("41b3de4355555556", "333333333.3333334")]
    [DataRow("41b3de4355555557", "333333333.33333343")]
    [DataRow("becbf647612f3696", "-0.0000033333333333333333")]
    [DataRow("43143ff3c1cb0959", "1424953923781206.2")]
    public void NumbersAreWrittenAsEcmaScriptWritesThem(string ieeeHex, string expected)
    {
        var value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(Convert.FromHexString(ieeeHex)));

        var canonical = Canonical($"[{value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}]");

        Assert.AreEqual($"[{expected}]", canonical);
    }

    [TestMethod]
    public void ControlCharactersUseTheShortEscapesOrLowerCaseHexAndNothingElseIsEscaped()
    {
        var canonical = Canonical("""["\b\t\n\f\r\u0001\u001F\u007f\u2028/<>&'é"]""");

        Assert.AreEqual("[\"\\b\\t\\n\\f\\r\\u0001\\u001f\u007f\u2028/<>&'é\"]", canonical);
    }

    [TestMethod]
    public void WhitespaceIsDroppedAndArraysKeepTheirOrder()
    {
        Assert.AreEqual("""{"a":[3,1,2],"b":{"c":{},"d":[]}}""", Canonical(" { \"b\" : { \"d\" : [ ] , \"c\" : { } } ,\n \"a\" : [ 3 , 1 , 2 ] } "));
    }

    // RFC 8785 needs I-JSON: unique names, numbers a double can hold, and well-formed strings.
    [TestMethod]
    [DataRow("""{"a":1,"a":2}""")]
    [DataRow("""{"outer":{"a":1,"a":1}}""")]
    [DataRow("[1e400]")]
    [DataRow("""["\ud800"]""")]
    [DataRow("""{"\udc00":1}""")]
    public void InputOutsideIJsonIsRefused(string input)
    {
        using var document = JsonDocument.Parse(input);

        Assert.ThrowsExactly<ArgumentException>(() => CanonicalJson.Serialize(document.RootElement));
    }

    private static string Canonical(string json)
    {
        using var document = JsonDocument.Parse(json);
        return CanonicalJson.Serialize(document.RootElement);
    }

    private static string Sha256(string json)
    {
        using var document = JsonDocument.Parse(json);
        return CanonicalJson.Sha256(document.RootElement);
    }
}
