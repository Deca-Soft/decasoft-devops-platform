using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Prose the scanner no longer withholds, by decision (round 6): it must be precise, so these shapes are left to the layer
// that asks the person before sending (DOP-81), which takes this list as its first corpus. A row moves here from
// EvasionCorpusTests; it is never deleted.
[TestClass]
public sealed class ProseForAskLayerTests
{
    private static readonly string Strict = "Tq7" + Chars(Alphanumeric, 6, "strict") + "x9";

    public static IEnumerable<object[]> Rows =>
    [
        ["r3 passphrase after is", "the wifi password is ", "correct horse battery staple", ""],
        ["r3 passphrase after es", "la clave es ", "caballo correcto bateria grapa", ""],
        ["r4 passphrase label", "passphrase: ", "the quick brown fox jumps", ""],
        ["r4 password label passphrase", "password: ", "sky is purple tonight", ""],
        ["r4 spanish label passphrase", "contrase\u00F1a: ", "la casa es azul", ""],
        ["r4 value is the sa password", "", Strict, " is the sa password"],
        ["r4 value es la contrasena del sa", "", Strict, " es la contrase\u00F1a del sa"],
        ["r5 pass after a word", "wifi pass ", Strict, ""],
        ["r5 value then keyword", "", Strict, " is what I set as the admin password"],
        ["r5 contra strict", "contra ", Strict, ""],
    ];

    // A row the scanner withholds again belongs back in EvasionCorpusTests, not here.
    [TestMethod]
    [DynamicData(nameof(Rows))]
    public void TheScannerLeavesEachRowToTheAskLayer(string label, string before, string value, string after)
    {
        var scan = new SecretScanner(CanarySet.None, new FakeTimeProvider()).Scan(before + value + after);

        Assert.IsEmpty(scan.Hits, $"{label}: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    public void TheListIsKeptForTheAskLayer()
    {
        Assert.IsGreaterThanOrEqualTo(10, Rows.Count());
    }
}
