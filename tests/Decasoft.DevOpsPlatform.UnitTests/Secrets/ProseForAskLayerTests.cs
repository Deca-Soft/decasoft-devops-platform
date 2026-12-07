using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Prose the scanner no longer withholds, by decision (round 6): it must be precise, so these shapes are left to the layer
// that asks the person before sending (DOP-81), which takes this list as its first corpus. A row moves here from
// EvasionCorpusTests; it is never deleted.
[TestClass]
public sealed class ProseForAskLayerTests
{
    private static readonly string Strict = "Tq7" + Chars(Alphanumeric, 6, "strict") + "x9";
    private static readonly string Plain = "Fk9#" + Chars(Alphanumeric, 8, "plain") + "!qZ";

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
        ["r5 pgpass", "db.fake.invalid:5432:app:admin:", Plain, ""],
        ["r5 postfix sasl", "[smtp.fake.invalid]:587 user@fake.invalid:", Plain, ""],
    ];

    [TestMethod]
    public void TheListIsKeptForTheAskLayer()
    {
        Assert.IsGreaterThanOrEqualTo(12, Rows.Count());
    }
}