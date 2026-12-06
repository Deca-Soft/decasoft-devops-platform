using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Every shape a review round got past the scanner, kept for good: a row may be added, never removed (docs/23 §9).
[TestClass]
public sealed class EvasionCorpusTests
{
    private static readonly string Pw = Password("corpus");
    private static readonly string Token = Chars(Alphanumeric, 40, "corpus-token");
    private static readonly string Github = "ghp_" + Chars(Alphanumeric, 36, "corpus-github");
    private static readonly string AccountKey = Chars(Base64, 86, "corpus-key") + "==";
    private static readonly string UrlPassword = "Fk9" + Chars(Alphanumeric, 16, "corpus-url") + "Xq7";

    public static IEnumerable<object[]> Rows =>
    [
        // Round 1.
        ["r1 env password with symbols", "DB_PASSWORD=", "Xk9#mP2" + "$vL7!qR4@zT6wQ", ""],
        ["r1 exported quoted token", "export API_TOKEN='", Pw + " tail", "'"],
        ["r1 json password", "{\"password\": \"", "Summer2024" + "!Secure", "\"}"],
        ["r1 quoted client secret", "client_secret: \"", "Ab1!Cd2@" + "Ef3#Gh4$Ij5%", "\""],
        ["r1 quoted passphrase", "password: \"", "correct horse " + "battery 42 staple", "\""],
        ["r1 odbc braces", "Server=fake.invalid;Pwd={", "Fk1;x}}" + Chars(Alphanumeric, 6, "odbc") + "!q", "};"],
        ["r1 password starting with a dollar", "Server=fake.invalid;Password=", "$Fk9" + Chars(Alphanumeric, 8, "dollar"), ";"],
        ["r1 password starting with a percent", "Server=fake.invalid;Password=", "%Fk9" + Chars(Alphanumeric, 8, "percent"), ";"],
        ["r1 api key with a symbol", "api_key=", "Ab3dEf6h" + "!tail9Xy", ""],

        // Round 2, item 1: JSON as text.
        ["json password", "{\"password\":\"", Pw, "\"}"],
        ["json app setting", "[{\"name\":\"DB_PASSWORD\",\"value\":\"", Pw, "\"}]"],
        ["json argument after a flag", "{\"args\":[\"--password\",\"", Pw, "\"]}"],
        ["json arm parameter", "{\"adminPassword\":{\"value\":\"", Pw, "\"}}"],
        ["json account key", "{\"accountKey\":\"", AccountKey, "\"}"],

        // Item 2: URLs.
        ["url user and password", "postgres://admin:", UrlPassword, "@db.fake.invalid:5432/app"],
        ["url password without user", "redis://:", UrlPassword, "@cache.fake.invalid:6379"],
        ["url token as user", "https://", Token, "@git.fake.invalid/org/repo.git"],
        ["curl user", "curl -u admin:", Pw, " https://fake.invalid"],
        ["curl user long option", "curl --user \"admin:", Pw, "\" https://fake.invalid"],

        // Item 3: keyword forms.
        ["markdown bold label", "**Password:** ", Pw, ""],
        ["markdown table", "| Password | ", Pw, " |"],
        ["arrow", "password -> ", Pw, ""],
        ["label dash", "Password - ", Pw, ""],
        ["prose with words between", "the password for the sa account is ", Pw, ""],
        ["prose will be", "The admin password will be ", Pw, ""],
        ["sql with password n-quoted", "CREATE LOGIN app WITH PASSWORD = N'", Pw, "'"],
        ["sql password quoted", "ALTER USER app WITH PASSWORD '", Pw, "'"],
        ["sql role password", "CREATE ROLE app LOGIN PASSWORD '", Pw, "'"],
        ["sql identified by", "CREATE USER app IDENTIFIED BY '", Pw, "'"],
        ["xml element", "<password>", Pw, "</password>"],
        ["xml app setting", "<add key=\"DbPassword\" value=\"", Pw, "\" />"],
        ["bicep parameter default", "param adminPassword string = '", Pw, "'"],
        ["yaml name then value", "- name: dbPassword\n  value: ", Pw, ""],
        ["netrc", "machine fake.invalid login app password ", Pw, ""],

        // Item 4: vocabulary, English and Spanish.
        ["pass", "pass=", Pw, ""],
        ["upper-case pass in a name", "DB_PASS: ", Pw, ""],
        ["pw", "pw: ", Pw, ""],
        ["camel-case pw", "dbPw=", Pw, ""],
        ["psw", "psw=", Pw, ""],
        ["pswd", "pswd: ", Pw, ""],
        ["contrase\u00F1a", "contrase\u00F1a: ", Pw, ""],
        ["contrasena", "contrasena=", Pw, ""],
        ["clave", "clave: ", Pw, ""],
        ["spanish prose", "la contrase\u00F1a es ", Pw, ""],

        // Item 5: command lines and PowerShell.
        ["named password option", "deploy --db-password ", Pw, ""],
        ["password option with equals", "deploy --password=", Pw, ""],
        ["powershell password parameter", "New-LocalUser -Name svc -Password ", Pw, ""],
        ["client secret option", "az login --service-principal -u app --client-secret ", Token, " --tenant t"],
        ["account key option", "az storage blob list --account-key ", AccountKey, ""],
        ["sas token option", "azcopy copy x y --sas-token ", Token, ""],
        ["docker login -p", "docker login -u ci -p ", Pw, " registry.fake.invalid"],
        ["az login -p", "az login -u ci@fake.invalid -p ", Pw, ""],
        ["sshpass -p", "sshpass -p ", Pw, " ssh ci@fake.invalid"],
        ["az sql -p", "az sql server create -n s -g g -u admin -p ", Pw, ""],
        ["convertto-securestring", "$secure = ConvertTo-SecureString '", Pw, "' -AsPlainText -Force"],
        ["convertto-securestring short value", "ConvertTo-SecureString \"", "hunter", "\" -AsPlainText -Force"],
        ["openssl pass argument", "openssl enc -aes256 -pass pass:", Pw, " -in f"],
        ["openssl -k", "openssl enc -aes256 -k ", Pw, " -in f"],
        ["net user", "net user svc ", Pw, " /add"],
        ["htpasswd -b", "htpasswd -b .htpasswd app ", Pw, ""],
        ["echo into docker login", "echo ", Pw, " | docker login --password-stdin -u ci registry.fake.invalid"],
        ["mysql quoted attached", "mysql -u root -p'", Pw, "' app"],
        ["mysql spaced", "mysql -h db -u root -p ", Pw, " app"],
        ["sqlcmd", "sqlcmd -S fake.invalid -U sa -P ", Pw, ""],

        // Item 6: where an unquoted value ends.
        ["comma inside", "password=", "Ab,9" + Chars(Alphanumeric, 10, "comma") + "!x", ""],
        ["semicolon inside", "password=", "Ab;9" + Chars(Alphanumeric, 10, "semicolon") + "!x", ""],
        ["unmatched leading quote", "password=", "\"Ab9" + Chars(Alphanumeric, 10, "unmatched"), ""],
        ["embedded quote", "password=", "Ab\"9" + Chars(Alphanumeric, 10, "embedded"), ""],
        ["unquoted passphrase", "password: ", "correct horse " + "battery 42 staple", ""],
        ["trailing dot", "password: ", Pw + ".", ""],
        ["escaped quote inside", "password = \"", "Ab\\\"9" + Chars(Alphanumeric, 10, "escaped"), "\""],
        ["powershell variable from convertto", "$pw = ConvertTo-SecureString '", Pw, "' -AsPlainText"],
        ["odbc word in braces", "Server=fake.invalid;Pwd={", "CorrectHorseBatteryStaple", "};"],

        // Item 7: one character class.
        ["digits only", "password: ", "8264019573620184", ""],
        ["lower case letters only", "password: ", "qmzvtrpxkwhdlbsy", ""],

        // Item 8: escapes that hid what followed.
        ["unterminated osc", "\u001B]8;;", Github, ""],
        ["bare escape", "\u001B", Github, ""],
        ["open csi", "\u001B[", Github, ""],

        // Item 10: encodings.
        ["url encoded twice", "", "%2567hp_" + Chars(Alphanumeric, 36, "url2"), ""],
        ["html encoded twice", "", "&amp;#103;hp_" + Chars(Alphanumeric, 36, "html2"), ""],
        ["unicode escape", "", "\\u0067hp_" + Chars(Alphanumeric, 36, "uesc"), ""],
        ["hex escape", "", "\\x67hp_" + Chars(Alphanumeric, 36, "xesc"), ""],
        ["string concatenation", "", "\"ghp_" + Chars(Alphanumeric, 18, "join1") + "\" + \"" + Chars(Alphanumeric, 18, "join2") + "\"", ""],
        ["soft line break", "", "ghp_" + Chars(Alphanumeric, 18, "soft1") + "=\n" + Chars(Alphanumeric, 18, "soft2"), ""],
        ["jwt split over lines", "", "eyJ" + Chars(Base64Url, 20, "split1") + "\n.eyJ" + Chars(Base64Url, 30, "split2") + "." + Chars(Base64Url, 20, "split3"), ""],
        ["sas after a semicolon", "SharedAccessSignature=sv=2024-01-01;sig=", Chars(Base64, 40, "sas-semi"), ""],
        ["base64 of a token", "", Convert.ToBase64String(Encoding.UTF8.GetBytes(Github)), ""],

        // Item 11: Unicode.
        ["combining mark", "", "g\u0301hp_" + Chars(Alphanumeric, 36, "mark"), ""],
        ["enclosing mark", "", "g\u20DDhp_" + Chars(Alphanumeric, 36, "enclosing"), ""],
        ["supplementary format character", "", "gh\uD804\uDCBDp_" + Chars(Alphanumeric, 36, "kaithi"), ""],
        ["braille blank", "", "gh\u2800p_" + Chars(Alphanumeric, 36, "braille"), ""],
        ["script g look-alike", "", "\u0261hp_" + Chars(Alphanumeric, 36, "scriptg"), ""],
    ];

    [TestMethod]
    [DynamicData(nameof(Rows))]
    public void EveryEvasionIsCaughtWholly(string label, string before, string secret, string after)
    {
        var scan = Scanner().Scan(before + secret + after);

        var covering = scan.Hits.Where(hit => hit.Kind is not (SecretKind.ScanIncomplete or SecretKind.CanarySearchIncomplete)
            && hit.Start <= before.Length && hit.Start + hit.Length >= before.Length + secret.Length);
        Assert.IsTrue(covering.Any(), $"{label}: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    public void TheCorpusHasEveryRow()
    {
        Assert.IsGreaterThanOrEqualTo(92, Rows.Count(), string.Create(CultureInfo.InvariantCulture, $"rows: {Rows.Count()}"));
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());
}
