using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Security.Utilities;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Every shape a review round got past the scanner, kept for good: a row may be added, never removed (docs/23 §9), except
// that a prose row given up by decision moves to ProseForAskLayerTests for the layer that asks before sending (DOP-81).
[TestClass]
public sealed class EvasionCorpusTests
{
    private const string EnvTable = "Name                           Value\n----                           -----\n";
    private const string NarrowEnvTable = "Name                Value\n----                -----\n";
    private static readonly string Pw = Password("corpus");
    private static readonly string Token = Chars(Alphanumeric, 40, "corpus-token");
    private static readonly string Github = "ghp_" + Chars(Alphanumeric, 36, "corpus-github");
    private static readonly string AccountKey = Chars(Base64, 86, "corpus-key") + "==";
    private static readonly string UrlPassword = "Fk9" + Chars(Alphanumeric, 16, "corpus-url") + "Xq7";
    private static readonly string Strict = "Tq7" + Chars(Alphanumeric, 6, "strict") + "x9";
    private static readonly string Plain = "Fk9#" + Chars(Alphanumeric, 8, "plain") + "!qZ";
    private static readonly string Pfx = Pkcs12();
    private static readonly string ShortPw = "Fk9!" + Chars(Alphanumeric, 8, "corpus-short");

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

        // Round 3, item 1: a rejected match no longer hides the next one.
        ["r3 minified json with a password profile first", "{\"passwordProfile\":{\"forceChange\":true},\"password\":\"", Pw, "\"}"],
        ["r3 password hint before the password", "{\"username\":\"admin\",\"passwordHint\":\"blue\",\"password\":\"", Pw, "\"}"],
        ["r3 secret name before the password", "secretName: kv-app, password: ", Pw, ""],
        ["r3 token url before the client secret", "tokenUrl=https://login.fake.invalid/token client_secret=", Token, ""],
        ["r3 logfmt secret name before the password", "level=info secret_name=app-db password=", Pw, ""],

        // Item 2: decoded base64.
        ["r3 base64 of a keyword assignment", "", Base64Of("password=" + Pw), ""],
        ["r3 docker auth field", "{\"auths\":{\"registry.fake.invalid\":{\"auth\":\"", Base64Of("ci:" + ShortPw), "\"}}}"],
        ["r3 npmrc auth", "_auth=", Base64Of("ci:" + ShortPw), ""],
        ["r3 kubernetes secret data", "data:\n  password: ", Base64Of(ShortPw), ""],
        ["r3 dockerconfigjson", ".dockerconfigjson: ", Base64Of("{\"auths\":{\"registry.fake.invalid\":{\"auth\":\"" + Base64Of("ci:" + ShortPw) + "\"}}}"), ""],
        ["r3 long base64 run", "", Base64Of("password=" + Pw + "\n" + string.Concat(Enumerable.Repeat("filler text for a long attachment\n", 16))), ""],
        ["r3 powershell encoded command", "powershell -EncodedCommand ", Utf16Base64Of("$p = ConvertTo-SecureString '" + Pw + "' -AsPlainText -Force"), ""],

        // Item 3: name and value in any order.
        ["r3 bicep inline object", "{ name: 'DB_PASSWORD', slotSetting: false, value: '", Pw, "' }"],
        ["r3 flow style value first", "env: [{value: ", Pw, ", name: DB_PASSWORD}]"],
        ["r3 add element value first", "<add value=\"", Pw, "\" key=\"DbPassword\" />"],
        ["r3 yaml list item value first", "- value: ", Pw, "\n  name: DB_PASSWORD"],
        ["r3 json value then name", "[{\"value\":\"", Pw, "\",\"name\":\"DB_PASSWORD\"}]"],

        // Item 4 and the identifiable keys Microsoft publishes (github.com/microsoft/security-utilities).
        ["r3 key vault secret show", "{\"attributes\": {\"enabled\": true}, \"id\": \"https://kv-fake.vault.azure.net/secrets/db/0123456789abcdef\", \"value\": \"", "blue-ocean-" + Chars(Alphanumeric, 4, "kv"), "\"}"],
        ["r3 key vault value before id", "{\"value\": \"", "blue-ocean-" + Chars(Alphanumeric, 4, "kv2"), "\", \"id\": \"https://kv-fake.vault.azure.net/secrets/db\"}"],
        ["r3 storage identifiable key", "use ", MicrosoftKey<AzureStorageAccountIdentifiableKey>(), " for now"],
        ["r3 cosmos identifiable key", "use ", MicrosoftKey<AzureCosmosDBIdentifiableKey>(), " for now"],
        ["r3 service bus identifiable key", "use ", MicrosoftKey<AzureServiceBusIdentifiableKey>(), " for now"],
        ["r3 event hubs identifiable key", "use ", MicrosoftKey<AzureEventHubIdentifiableKey>(), " for now"],
        ["r3 iot hub identifiable key", "use ", MicrosoftKey<AzureIotHubIdentifiableKey>(), " for now"],
        ["r3 search identifiable key", "use ", MicrosoftKey<AzureSearchIdentifiableQueryKey>(), " for now"],
        ["r3 function identifiable key", "use ", MicrosoftKey<AzureFunctionIdentifiableKey>(), " for now"],
        ["r3 api management identifiable key", "use ", MicrosoftKey<AzureApimIdentifiableSubscriptionKey>(), " for now"],
        ["r3 container registry identifiable key", "use ", MicrosoftKey<AzureContainerRegistryIdentifiableKey>(), " for now"],
        ["r3 event grid identifiable key", "use ", MicrosoftKey<AzureEventGridIdentifiableKey>(), " for now"],
        ["r3 redis identifiable key", "use ", MicrosoftKey<AzureCacheForRedisIdentifiableKey>(), " for now"],
        ["r3 relay identifiable key", "use ", MicrosoftKey<AzureRelayIdentifiableKey>(), " for now"],
        ["r3 azure openai cask key", "use ", CaskKey("AOAI", longForm: false), " for now"],
        ["r3 azure devops cask pat", "use ", CaskKey("AZDO", longForm: false), " for now"],
        ["r3 azure devops cask pat with the long suffix", "use ", CaskKey("AZDO", longForm: true), " for now"],
        ["r3 entra secret 7q", "use ", "a1b7Q~" + Chars(EntraSecretAlphabet, 34, "entra7"), " for now"],
        ["r3 entra secret 8q", "use ", "x9z8Q~" + Chars(EntraSecretAlphabet, 34, "entra8"), " for now"],
        ["r3 nuget api key", "use ", "oy2" + Chars(LowerBase32, 43, "nuget"), " for now"],
        ["r3 npm token", "use ", "npm_" + Chars(Alphanumeric, 36, "npm"), " for now"],
        ["r3 databricks token", "use ", "dapi" + Chars(Hex, 32, "databricks"), " for now"],
        ["r3 legacy cosmos key near its host", "https://cosmos-fake.documents.azure.com:443/ primary ", AccountKey, ""],
        ["r3 legacy service bus key near its host", "sb://ns-fake.servicebus.windows.net/ RootManageSharedAccessKey ", Chars(Base64, 43, "legacy-sb") + "=", ""],
        ["r3 legacy storage account and key", "StorageAccount=stfake StorageKey=", AccountKey, ""],
        ["r3 function code in a url", "https://fn-fake.azurewebsites.net/api/run?code=", Chars(Base64Url, 54, "fncode") + "==", ""],
        ["r3 subscription key query", "https://apim-fake.azure-api.net/orders?subscription-key=", Chars(Hex, 32, "apim-query"), ""],
        ["r3 subscription key header", "Ocp-Apim-Subscription-Key: ", Chars(Hex, 32, "apim-header"), ""],
        ["r3 camel case key field", "storageKey: ", Chars(Alphanumeric, 32, "camel-key"), ""],
        ["r3 numbered key field", "key1 = ", Chars(Hex, 32, "key1"), ""],
        ["r3 hex function key", "functionKey: \"", Chars(Hex, 32, "fnkey"), "\""],
        ["r3 service principal key", "serviceprincipalkey=", Chars(Alphanumeric, 24, "spkey") + "~x", ""],
        ["r3 machine validation key", "<machineKey validationKey=\"", Chars(UpperHex, 128, "validation"), "\" validation=\"HMACSHA256\" />"],
        ["r3 machine decryption key", "<machineKey decryptionKey=\"", Chars(UpperHex, 64, "decryption"), "\" decryption=\"AES\" />"],
        ["r3 bare account key in prose", "here it is ", AccountKey, " (no expiry)"],
        ["r3 az table output", "KeyName    Permissions    Value\n---------  -------------  --------------------------------------------\nkey1       FULL           ", Chars(Base64, 43, "az-table") + "=", ""],
        ["r3 get-azstorageaccountkey table", "KeyName Value                                        Permissions\n------- -----                                        -----------\nkey1    ", Chars(Base64, 43, "ps-table") + "=", " Full"],

        // Item 5: command lines.
        ["r3 keytool storepass", "keytool -list -keystore app.jks -storepass ", Pw, ""],
        ["r3 keytool keypass", "keytool -genkey -alias app -keypass ", Pw, " -keystore app.jks"],
        ["r3 keytool srcstorepass", "keytool -importkeystore -srcstorepass ", Pw, " -destkeystore b.jks"],
        ["r3 openssl passout", "openssl pkcs12 -export -passout pass:", Pw, " -out a.pfx"],
        ["r3 signtool", "signtool sign /f cert.pfx /p ", Pw, " app.exe"],
        ["r3 certutil", "certutil -p ", Pw, " -importpfx cert.pfx"],
        ["r3 dotnet dev-certs", "dotnet dev-certs https -ep cert.pfx -p ", Pw, ""],
        ["r3 dotnet nuget add source", "dotnet nuget add source https://pkgs.fake.invalid/index.json -n feed -u ci -p ", Pw, " --store-password-in-clear-text"],
        ["r3 redis-cli", "redis-cli -h cache.fake.invalid -a ", Pw, " ping"],
        ["r3 mongosh", "mongosh \"mongodb://db.fake.invalid\" -u admin -p ", Pw, ""],
        ["r3 xfreerdp", "xfreerdp /v:host.fake.invalid /u:admin /p:", Pw, ""],
        ["r3 psexec", "psexec \\\\host -u admin -p ", Pw, " cmd"],
        ["r3 net use", "net use Z: \\\\files.fake.invalid\\share ", Pw, " /user:fake\\svc"],
        ["r3 smbclient", "smbclient //files.fake.invalid/share -U svc%", Pw, ""],
        ["r3 argument array mysql", "[\"mysql\", \"-u\", \"root\", \"-p\", \"", Pw, "\"]"],
        ["r3 argument array sqlcmd", "{\"command\": [\"sqlcmd\", \"-S\", \"db\", \"-U\", \"sa\", \"-P\", \"", Pw, "\"]}"],
        ["r3 argument array curl user", "[\"curl\", \"-u\", \"admin:", Pw, "\", \"https://fake.invalid\"]"],

        // Item 6: keyword forms.
        ["r3 value on the next line", "Password:\n", Pw, ""],
        ["r3 bold label then the next line", "**Password**\n", Pw, ""],
        ["r3 equals then the next line", "DB_PASSWORD=\n", Pw, ""],
        ["r3 tsv table", "user\tpassword\tnotes\nadmin\t", Pw, "\tprod"],
        ["r3 csv table", "user,password,notes\nadmin,", Pw, ",prod"],
        ["r3 markdown table header", "| User | Password |\n|---|---|\n| admin | ", Pw, " |"],
        ["r3 powershell table", "UserName Password\n-------- --------\nadmin    ", Pw, ""],
        ["r3 qualifier with a user and host", "password for sa@prod: ", Pw, ""],
        ["r3 qualifier in parentheses", "password (prod): ", Pw, ""],
        ["r3 keyword in backticks", "`password`: ", Pw, ""],
        ["r3 dotted qualifier", "password.prod = ", Pw, ""],
        ["r3 six words before the colon", "password for the old reporting database server: ", Pw, ""],
        ["r3 arrow character", "password \u2192 ", Pw, ""],
        ["r3 em dash", "password \u2014 ", Pw, ""],
        ["r3 set to", "I set the admin password to ", Pw, ""],
        ["r3 changed to", "changed the sa password to ", Pw, " yesterday"],
        ["r3 new password", "new password ", Pw, ""],
        ["r3 quedo en", "la contrase\u00F1a qued\u00F3 en ", Pw, ""],
        ["r3 use as the password", "use ", Pw, " as the password"],
        ["r3 creds", "creds: ", Pw, ""],
        ["r3 credenciales", "credenciales: ", Pw, ""],
        ["r3 contrasenia", "contrasenia: ", Pw, ""],
        ["r3 llave", "llave: ", Token, ""],
        ["r3 passcode", "passcode: ", "48291736", ""],
        ["r3 pat", "PAT: ", Token, ""],
        ["r3 totp seed", "TOTP seed: ", Chars(UpperBase32, 32, "totp"), ""],
        ["r3 setup key", "setup key: ", Chars(UpperBase32, 32, "setup"), ""],
        ["r3 single word after a colon", "password: ", "sunshine", ""],
        ["r3 single word after equals", "pwd=", "letmein", ""],
        ["r3 spanish single word", "contrase\u00F1a: ", "mariposa", ""],
        ["r3 quoted single word", "{\"password\": \"", "sunshine", "\"}"],
        ["r3 html password input", "<input type=\"password\" name=\"login\" value=\"", Pw, "\">"],
        ["r3 html input value first", "<input value=\"", Pw, "\" type=\"password\">"],
        ["r3 value starting with a dash", "--password ", "-Fk9#" + Chars(Alphanumeric, 8, "dash"), ""],
        ["r3 bare braces after pwd", "Pwd={", "Xk9" + Chars(Alphanumeric, 9, "braces"), "}"],
        ["r3 braces after password", "password={", "CorrectHorse42", "}"],

        // Item 7: vendor token shapes.
        ["r3 slack webhook", "", "https://hooks.slack.com/services/T" + Chars(UpperBase32, 8, "slack-t") + "/B" + Chars(UpperBase32, 8, "slack-b") + "/" + Chars(Alphanumeric, 24, "slack"), ""],
        ["r3 teams webhook", "", "https://fake.webhook.office.com/webhookb2/" + Guid("teams1") + "@" + Guid("teams2") + "/IncomingWebhook/" + Chars(Hex, 32, "teams") + "/" + Guid("teams3"), ""],
        ["r3 discord webhook", "", "https://discord.com/api/webhooks/" + Chars("0123456789", 18, "discord-id") + "/" + Chars(Base64Url, 68, "discord"), ""],
        ["r3 slack bot token", "use ", "xoxb-" + Chars("0123456789", 12, "xoxb1") + "-" + Chars("0123456789", 12, "xoxb2") + "-" + Chars(Alphanumeric, 24, "xoxb"), " for now"],
        ["r3 sendgrid key", "use ", "SG." + Chars(Base64Url, 22, "sg1") + "." + Chars(Base64Url, 43, "sg2"), " for now"],
        ["r3 stripe secret key", "use ", "sk_" + "live_" + Chars(Alphanumeric, 24, "stripe"), " for now"],
        ["r3 stripe restricted key", "use ", "rk_" + "live_" + Chars(Alphanumeric, 24, "stripe-rk"), " for now"],
        ["r3 openai project key", "use ", "sk-proj-" + Chars(Base64Url, 48, "openai-proj"), " for now"],
        ["r3 openai key", "use ", "sk-" + Chars(Alphanumeric, 48, "openai"), " for now"],
        ["r3 pypi token", "use ", "pypi-" + "AgEI" + Chars(Base64Url, 60, "pypi"), " for now"],
        ["r3 docker hub token", "use ", "dckr_" + "pat_" + Chars(Base64Url, 27, "docker"), " for now"],
        ["r3 google api key", "use ", "AIza" + Chars(Base64Url, 35, "google"), " for now"],
        ["r3 twilio auth token", "TWILIO_AUTH_TOKEN=", Chars(Hex, 32, "twilio"), ""],
        ["r3 twilio next to its name", "twilio: ", Chars(Hex, 32, "twilio2"), ""],
        ["r3 recovery codes", "Recovery codes:\n", RecoveryCodes(), ""],

        // Item 8: other formats.
        ["r3 cdata", "<password><![CDATA[", Pw, "]]></password>"],
        ["r3 xml value on its own line", "<password>\n  ", Pw, "\n</password>"],
        ["r3 tfstate random password", "{\"type\": \"random_password\", \"name\": \"db\", \"instances\": [{\"attributes\": {\"length\": 16, \"result\": \"", "Fk9" + Chars(Alphanumeric, 13, "tf-pw"), "\"}}]}"],
        ["r3 tfstate random string", "{\"type\": \"random_string\", \"name\": \"db\", \"instances\": [{\"attributes\": {\"length\": 16, \"result\": \"", "Fk9" + Chars(Alphanumeric, 13, "tf-str"), "\"}}]}"],
        ["r3 tfstate sensitive attribute", "{\"attributes\": {\"name\": \"db\", \"value\": \"", "blue-ocean-" + Chars(Alphanumeric, 6, "tf-sens"), "\"}, \"sensitive_attributes\": [[{\"type\": \"get_attr\", \"value\": \"value\"}]]}"],

        // Item 9: escape sequences that are neither CSI nor OSC.
        ["r3 esc 7 inside a token", "", "AKIA" + Chars(UpperBase32, 8, "esc7a") + "\u001B7" + Chars(UpperBase32, 8, "esc7b"), ""],
        ["r3 esc ( B inside a token", "", "AKIA" + Chars(UpperBase32, 8, "escba") + "\u001B(B" + Chars(UpperBase32, 8, "escbb"), ""],
        ["r3 tput sgr0 inside a token", "", "AKIA" + Chars(UpperBase32, 8, "sgra") + "\u001B(B\u001B[m" + Chars(UpperBase32, 8, "sgrb"), ""],

        // Round 3 additions: three suspected gaps.
        ["r3 redis connection string", "cache-fake.redis.cache.windows.net:6380,password=", Pw, ",ssl=True,abortConnect=False"],
        ["r3 publish settings", "<publishProfile publishMethod=\"MSDeploy\" userName=\"$app-fake\" userPWD=\"", Chars(Alphanumeric, 60, "publish"), "\" />"],

        // Round 4, item 1: a trailing semicolon ends the value.
        ["r4 lone password with a semicolon", "Password=", "Summer2024", ";"],
        ["r4 lone pwd with a semicolon", "pwd=", "Summer2024", ";"],
        ["r4 lone pwd word with a semicolon", "Pwd=", "sunshine", ";"],

        // Item 2: passphrases after a label.

        // Item 3: pretty-printed Terraform state.
        ["r4 pretty tfstate sensitive attribute", "{\n  \"attributes\": {\n    \"name\": \"db\",\n    \"value\": \"", "blue-ocean-" + Chars(Alphanumeric, 6, "tf4"), "\"\n  },\n  \"sensitive_attributes\": [\n    [\n      {\n        \"type\": \"get_attr\",\n        \"value\": \"value\"\n      }\n    ]\n  ]\n}"],

        // Item 4: keywords with a space or a dot.
        ["r4 api key with a space", "API key: ", Token, ""],
        ["r4 access key with a space", "access key = ", Token, ""],
        ["r4 private key with a space", "private key: ", Token, ""],
        ["r4 secret key", "secret key: ", Token, ""],
        ["r4 client secret", "client secret: ", Token, ""],
        ["r4 api dot key", "api.key=", Token, ""],

        // Item 5: verb chains.
        ["r4 password to log in is", "the password to log in is ", Pw, ""],
        ["r4 was changed to", "the sa password was changed to ", Pw, ""],
        ["r4 was reset to", "the admin password was reset to ", Pw, ""],
        ["r4 clave en produccion es", "la clave en producci\u00F3n es ", Pw, ""],
        ["r4 le cambie la contrasena a", "le cambi\u00E9 la contrase\u00F1a a ", Pw, ""],
        ["r4 quedo como", "la contrase\u00F1a qued\u00F3 como ", Pw, ""],
        ["r4 many words before is", "the password for the old reporting database server in the west region is ", Pw, ""],

        // Item 6: no separator, label lines, value before the keyword.
        ["r4 no separator", "password ", Strict, ""],
        ["r4 adjective and no separator", "contrase\u00F1a temporal ", Strict, ""],
        ["r4 user and pass", "usuario y pass ", Strict, ""],
        ["r4 label line then value line", "Password\n", Strict, ""],
        ["r4 heading then value", "### Password\n", Strict, ""],
        ["r4 user admin password", "user admin password ", Strict, ""],
        ["r4 log in as admin with password", "log in as admin with password ", Strict, ""],
        ["r4 entra con la clave", "entr\u00E1 con la clave ", Strict, ""],

        // Item 7: value shapes that were wrongly rejected.
        ["r4 bang that is not a yaml tag", "password: ", "!Xk9" + Chars(Alphanumeric, 8, "bang"), ""],
        ["r4 at sign and digits", "password: ", "@Summer2024", ""],
        ["r4 dollar and capitals", "password: ", "$UMMER2024", ""],
        ["r4 unbalanced bracket", "password: ", "[Fk9" + Chars(Alphanumeric, 8, "bracket") + "!", ""],
        ["r4 dotted capitalized words", "password: ", "Correct.Horse.Battery.Staple7", ""],
        ["r4 dotted with digits", "password: ", "Summer.Fun2024", ""],
        ["r4 call-like password", "password: ", "Spring(2024)", ""],
        ["r4 email-like password", "password: ", "Welcome@2024.prod", ""],
        ["r4 capitals after is", "the password is ", "WINTERISCOMING", ""],
        ["r4 url password holding an at sign", "https://admin:", "P@ssw0rd" + Chars(Alphanumeric, 4, "urlat"), "@db.fake.invalid/app"],
        ["r4 angle brackets", "password: ", "<hunter22>", ""],

        // Item 8: commands.
        ["r4 keyvault secret set", "az keyvault secret set --vault-name kv --name db --value ", Pw, ""],
        ["r4 pipeline secret variable", "az pipelines variable create --name db --secret true --value ", Pw, ""],
        ["r4 set-azkeyvaultsecret", "Set-AzKeyVaultSecret -VaultName kv -Name db -SecretValue ", Pw, ""],
        ["r4 function keys set", "az functionapp keys set -g rg -n fn --key-type functionKeys --key-name k --key-value ", Token, ""],
        ["r4 postgres flexible server", "az postgres flexible-server create -n pg -u admin -p ", Pw, ""],
        ["r4 ldapsearch -w", "ldapsearch -x -D cn=admin,dc=fake -w ", Pw, " -b dc=fake"],
        ["r4 schtasks /rp", "schtasks /create /tn job /ru svc /rp ", Pw, " /tr job.exe"],
        ["r4 setx", "setx DB_PASSWORD ", Pw, ""],
        ["r4 fish set -x", "set -x DB_PASSWORD ", Pw, ""],
        ["r4 set environment variable", "[Environment]::SetEnvironmentVariable(\"DB_PASSWORD\", \"", Pw, "\")"],
        ["r4 dotnet user-secrets", "dotnet user-secrets set \"Db:Password\" ", Pw, ""],
        ["r4 printf into login", "printf '%s' '", Pw, "' | docker login -u ci --password-stdin registry.fake.invalid"],
        ["r4 here-string into login", "docker login -u ci --password-stdin registry.fake.invalid <<< '", Pw, "'"],
        ["r4 powershell pipe into securestring", "'", Pw, "' | ConvertTo-SecureString -AsPlainText -Force"],
        ["r4 network credential", "new NetworkCredential(\"svc\", \"", Pw, "\")"],
        ["r4 quoted keyword name and value", "{ \"Password\", \"", Pw, "\" }"],
        ["r4 after as plain text", "PS> Get-AzKeyVaultSecret -VaultName kv -Name db -AsPlainText\n", Pw, ""],
        ["r4 after kubectl jsonpath", "$ kubectl get secret db -o jsonpath='{.data.password}' | base64 -d\n", Pw, ""],
        ["r4 after query tsv", "$ az cosmosdb keys list -n db -g rg --query primaryMasterKey -o tsv\n", Token, ""],
        ["r4 yaml args sequence", "args:\n  - --password\n  - ", Pw, ""],
        ["r4 setparameter element", "<setParameter name=\"DbPassword\" value=\"", Pw, "\" />"],
        ["r4 parameter element", "<parameter name=\"AdminPassword\" value=\"", Pw, "\" />"],
        ["r4 setting element", "<setting name=\"DbPassword\" serializeAs=\"String\">\n  <value>", Pw, "</value>\n</setting>"],
        ["r4 format-list", "Name  : DbPassword\nValue : ", Pw, ""],
        ["r4 mysql -pass", "mysql -u root -p", "assXk9#" + Chars(Alphanumeric, 6, "mysqlpass"), " app"],

        // Item 9: multi-line configuration and HTML.
        ["r4 arm wrapper as text", "\"adminPassword\": {\n  \"type\": \"securestring\",\n  \"value\": \"", Pw, "\"\n}"],
        ["r4 terraform variable default", "variable \"db_password\" {\n  type    = string\n  default = \"", Pw, "\"\n}"],
        ["r4 yaml block scalar", "password: |-\n  ", Pw, "\nnext: 1"],
        ["r4 bearer anywhere", "curl -H 'X-Auth: Bearer ", Chars(Base64Url, 40, "bearer"), "' https://fake.invalid"],
        ["r4 html table", "<table><tr><th>User</th><th>Password</th></tr><tr><td>admin</td><td>", Pw, "</td></tr></table>"],
        ["r4 html bold label", "<b>Password</b>: ", Pw, ""],
        ["r4 definition list", "<dt>Password</dt><dd>", Pw, "</dd>"],
        ["r4 pretty object with a nested object", "{\n  \"name\": \"DB_PASSWORD\",\n  \"tags\": { \"env\": \"prod\" },\n  \"value\": \"", Pw, "\"\n}"],

        // Item 10: tables.
        ["r4 semicolon table with a question mark", "user;password?\nadmin;", Pw, ""],
        ["r4 tab table with a hash column", "#\tuser\tpassword\n1\tadmin\t", Pw, ""],
        ["r4 single dash rule", "User  Password\n-     -\nadmin ", Pw, ""],
        ["r4 empty header cell", "| | Password |\n|---|---|\n| admin | ", Pw, " |"],

        // Item 11: escapes and line breaks.
        ["r4 double-escaped json", "{\"payload\": \"{\\\\\\\"password\\\\\\\": \\\\\\\"", Pw, "\\\\\\\"}\"}"],
        ["r4 line separator", "password:\u2028", Pw, ""],
        ["r4 lone carriage return", "Password:\r", Pw, ""],

        // Item 12: short padded base64.
        ["r4 short padded base64 auth", "_auth=", Base64Of("ci:Fk9!x7Q"), ""],

        // Item 13: vendor tokens and unarmored private keys.
        ["r4 atlassian token", "use ", "ATATT3" + Chars(Base64Url, 186, "atlassian"), " for now"],
        ["r4 gitlab token", "use ", "glpat-" + Chars(Alphanumeric, 20, "gitlab"), " for now"],
        ["r4 vault token", "use ", "hvs." + Chars(Alphanumeric, 24, "vault"), " for now"],
        ["r4 hugging face token", "use ", "hf_" + Chars(Alphanumeric, 34, "hf"), " for now"],
        ["r4 grafana token", "use ", "glsa_" + Chars(Alphanumeric, 32, "grafana") + "_" + Chars(Hex, 8, "grafana2"), " for now"],
        ["r4 postman key", "use ", "PMAK-" + Chars(Hex, 24, "postman") + "-" + Chars(Hex, 34, "postman2"), " for now"],
        ["r4 terraform cloud token", "use ", Chars(Alphanumeric, 14, "tfc") + ".atlasv1." + Chars(Alphanumeric, 67, "tfc2"), " for now"],
        ["r4 stripe test key", "use ", "sk_" + "test_" + Chars(Alphanumeric, 24, "stripe-test"), " for now"],
        ["r4 unarmored openssh key", "", "b3BlbnNzaC1rZXktdjE" + Chars(Base64, 120, "openssh"), ""],
        ["r4 unarmored pkcs1 key", "", "MIIEowIBAAKCAQEA" + Chars(Base64, 120, "pkcs1"), ""],
        ["r4 unarmored pkcs8 key", "", "MIIEvQIBADANBgkqhkiG9w0BAQEFAASC" + Chars(Base64, 120, "pkcs8"), ""],
        ["r4 unarmored ec key", "", "MHcCAQEEI" + Chars(Base64, 120, "ec"), ""],

        // Item 15: more after an accepted match.
        ["r4 token after an accepted password", "user=admin password=" + Pw + " token=", Token, ""],
        ["r4 prose then pwd", "the db is up; pwd=", Pw, ""],
        // Round 5: spaced keywords everywhere.
        ["r5 the api key is", "the API key is ", Token, ""],
        ["r5 api key dash", "Api Key - ", Token, ""],
        ["r5 api key arrow", "API key -> ", Token, ""],
        ["r5 bold api key", "**API key**: ", Token, ""],
        ["r5 api key next line", "API key:\n", Token, ""],
        ["r5 access key for prod", "access key for prod: ", Token, ""],
        ["r5 the api dot key is", "the api.key is ", Token, ""],
        ["r5 storage access key is", "the storage access key is ", Token, ""],
        ["r5 api key table cell", "| API key | ", Token, " |"],
        ["r5 password used to log in is", "the password used to log in is ", Pw, ""],

        // Quoted YAML arguments, HTML, cut-off JSON, Bearer.
        ["r5 quoted yaml args", "args:\n  - \"--password\"\n  - '", Pw, "'"],
        ["r5 html table row per line", "<table>\n  <tr><th>User</th><th>Password</th></tr>\n  <tr><td>admin</td><td>", Pw, "</td></tr>\n</table>"],
        ["r5 html definition on separate lines", "<dl>\n  <dt>Password</dt>\n  <dd>", Pw, "</dd>\n</dl>"],
        ["r5 json cut off", "{\"name\": \"DB_PASSWORD\", \"value\": \"", Pw, "\""],
        ["r5 bearer without a digit", "curl -H 'X-Auth: Bearer ", Chars("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz", 32, "bearer-letters"), "'"],

        // T1 to T3: command lines and calls.
        ["r5 plink -pw", "plink -ssh admin@host -pw ", Plain, ""],
        ["r5 lftp -u", "lftp -u admin,", Plain, " ftp.fake.invalid"],
        ["r5 sqlplus", "sqlplus system/", Plain, "@ORCL"],
        ["r5 redis requirepass", "requirepass ", Plain, ""],
        ["r5 redis config set", "CONFIG SET requirepass ", Plain, ""],
        ["r5 sudo -S", "echo ", Plain, " | sudo -S apt update"],
        ["r5 chpasswd", "echo 'root:", Plain, "' | chpasswd"],
        ["r5 openssl passwd", "openssl passwd -6 ", Plain, ""],
        ["r5 winrs -p", "winrs -r:host -u:admin -p:", Plain, " ipconfig"],
        ["r5 rar -hp", "rar a -hp", Plain, " backup.rar data"],
        ["r5 mongodump -p", "mongodump -u admin -p ", Plain, " --db app"],
        ["r5 cqlsh -p", "cqlsh -u cassandra -p ", Plain, ""],
        ["r5 twine -p", "twine upload -u __token__ -p ", Plain, " dist/*"],
        ["r5 rabbitmqctl", "rabbitmqctl add_user svc ", Plain, ""],
        ["r5 ssh-keygen -N", "ssh-keygen -t ed25519 -N \"", Plain, "\" -f key"],
        ["r5 expect send", "send \"", Plain, "\\r\""],
        ["r5 curl proxy user", "curl --proxy-user proxy:", Plain, " https://fake.invalid"],
        ["r5 curl cert password", "curl -E client.pem:", Plain, " https://fake.invalid"],
        ["r5 httpie -a", "http -a admin:", Plain, " GET fake.invalid"],
        ["r5 gh secret set", "gh secret set DB_PASSWORD --body ", Plain, ""],
        ["r5 securestring unquoted", "ConvertTo-SecureString ", Plain, " -AsPlainText -Force"],
        ["r5 nuget push -k", "nuget push pkg.nupkg -k ", Token, " -s feed"],
        ["r5 api-key flag", "dotnet nuget push pkg.nupkg --api-key ", Token, ""],
        ["r5 npm authtoken", "npm config set //registry.fake.invalid/:_authToken ", Token, ""],
        ["r5 aws configure set", "aws configure set aws_secret_access_key ", Chars(Base64, 40, "aws-configure"), ""],
        ["r5 curl oauth2 bearer", "curl --oauth2-bearer ", Token, " https://fake.invalid"],
        ["r5 python auth tuple", "requests.get(url, auth=(\"admin\", \"", Plain, "\"))"],
        ["r5 http basic auth", "HTTPBasicAuth(\"admin\", \"", Plain, "\")"],
        ["r5 smtp login", "server.login(\"user@fake.invalid\", \"", Plain, "\")"],
        ["r5 php define", "define('DB_PASSWORD', '", Plain, "');"],
        ["r5 setPassword call", "builder.setPassword(\"", Plain, "\")"],
        ["r5 WithPassword call", "container.WithPassword(\"", Plain, "\")"],

        // T4 and T5: configuration and SQL.
        ["r5 dockerfile env space", "ENV DB_PASSWORD ", Plain, ""],
        ["r5 unattend value", "<AdministratorPassword>\n  <Value>", Plain, "</Value>\n</AdministratorPassword>"],
        ["r5 wpa psk", "psk=\"", Plain, "\""],
        ["r5 wifi key material", "<keyMaterial>", Plain, "</keyMaterial>"],
        ["r5 cisco password", "username admin privilege 15 password 0 ", Plain, ""],
        ["r5 cisco isakmp key", "crypto isakmp key ", Plain, " address 0.0.0.0"],
        ["r5 snmp community", "snmp-server community ", Plain, " RO"],
        ["r5 cloud-init chpasswd", "chpasswd:\n  list: |\n    root:", Plain, ""],
        ["r5 arm securestring default", "\"adminPassword\": {\n  \"type\": \"securestring\",\n  \"defaultValue\": \"", Plain, "\"\n}"],
        ["r5 sql insert values", "INSERT INTO Users (Name, Password) VALUES ('admin', '", Plain, "');"],
        ["r5 sp_addlogin", "EXEC sp_addlogin 'app', '", Plain, "'"],
        ["r5 set password for", "SET PASSWORD FOR 'app'@'%' = '", Plain, "';"],

        // T6 to T8: printed secrets and HTTP.
        ["r5 terraform output raw", "$ terraform output -raw db_password\n", Plain, ""],
        ["r5 vault kv get field", "$ vault kv get -field=password secret/db\n", Plain, ""],
        ["r5 cat run secrets", "$ cat /run/secrets/db_password\n", Plain, ""],
        ["r5 op read", "$ op read op://vault/db/password\n", Plain, ""],
        ["r5 tsv second key", "$ az cognitiveservices account keys list -n ai-fake -g rg -o tsv\n" + Chars(Hex, 32, "tsv-first") + "\t", Chars(Hex, 32, "tsv-second"), ""],
        ["r5 tsv storage keys", "$ az storage account keys list -n stfake -o tsv\n2026-12-06T10:00:00+00:00\tkey1\tFULL\t", Chars(Base64, 52, "tsv-storage") + "==", ""],
        ["r5 authorization any scheme", "Authorization: ApiKey ", Token, ""],
        ["r5 cookie", "Cookie: session=", Token, ""],

        // T9 and T10: vendors and key material.
        ["r5 sonarqube token", "use ", "squ_" + Chars(Hex, 40, "sonar"), " now"],
        ["r5 jfrog key", "use ", "AKCp" + Chars(Alphanumeric, 69, "jfrog"), " now"],
        ["r5 google oauth secret", "use ", "GOCSPX-" + Chars(Base64Url, 28, "gocspx"), " now"],
        ["r5 google access token", "use ", "ya29." + Chars(Base64Url, 60, "ya29"), " now"],
        ["r5 slack app token", "use ", "xapp-1-A" + Chars("0123456789", 10, "xapp1") + "-" + Chars("0123456789", 13, "xapp2") + "-" + Chars(Hex, 64, "xapp3"), " now"],
        ["r5 buildkite token", "use ", "bkua_" + Chars(Hex, 40, "buildkite"), " now"],
        ["r5 bitbucket token", "use ", "ATBB" + Chars(Alphanumeric, 32, "bitbucket"), " now"],
        ["r5 doppler token", "use ", "dp.pt." + Chars("abcdefghijklmnopqrstuvwxyz0123456789", 43, "doppler"), " now"],
        ["r5 shopify token", "use ", "shpat_" + Chars(Hex, 32, "shopify"), " now"],
        ["r5 digitalocean token", "use ", "dop_v1_" + Chars(Hex, 64, "digitalocean"), " now"],
        ["r5 linear key", "use ", "lin_api_" + Chars(Alphanumeric, 40, "linear"), " now"],
        ["r5 new relic key", "use ", "NRAK-" + Chars(UpperBase32, 27, "newrelic"), " now"],
        ["r5 groq key", "use ", "gsk_" + Chars(Alphanumeric, 52, "groq"), " now"],
        ["r5 rubygems key", "use ", "rubygems_" + Chars(Hex, 48, "rubygems"), " now"],
        ["r5 telegram bot token", "use ", Chars("0123456789", 10, "telegram1") + ":AA" + Chars(Base64Url, 33, "telegram2"), " now"],
        ["r5 age secret key", "use ", "AGE-SECRET-KEY-1" + Chars("QPZRY9X8GF2TVDW0S3JN54KHCE6MUA7L", 58, "age"), " now"],
        ["r5 square secret", "use ", "sq0csp-" + Chars(Base64Url, 43, "square"), " now"],
        ["r5 jwk private exponent", "{\"kty\":\"RSA\",\"n\":\"" + Chars(Base64Url, 40, "jwkn") + "\",\"e\":\"AQAB\",\"d\":\"", Chars(Base64Url, 86, "jwkd"), "\"}"],
        ["r5 pkcs12 base64", "", "MIIJqAgEDMII" + Chars(Base64, 100, "pkcs12"), ""],

        // T11 and P1 to P9: formatting and prose.
        ["r5 leader dots", "Password.......... ", Plain, ""],
        ["r5 code fence", "Password:\n```\n", Plain, "\n```"],
        ["r5 leet keyword", "p@$$w0rd: ", Plain, ""],
        ["r5 spaced letters", "p a s s w o r d: ", Plain, ""],
        ["r5 la contra es", "la contra es ", Plain, ""],
        ["r5 contra colon", "contra: ", Plain, ""],
        ["r5 contra del server", "contra del server: ", Plain, ""],
        ["r5 typo pasword", "pasword: ", Plain, ""],
        ["r5 typo passwrod", "passwrod: ", Plain, ""],
        ["r5 typo contrasea", "contrasea: ", Plain, ""],
        ["r5 pword", "pword: ", Plain, ""],
        ["r5 p slash w", "p/w: ", Plain, ""],
        ["r5 pw strict", "pw ", Strict, ""],
        ["r5 question separator", "password? ", Plain, ""],
        ["r5 possessive", "password's ", Plain, ""],
        ["r5 guillemet", "password\u00BB ", Plain, ""],
        ["r5 double arrow", "password \u21D2 ", Plain, ""],
        ["r5 emoji arrow", "password \u27A1\uFE0F ", Plain, ""],
        ["r5 pointing finger", "password \uD83D\uDC49 ", Plain, ""],
        ["r5 comma separator", "password, ", Plain, ""],
        ["r5 bracket qualifier", "password [prod]: ", Plain, ""],
        ["r5 arrow after words", "password for prod -> ", Plain, ""],
        ["r5 remains", "the password remains ", Plain, ""],
        ["r5 sigue siendo", "la clave sigue siendo ", Plain, ""],
        ["r5 queda", "la contrase\u00F1a queda ", Plain, ""],
        ["r5 used as", "I used ", Plain, " as the password"],
        ["r5 proba con", "prob\u00E1 con ", Plain, " como contrase\u00F1a"],
        ["r5 next line after prose", "here is the new password for the db\n\n", Strict, ""],
        ["r5 creds slash", "creds: admin / ", Plain, ""],
        ["r5 token without separator", "token ", Chars(Alphanumeric, 32, "machine"), ""],
        ["r5 the key is", "the key is ", Token, ""],
        ["r5 title case after is", "the password is ", "Tormenta", ""],

        // Round 5 follow-up: one row for each rule first built without one.
        ["r5 redis masterauth", "masterauth ", Plain, ""],
        ["r5 redis auth alone", "AUTH ", Plain, ""],
        ["r5 redis auth with a user", "AUTH default ", Plain, ""],
        ["r5 redis auth after the prompt", "127.0.0.1:6379> auth ", Plain, ""],
        ["r5 echo into passwd", "echo ", Plain, " | passwd --stdin svc"],
        ["r5 expdp", "expdp system/", Plain, "@ORCL schemas=app"],
        ["r5 impdp", "impdp system/", Plain, "@ORCL directory=dump"],
        ["r5 rman target", "rman target sys/", Plain, "@ORCL"],
        ["r5 mongorestore -p", "mongorestore -u admin -p ", Plain, " dump/"],
        ["r5 racadm -p", "racadm -r 10.0.0.5 -u root -p ", Plain, " getsysinfo"],
        ["r5 rdesktop -p", "rdesktop -u admin -p ", Plain, " host.fake.invalid"],
        ["r5 yarn npmAuthToken", "yarn config set npmAuthToken ", Token, ""],
        ["r5 pnpm authtoken", "pnpm config set //registry.fake.invalid/:_authToken ", Token, ""],
        ["r5 mc alias set", "mc alias set minio https://minio.fake.invalid AKFAKEACCESS01 ", Token, ""],
        ["r5 pulumi show secrets", "$ pulumi stack output db_password --show-secrets\n", Plain, ""],
        ["r5 aws secretsmanager text", "$ aws secretsmanager get-secret-value --secret-id db --query SecretString --output text\n", Plain, ""],
        ["r5 gcloud secrets access", "$ gcloud secrets versions access latest --secret=db\n", Plain, ""],
        ["r5 radius key", "radius-server host 10.0.0.5 auth-port 1812 key ", Plain, ""],
        ["r5 tacacs key", "tacacs-server key ", Plain, ""],
        ["r5 pre-shared-key", "  pre-shared-key local ", Plain, ""],
        ["r5 sp_password", "EXEC sp_password NULL, '", Plain, "', 'app'"],
        ["r5 ldap simple_bind_s", "conn.simple_bind_s(\"cn=admin,dc=fake\", \"", Plain, "\")"],
        ["r5 AuthenticateAsync", "await client.AuthenticateAsync(\"user@fake.invalid\", \"", Plain, "\");"],
        ["r5 changeUserPassword", "db.changeUserPassword(\"app\", \"", Plain, "\")"],
        ["r5 password setter single quotes", "builder.password('", Plain, "')"],
        ["r5 jwk prime p", "{\"kty\":\"RSA\",\"n\":\"" + Chars(Base64Url, 40, "jwkn-p") + "\",\"e\":\"AQAB\",\"p\":\"", Chars(Base64Url, 64, "jwkp"), "\"}"],
        ["r5 jwk prime q", "{\"kty\":\"RSA\",\"e\":\"AQAB\",\"q\":\"", Chars(Base64Url, 64, "jwkq"), "\"}"],
        ["r5 octopus key", "use ", "API-" + Chars("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 26, "octopus"), " now"],
        ["r5 pulumi token", "use ", "pul-" + Chars(Hex, 40, "pulumi"), " now"],
        ["r5 circleci token", "use ", "CCIPAT_" + Chars(Alphanumeric, 22, "circleci1") + "_" + Chars(Hex, 40, "circleci2"), " now"],
        ["r5 heroku token", "use ", "HRKU-" + Chars(Base64Url, 60, "heroku"), " now"],
        ["r5 mailgun key", "use ", "key-" + Chars(Hex, 32, "mailgun"), " now"],
        ["r5 mailchimp key", "use ", Chars(Hex, 32, "mailchimp") + "-us12", " now"],
        ["r5 notion secret", "use ", "secret_" + Chars(Alphanumeric, 43, "notion"), " now"],
        ["r5 notion ntn token", "use ", "ntn_" + Chars("0123456789", 11, "ntn1") + Chars(Alphanumeric, 35, "ntn2"), " now"],
        ["r5 sentry user token", "use ", "sntryu_" + Chars(Hex, 64, "sentryu"), " now"],
        ["r5 sentry org token", "use ", "sntrys_eyJ" + Chars(Base64Url, 60, "sentrys"), " now"],

        // Round 6: real gaps.
        ["r6 used to log in with twelve characters", "the password used to log in is ", "Fk9!" + Chars(Alphanumeric, 8, "used-twelve"), ""],
        ["r6 used is with fifteen characters", "the password used is ", "Fk9!" + Chars(Alphanumeric, 11, "used-fifteen"), ""],
        ["r6 truncated pretty json", "{\n  \"name\": \"DB_PASSWORD\",\n  \"value\": \"", Pw, "\""],
        ["r6 truncated nested pretty json", "{\n  \"settings\": {\n    \"name\": \"DB_PASSWORD\",\n    \"value\": \"", Pw, "\"\n"],
        ["r6 truncated pretty json with an extra field", "{\n  \"name\": \"DB_PASSWORD\",\n  \"slotSetting\": false,\n  \"value\": \"", Pw, "\""],
        ["r6 pkcs12 exported by .NET", "", Pfx, ""],
        ["r6 bold api key label then the next line", "**API key:**\n", Token, ""],
        ["r6 html blank line between rows", "<table>\n<tr><th>User</th><th>Password</th></tr>\n\n<tr><td>admin</td><td>", Pw, "</td></tr>\n</table>"],
        ["r6 json typo key", "{\"pasword\": \"", Pw, "\"}"],
        ["r6 openssl passwd with a salt", "openssl passwd -1 -salt xyz ", Plain, ""],
        ["r6 nuget setapikey", "nuget setapikey ", Token, " -source feed"],
        ["r6 sql second values row", "INSERT INTO Users (Name, Password) VALUES ('a', '" + ShortPw + "'), ('b', '", Plain, "');"],
        ["r6 azure key credential hex", "var credential = new AzureKeyCredential(\"", Chars(Hex, 32, "akc-hex"), "\");"],
        ["r6 azure key credential long", "new AzureKeyCredential(\"", Chars(Alphanumeric, 52, "akc-long"), "\")"],
        ["r6 azure named key credential", "new AzureNamedKeyCredential(\"stfake\", \"", Chars(Alphanumeric, 44, "ankc"), "\")"],
        ["r6 azure sas credential", "new AzureSasCredential(\"", "sv=2022-11-02&ss=b&sp=r&se=2027-01-01&sig=" + Chars(Alphanumeric, 43, "asc") + "%3D", "\")"],
        ["r6 client secret credential", "new ClientSecretCredential(\"" + Guid("cst") + "\", \"" + Guid("csc") + "\", \"", Chars(EntraSecretAlphabet, 40, "cscred"), "\")"],
        ["r6 jdbc getConnection", "Connection c = DriverManager.getConnection(url, \"app\", \"", Plain, "\");"],
        ["r6 php pdo", "$db = new PDO($dsn, 'app', '", Plain, "');"],
        ["r6 mysqli connect", "$link = mysqli_connect('db.fake.invalid', 'app', '", Plain, "', 'shop');"],
        ["r6 go dsn tcp", "dsn := \"app:", Plain, "@tcp(db.fake.invalid:3306)/shop\""],
        ["r6 go dsn unix", "app:", Plain, "@unix(/var/run/mysqld/mysqld.sock)/shop"],
        ["r6 oracle thin url", "jdbc:oracle:thin:app/", Plain, "@db.fake.invalid:1521/ORCL"],
        ["r6 helm registry login", "helm registry login registry.fake.invalid -u admin -p ", Plain, ""],
        ["r6 oras login", "oras login registry.fake.invalid -u admin -p ", Plain, ""],
        ["r6 crane auth login", "crane auth login registry.fake.invalid -u admin -p ", Plain, ""],
        ["r6 jenkins initial password", "Please use the following password to proceed to installation:\n\n", Chars(Hex, 32, "jenkins"), "\n\nThis may also be found at: /var/jenkins_home/secrets/initialAdminPassword"],
        ["r6 vault unseal key", "Unseal Key 1: ", Chars(Base64, 44, "unseal"), ""],
        ["r6 elasticsearch new value", "Password for the [elastic] user successfully reset.\nNew value: ", Chars(Alphanumeric, 20, "elastic"), ""],
        ["r6 lowercase pat colon", "pat: ", Chars(Alphanumeric, 32, "low-pat"), ""],
        ["r6 lowercase pat is", "the pat is ", Chars(Alphanumeric, 32, "low-pat-is"), ""],
        ["r6 sqlpackage target password", "sqlpackage /Action:Publish /SourceFile:app.dacpac /TargetServerName:db /tu:sa /tp:", Plain, ""],
        ["r6 kubectl from-literal", "kubectl create secret generic app --from-literal=CONNECTION=", Token, ""],
        ["r6 powershell basic format", "$header = \"Basic {0}\" -f \"", Base64Of("admin:" + Pw), "\""],
        ["r6 mysql here-document", "mysql -u root -p <<EOF\n", Plain, "\nEOF"],
        ["r6 openvpn static key", "", "-----BEGIN OpenVPN Static key V1-----\n" + Chars(Hex, 32, "ovpn1") + "\n" + Chars(Hex, 32, "ovpn2") + "\n-----END OpenVPN Static key V1-----", ""],
        ["r6 ssh2 encrypted private key", "", "---- BEGIN SSH2 ENCRYPTED PRIVATE KEY ----\n" + Chars(Base64, 64, "ssh2a") + "\n---- END SSH2 ENCRYPTED PRIVATE KEY ----", ""],
        ["r6 gitlab runner token", "use ", "glrt-" + Chars(Alphanumeric, 20, "glrt"), " now"],
        ["r6 gitlab deploy token", "use ", "gldt-" + Chars(Alphanumeric, 20, "gldt"), " now"],
        ["r6 gitlab trigger token", "use ", "glptt-" + Chars(Hex, 40, "glptt"), " now"],
        ["r6 gitlab ci build token", "use ", "glcbt-64_" + Chars(Alphanumeric, 20, "glcbt"), " now"],
        ["r6 gitlab runner registration token", "use ", "GR1348941" + Chars(Alphanumeric, 20, "gr13"), " now"],
        ["r6 stripe webhook secret", "use ", "whsec_" + Chars(Alphanumeric, 32, "whsec"), " now"],
        ["r6 tailscale key", "use ", "tskey-auth-k" + Chars(Alphanumeric, 10, "ts1") + "CNTRL-" + Chars(Alphanumeric, 30, "ts2"), " now"],
        ["r6 dynatrace token", "use ", "dt0c01." + Chars("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 24, "dt1") + "." + Chars("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 64, "dt2"), " now"],
        ["r6 fly token", "use ", "FlyV1 fm2_" + Chars(Base64, 60, "fly"), " now"],
        ["r6 netlify token", "use ", "nfp_" + Chars(Alphanumeric, 36, "nfp"), " now"],
        ["r6 supabase token", "use ", "sbp_" + Chars(Hex, 40, "sbp"), " now"],
        ["r6 planetscale token", "use ", "pscale_tkn_" + Chars(Alphanumeric, 43, "pstkn"), " now"],
        ["r6 planetscale password", "use ", "pscale_pw_" + Chars(Alphanumeric, 43, "pspw"), " now"],
        ["r6 render key", "use ", "rnd_" + Chars(Alphanumeric, 32, "rnd"), " now"],
        ["r6 contentful token", "use ", "CFPAT-" + Chars(Alphanumeric, 43, "cfpat"), " now"],
        ["r6 figma token", "use ", "figd_" + Chars(Alphanumeric, 40, "figd"), " now"],
        ["r6 airtable token", "use ", "pat" + Chars(Alphanumeric, 14, "air1") + "." + Chars(Hex, 64, "air2"), " now"],
        ["r6 brevo key", "use ", "xkeysib-" + Chars(Hex, 64, "brevo1") + "-" + Chars(Alphanumeric, 16, "brevo2"), " now"],
        ["r6 jfrog reference token", "use ", "cmVmdGtuOjAxOj" + Chars(Alphanumeric, 50, "jfref"), " now"],
        ["r6 harness token", "use ", "pat." + Chars(Alphanumeric, 22, "har1") + "." + Chars(Hex, 24, "har2") + "." + Chars(Alphanumeric, 20, "har3"), " now"],
        ["r6 infisical service token", "use ", "st." + Chars(Hex, 24, "inf1") + "." + Chars(Hex, 32, "inf2") + "." + Chars(Hex, 32, "inf3"), " now"],
        ["r6 1password service account token", "use ", "ops_eyJ" + Chars(Base64Url, 120, "ops"), " now"],
        ["r6 mapbox secret token", "use ", "sk.eyJ" + Chars(Base64Url, 60, "mapbox1") + "." + Chars(Base64Url, 22, "mapbox2"), " now"],
        ["r6 fcm server key", "use ", "AAAA" + Chars(Base64Url, 7, "fcm1") + ":APA91b" + Chars(Base64Url, 134, "fcm2"), " now"],
        ["r6 launchdarkly sdk key", "use ", "sdk-" + Guid("launchdarkly"), " now"],
        ["r6 ngrok authtoken", "ngrok config add-authtoken ", Chars(Alphanumeric, 27, "ngrok1") + "_" + Chars(Alphanumeric, 21, "ngrok2"), ""],
        ["r6 spanish fue", "la contrase\u00F1a fue ", Plain, ""],
        ["r6 spanish cambie por", "le cambi\u00E9 la contrase\u00F1a por ", Plain, ""],
        ["r6 spanish ahora es", "la clave ahora es ", Plain, ""],
        ["r6 login with slash", "login: admin / ", Plain, ""],
        ["r6 logon with slash", "logon: svc-deploy / ", Plain, ""],
        ["r6 credenciales son", "las credenciales son admin / ", Plain, ""],
        ["r6 double dash separator", "password -- ", Plain, ""],
        ["r6 left arrow separator", "password <- ", Plain, ""],
        ["r6 brackets inside a qualifier", "Password for the [elastic] user: ", Plain, ""],
        ["r6 pgpass under its file name", "# ~/.pgpass\ndb.fake.invalid:5432:app:admin:", Plain, ""],
        ["r6 postfix sasl_passwd under its file name", "/etc/postfix/sasl_passwd:\n[smtp.fake.invalid]:587 user@fake.invalid:", Plain, ""],

        // DOP-89.
        ["r7 base64 of a look-alike keyword", "data ", Base64Of("p\u0430ssword: " + Pw), " end"],
        ["r7 nested credentials as text", "{\"credentials\":{\"prod\":{\"value\":\"", Pw, "\"}}}"],
        ["r7 powershell 7 env table past a cut name", EnvTable + "APPSETTING_WEBSITE_CONTENTSHAR\u2026 share-01\nSA_PASSWORD                    ", Plain, ""],
        ["r7 powershell 7 env table, second row past a cut name", EnvTable + "APPSETTING_WEBSITE_CONTENTSHAR\u2026 share-01\nSA_PASSWORD                    " + ShortPw + "\nSQL_PASSWORD                   ", Plain, ""],
        ["r7 env table past a line of prose", EnvTable + "PATH                           C:\\Windows\nThe next one is the database password, rotated monthly\nDB_PASSWORD                    ", Plain, ""],
        ["r7 env table past a name longer than its column", EnvTable + "APPSETTING_WEBSITE_CONTENTSHARE_NAME share-01\nDB_PASSWORD                    ", Plain, ""],
        ["r7 env table past a name of four words", EnvTable + "My App Service Name            app-billing\nDB_PASSWORD                    ", Plain, ""],
        ["r7 user running into the password column", "User     Password\n----     --------\nadministrator ", Plain, ""],
        ["r7 host running into the password column", "Host      Password\n----      --------\ndb01.fake.invalid ", Plain, ""],
        ["r7 psk quoted at once", "psk\"", Plain, "\""],
        ["r7 psk zero-width space", "psk\u200B", Plain, ""],
        ["r7 psk soft hyphen", "psk\u00AD", Plain, ""],
        ["r7 psk word joiner", "psk\u2060", Plain, ""],
        ["r7 psk vertical tab", "psk\v", Plain, ""],
        ["r7 psk form feed", "psk\f", Plain, ""],
        ["r7 psk ansi reset", "psk\u001B[0m", Plain, ""],
        ["r7 wpa_passphrase quoted at once", "wpa_passphrase\"", Plain, "\""],
        ["r7 pre-shared-key zero-width space", "pre-shared-key\u200B", Plain, ""],
        ["r7 base64 of a password in a terminal title", "data ", Base64Of("\u001B]0;password: " + Pw + "\u0007"), " end"],
        ["r7 base64 of a token in a terminal title", "data ", Base64Of("\u001B]0;token " + Github + "\u0007"), " end"],
        ["r7 base64 of a password after a bare CSI", "data ", Base64Of("\u001B[password: " + Pw), " end"],
        ["r8 base64 inside a terminal title inside base64", "data ", Base64Of("\u001B]0;" + Base64Of("password: " + Pw) + "\u0007"), " end"],
        ["r8 psk after a slash", "wifi/psk=", Plain, ""],
        ["r8 psk after a slash, then a space", "set wireless/psk ", Plain, ""],
        ["r8 psk after a plus", "a+psk=", Plain, ""],
        ["r8 env table row named by four words", EnvTable + "Azure SQL Admin Password       ", "sunshine", ""],
        ["r8 env table row under a cut name", EnvTable + "SQL_ADMIN_PASSWORD_FOR_PRODUC\u2026 ", Plain, ""],
        ["r8 env table past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nDB_PASSWORD                    ", Plain, ""],
        ["r8 env table past a truncation mark", EnvTable + "PATH                           C:\\Windows\n[truncated]\nDB_PASSWORD                    ", Plain, ""],
        ["r9 env table row whose name fills its column", EnvTable + "SQL Admin Password for Prod DB ", Plain, ""],
        ["r9 env table row whose name fills its column, a word", EnvTable + "SQL Admin Password for Prod DB ", "sunshine", ""],
        ["r9 env table row whose name is cut", EnvTable + "Azure SQL Admin Password for \u2026 ", Plain, ""],
        ["r9 env table row whose name is cut, a word", EnvTable + "Azure SQL Admin Password for \u2026 ", "sunshine", ""],
        ["r9 env table row whose name fills its column, after a row", EnvTable + "PATH                           C:\\Windows\nSQL Admin Password for Prod DB ", Plain, ""],
        ["r9 env table row whose name fills its column, a word, after a row", EnvTable + "PATH                           C:\\Windows\nSQL Admin Password for Prod DB ", "sunshine", ""],
        ["r9 env table row whose name is cut, after a row", EnvTable + "PATH                           C:\\Windows\nAzure SQL Admin Password for \u2026 ", Plain, ""],
        ["r9 env table row whose name is cut, a word, after a row", EnvTable + "PATH                           C:\\Windows\nAzure SQL Admin Password for \u2026 ", "sunshine", ""],
        ["r9 base64 inside a terminal title", "data \u001B]0;", Base64Of("password: " + Pw), "\u0007 end"],

        // DOP-108: Format-Table pads a name by its characters as written, before the readable copy folds or drops some.
        ["r10 env table row whose name holds a trademark sign", EnvTable + "Contoso\u2122 SQL Admin Password    ", "sunshine", ""],
        ["r10 env table row whose name holds a ligature", EnvTable + "Con\uFB01g SQL Admin Password       ", "sunshine", ""],
        ["r10 env table row whose name holds a zero-width space", EnvTable + "Azure SQL\u200B Admin Password      ", "sunshine", ""],
        ["r10 env table row whose name holds a soft hyphen", EnvTable + "Azure SQL Ad\u00ADmin Password      ", "sunshine", ""],
        ["r10 env table row whose name holds a decomposed letter", EnvTable + "Espan\u0303ol SQL Admin Password    ", "sunshine", ""],
        ["r10 env table under a coloured header", "\u001B[32;1mName                           Value\u001B[0m\n\u001B[32;1m----                           -----\u001B[0m\nAzure SQL Admin Password       ", "sunshine", ""],

        // DOP-108 round 1: an invisible character in the dashed rule, or in a name padded to its visible width.
        ["r11 env table under a rule led by a zero-width space", "Name                           Value\n\u200B----                           -----\nSQL_ADMIN_PASSWORD             ", Plain, ""],
        ["r11 env table under a rule led by a left-to-right mark", "Name                           Value\n\u200E----                           -----\nAPI_TOKEN                      ", Token, ""],
        ["r11 env table under a rule led by a soft hyphen", "Name                           Value\n\u00AD----                           -----\nAdmin Password                 ", "sunshine", ""],
        ["r11 env table under a rule whose dashes carry a combining mark", "Name                           Value\n----\u0301                           -----\nSQL_ADMIN_PASSWORD             ", Plain, ""],
        ["r11 env table under a zero-width space between the rule's dashes", "Name                           Value\n----                    \u200B       -----\nAdmin Password                 ", "sunshine", ""],
        ["r11 user and password table under a rule led by a zero-width space", "User      Password\n\u200B----      --------\nadmin     ", "sunshine", ""],
        ["r11 key name and value table under a rule led by a zero-width space", "KeyName    Permissions    Value\n\u200B---------  -------------  -----\nkey1       FULL           ", Token, ""],
        ["r11 env table row whose long name holds a zero-width space, padded to its visible width", EnvTable + "Azure SQL\u200B Admin Password       ", "sunshine", ""],
        ["r11 env table row whose long name starts with a zero-width space, padded to its visible width", EnvTable + "\u200BAzure SQL Admin Password       ", "sunshine", ""],

        // DOP-108 round 1: a row named by many words past a line with no blank, padded or cut to its column.
        ["r11 env table row named by four words past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nAzure SQL Admin Password       ", "sunshine", ""],
        ["r11 env table row named by four words past a bare word", EnvTable + "PATH                           C:\\Windows\nEMPTY\nAzure SQL Admin Password       ", "sunshine", ""],
        ["r11 env table row named by four words past a lone ellipsis", EnvTable + "PATH                           C:\\Windows\n\u2026\nAzure SQL Admin Password       ", "sunshine", ""],
        ["r11 env table row named by four words past a closing fence", "```\n" + EnvTable + "PATH                           C:\\Windows\n```\nAzure SQL Admin Password       ", "sunshine", ""],
        ["r11 env table row whose name is cut, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nAzure SQL Admin Password for \u2026 ", "sunshine", ""],
        ["r11 env table row whose name is cut, past a lone ellipsis", EnvTable + "PATH                           C:\\Windows\n\u2026\nAzure SQL Admin Password for \u2026 ", "sunshine", ""],
        ["r11 env table row whose name is cut, past a closing fence", "```\n" + EnvTable + "PATH                           C:\\Windows\n```\nAzure SQL Admin Password for \u2026 ", "sunshine", ""],

        // DOP-108 round 2: a cut name holding two invisible characters, padded to its visible width, past a line with no blank.
        ["r12 env table row whose cut name holds two zero-width spaces, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\n\u200B\u200BAzure SQL Admin Password for \u2026 ", "sunshine", ""],
        ["r12 env table row whose cut name holds two soft hyphens, past a closing fence", "```\n" + EnvTable + "PATH                           C:\\Windows\n```\n\u00AD\u00ADAzure SQL Admin Password for \u2026 ", "sunshine", ""],
        ["r12 env table row whose cut name holds two left-to-right marks, past a bare word", EnvTable + "PATH                           C:\\Windows\nEMPTY\n\u200E\u200EAzure SQL Admin Password for \u2026 ", "sunshine", ""],

        // DOP-113: past a line with no blank, a name of many words filling its column to the one blank Format-Table leaves.
        ["r11 env table row whose name fills its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nSQL Admin Password for Prod DB ", "sunshine", ""],
        ["r13 env table row whose name fills its column, past a bare word", EnvTable + "PATH                           C:\\Windows\nEMPTY\nSQL Admin Password for Prod DB ", "sunshine", ""],
        ["r13 env table row whose name fills its column, past a closing fence", "```\n" + EnvTable + "PATH                           C:\\Windows\n```\nSQL Admin Password for Prod DB ", "sunshine", ""],
        ["r13 env table row whose name fills its column, a token, past a lone ellipsis", EnvTable + "PATH                           C:\\Windows\n\u2026\nSQL Admin Password for Prod DB ", Token, ""],

        // DOP-113: a name holding an invisible character, padded by one or two blanks as written.
        ["r13 narrow env table row whose name holds a zero-width space, one blank before a word", NarrowEnvTable + "SQL Admin\u200B Password ", "sunshine", ""],
        ["r13 narrow env table row whose name holds a zero-width space, two blanks before a word", NarrowEnvTable + "DB Admin\u200B Password  ", "sunshine", ""],
        ["r13 narrow env table row whose underscored name holds a zero-width space, one blank before a word", NarrowEnvTable + "SQL_ADMIN\u200B_PASSWORD ", "sunshine", ""],
        ["r13 narrow env table row whose underscored name holds a zero-width space, two blanks before a word", NarrowEnvTable + "DB_ADMIN\u200B_PASSWORD  ", "sunshine", ""],
        ["r13 narrow env table row whose name holds a word joiner, one blank before a token", NarrowEnvTable + "SQL_ADMIN\u2060_PASSWORD ", Token, ""],
        ["r13 narrow env table row whose name holds a word joiner, two blanks before a token", NarrowEnvTable + "DB_ADMIN\u2060_PASSWORD  ", Token, ""],
        ["r13 narrow env table row whose name holds a soft hyphen, one blank before a word", NarrowEnvTable + "SQL Admin Pass\u00ADword ", "sunshine", ""],
        ["r13 narrow env table row whose name holds a zero-width space, past a line of dots", NarrowEnvTable + "PATH                C:\\Windows\n...\nSQL Admin\u200B Password ", "sunshine", ""],

        // DOP-113 round 1: a name led by an abbreviation that spells a sentence word, or by a sentence word in title case.
        ["r14 env table row whose name starts with ES and fills its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nES Cluster Admin Password Prod ", "sunshine", ""],
        ["r14 env table row whose name starts with MI and fills its column, past a bare word", EnvTable + "PATH                           C:\\Windows\nEMPTY\nMI SQL Admin Password For Prod ", "sunshine", ""],
        ["r14 env table row whose name starts with My and fills its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nMy SQL Admin Password For Prod ", "sunshine", ""],
        ["r14 env table row whose name starts with DO and fills its column, past a closing fence", "```\n" + EnvTable + "PATH                           C:\\Windows\n```\nDO Droplet Admin Password Prod ", "sunshine", ""],
        ["r14 narrow env table row whose name starts with ES and holds a zero-width space, two blanks before a word", NarrowEnvTable + "ES Admin\u200B Password  ", "sunshine", ""],
        ["r13 env table row whose name holds an article and fills its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nThe SQL Admin Password for DBs ", "sunshine", ""],
        ["r13 narrow env table row whose name holds a zero-width space and an article, one blank before a word", NarrowEnvTable + "The Admin\u200B Password ", "sunshine", ""],

        // DOP-114: a real password column beside one named for a password's state, and the shapes the noise fixes sit next to.
        ["r16 csv with a password column", "name,password,owner\nsql-prod,", Plain, ",team-data"],
        ["r16 csv with a password column holding a word", "name,password\nsql-prod,", "sunshine", ""],
        ["r16 csv with a password column beside one named for its last change", "name,password_last_changed,password\nsql-prod,2026-11-02,", Plain, ""],
        ["r16 csv with a password column holding a word beside one named for its last change", "name,password_last_changed,password\nsql-prod,2026-11-02,", "sunshine", ""],
        ["r16 csv with a db_password column holding a word", "user,db_password\nadmin,", "sunshine", ""],
        ["r16 csv of names and values naming db_password, holding a word", "name,value\ndb_password,", "sunshine", ""],
        ["r16 csv of names and values naming db_password, holding a password", "name,value\ndb_password,", Plain, ""],
        ["r16 pass label before a passphrase", "pass: ", "correct horse " + "battery 42 staple", ""],
        ["r16 password label before a passphrase led by a number", "password: ", "42 correct horse " + "battery staple", ""],
        ["r16 pass label before a pin", "pass: ", "4821", ""],
        ["r16 token named in a sentence before a quoted token", "The token the build agent uses is `", Token, "`"],
        ["r16 password changed for an account, in a sentence", "the password changed for the sa account to ", Plain, ""],
        ["r16 password reset for a user, then a label", "Password reset for admin: ", Plain, ""],
        ["r16 shell variable named key before a token", "$key ", Token, ""],
        ["r16 key vault read printing the value with a switch set to true", "Get-AzKeyVaultSecret -VaultName kv -Name db -AsPlainText:$true\n", Plain, ""],
        ["r16 csv with a password column named with a qualifier in brackets", "name,password (prod)\nsql-prod,", Plain, ""],
        ["r16 html table after a placeholder assignment", "db_password = <sensitive>\n<tr><th>Password</th><td>", Plain, "</td></tr>"],
        ["r16 password label before a value in a code tag", "Password: <code>", Plain, "</code>"],
        ["r16 client secret named in a sentence, quoted with a blank", "the client secret is '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r16 api key named in a sentence, double-quoted with a blank", "the api key is \"", "Ab1!Cd2@ " + "Ef3#Gh4$Ij5%", "\""],
        ["r16 shared secret named in a sentence, a quoted passphrase", "the shared secret is '", "correct horse " + "42 battery", "'"],
        ["r16 secret named in a sentence, a double-quoted passphrase", "the secret is \"", "blue ocean " + "7 tango", "\""],
        ["r16 token named in a sentence, two words in backticks", "the token is `", "abcd1234 " + "efgh5678", "`"],
        ["r16 token value named in a sentence, a quoted value with a word after it", "the token value is '", "Xk9mP2vLq7 " + "tail", "'"],
        ["r16 secret for an environment named in a sentence, a quoted passphrase", "the secret for prod is '", "correct horse " + "42 battery", "'"],
        ["r16 api key for an agent named in a sentence, quoted with a blank", "the api key for the build agent is '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r16 token we use named in a sentence, two words in backticks", "the token we use is `", "abcd1234 " + "efgh5678", "`"],
        ["r16 secret on a host named in a sentence, a double-quoted passphrase", "the secret on the vpn was \"", "blue ocean " + "7 tango", "\""],
        ["r16 secret then a noun in a sentence, a quoted passphrase", "the secret rotation job for prod is '", "correct horse " + "42 battery", "'"],
        ["r16 api key then a noun in a sentence, quoted with a blank", "the api key prod value is '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r16 secret then a noun in a sentence, a quoted passphrase after a verb", "the secret staging uses is '", "correct horse " + "42 battery", "'"],

        // DOP-114 round 1: a word after the keyword that is not a prose word (a name, an adverb, a Spanish adjective) still names the secret.
        ["r17 client secret then a name in a sentence, quoted with a blank", "the client secret Sebs gave me is '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r17 shared secret then an adverb in a sentence, a quoted passphrase", "the shared secret currently is '", "correct horse " + "42 battery", "'"],
        ["r17 secret itself in a sentence, a double-quoted passphrase", "the secret itself is \"", "blue ocean " + "7 tango", "\""],
        ["r17 api key below in a sentence, double-quoted with a blank", "the api key below is \"", "Ab1!Cd2@ " + "Ef3#Gh4$Ij5%", "\""],
        ["r17 spanish token then an adjective, quoted with a blank", "el token nuevo es '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r17 spanish credential then an adjective, a quoted user and password", "la credencial nueva es '", "admin " + "Xk9!mP2vLq", "'"],
        ["r17 spanish credentials then an adjective, a double-quoted user and password", "las credenciales temporales son \"", "svc-deploy " + "Xk9!mP2vLq", "\""],
        ["r17 spanish llave then an adjective, quoted with a blank", "la llave maestra es '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r17 spanish secret then an adjective, a quoted passphrase", "el secret actual es '", "correct horse " + "42 battery", "'"],
        ["r17 credentials then a name in a sentence, a quoted user and password", "the credentials Juan sent are '", "admin " + "Xk9!mP2vLq", "'"],
        ["r17 credential then an adverb in a sentence, a quoted user, slash and password", "the new credential today is '", "admin / " + "Xk9!mP2vLq", "'"],
        ["r17 shared secret then an adverb in a sentence, a quoted passphrase", "the vpn shared secret again is '", "correct horse " + "42 battery", "'"],
        ["r17 secret then a spanish adverb, a quoted passphrase", "the secret ahora es '", "correct horse " + "42 battery", "'"],
        ["r17 token then a name and an adverb in a sentence, double-quoted with a blank", "the token Sebs generated yesterday is \"", "Ab1!Cd2@ " + "Ef3#Gh4$Ij5%", "\""],
        ["r17 credentials then a name and a phrasal verb, a quoted user and password", "the SQL credentials Juan set up are '", "sa " + "Xk9!mP2vLq", "'"],
        ["r17 credentials for an environment in a sentence, a quoted user and password", "the admin credentials for prod are '", "admin " + "Xk9!mP2vLq", "'"],
        ["r17 credentials then a team in a sentence, a double-quoted user and password", "the deploy credentials Ops shared are \"", "svc-deploy " + "Xk9!mP2vLq", "\""],
        ["r17 spanish credentials then an adjective, a quoted user and password", "las credenciales nuevas son '", "sa " + "Xk9!mP2vLq", "'"],
        ["r17 spanish token then a participle, double-quoted with a blank", "el token generado es \"", "Ab1!Cd2@ " + "Ef3#Gh4$Ij5%", "\""],
        ["r17 token value then a name in a sentence, quoted with a blank", "the token value Sebs sent is '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r17 secret phrase in a sentence, a quoted passphrase", "the secret phrase is '", "correct horse " + "42 battery", "'"],
        ["r17 creds then a name in a sentence, a quoted user and password", "the creds Juan sent are '", "admin " + "Xk9!mP2vLq", "'"],
        ["r17 credentials in a sentence, a user and password in backticks", "the credentials are `", "admin " + "Xk9!mP2vLq", "`"],
        ["r17 credentials then a name in a sentence, a quoted user, colon and password", "the credentials Juan sent are '", "admin:" + "Xk9!mP2vLq", "'"],
        ["r17 credentials then a name and a phrasal verb, a double-quoted user, slash and password", "the SQL credentials Juan set up are \"", "sa / " + "Xk9!mP2vLq", "\""],
        ["r17 credentials then a name and a phrasal verb, a user and password in backticks", "the SQL credentials Juan set up are `", "sa " + "Xk9!mP2vLq", "`"],
        ["r17 spanish token then an adjective, a quoted passphrase", "el token nuevo es '", "correct horse " + "42 battery", "'"],
        ["r17 spanish shared secret, a quoted passphrase", "el secreto compartido es '", "correct horse " + "42 battery", "'"],
        ["r17 spanish secret then an adjective, a double-quoted passphrase", "el secret actual es \"", "blue ocean " + "7 tango", "\""],
        ["r17 spanish api key then an adjective, quoted with a blank", "la api key productiva es '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r17 api key then an adverb in a sentence, quoted with a blank", "the api key currently is '", "Ab1!Cd2@ " + "Ef3#Gh4$", "'"],
        ["r17 secret below in a sentence, a quoted passphrase", "the secret below is '", "correct horse " + "42 battery", "'"],
        ["r17 client secret itself in a sentence, a double-quoted passphrase", "the client secret itself is \"", "blue ocean " + "7 tango", "\""],
        ["r17 secret then a time word in a sentence, a quoted passphrase", "the secret today is '", "correct horse " + "42 battery", "'"],
        ["r17 secret then an environment in a sentence, a quoted passphrase", "the secret prod is '", "correct horse " + "42 battery", "'"],
        ["r17 token then a pronoun and a verb in a sentence, two words in backticks", "the token everyone uses is `", "abcd1234 " + "efgh5678", "`"],
        ["r17 secret then spanish de and an environment, a quoted passphrase", "the secret de prod es '", "correct horse " + "42 battery", "'"],

        // A tag opening the line after a label is markup around the value, not Terraform's placeholder.
        ["r17 label then a code tag, the value on the next line", "Admin password: <code>\n", "Xk9mP2vLq" + "7!", "</code>"],
        ["r17 client secret label then a code tag, the value on the next line", "Client secret: <code>\n", "Ab1Cd2Ef3Gh4Ij5" + "Kl6Mn7Op8Qr9", "</code>"],
        ["r17 password label then a code tag, a word on the next line", "Password: <code>\n", "sunshine", "</code>"],
        ["r17 password label then a strong tag, the value on the next line", "Password: <strong>\n", "Xk9mP2vLq" + "7!", "</strong>"],
        ["r17 password label then a cell tag with no blank, the value on the next line", "Password:<td>\n", "Xk9mP2vLq" + "7!", "</td>"],
        ["r17 env assignment then a code tag, the value on the next line", "DB_PASSWORD=<code>\n", "Xk9mP2vLq" + "7!", "</code>"],

        // A label line naming a password's state and then a password.
        ["r17 label line naming when a pwd was last set, then a password", "pwd_last_set yesterday; admin password\n", "Xk9!mP2vLq", ""],
        ["r17 label line naming a password's last change, then a new password", "password_last_changed and the new password\n", "Xk9!mP2vLq", ""],

        // "pass" as a verb is a lower-case word after a word that passes ("tests pass:"); a name holding pass is still a label.
        ["r17 camel-case pass label before a passphrase led by a number", "dbPass: ", "42 correct horse " + "battery", ""],
        ["r17 upper-case pass label before a passphrase led by a number", "DB_PASS: ", "42 correct horse " + "battery", ""],
        ["r17 snake-case pass label before a passphrase led by a number", "db_pass: ", "42 correct horse " + "battery", ""],
        ["r17 pass assignment before a passphrase led by a number", "pass = ", "3 blue ocean " + "tango", ""],
        ["r17 pass label at the start of a line before a passphrase led by a number", "pass: ", "2 correct horse " + "battery", ""],
        ["r17 pass label at the start of a line before a passphrase led by a year", "pass: ", "2024 summer sale " + "tango", ""],
        ["r17 pass label after a word before a passphrase led by a year", "wifi pass: ", "2024 summer sale " + "tango", ""],

        // A header cell with an open bracket after a blank is a note, not a call's arguments.
        ["r17 markdown header whose last cell leaves a bracket open", "Name | Password | Notes (see below\n--- | --- | ---\nsql | ", "Xk9mP2vLq" + "7!", " | x"],
        ["r17 tab-separated header whose last cell leaves a bracket open", "Name\tPassword\tNotes (see below\nsql\t", "Xk9mP2vLq" + "7!", "\tx"],
        ["r17 semicolon-separated header whose last cell leaves a bracket open", "Name;Password;Notes (see below\nsql;", "Xk9mP2vLq" + "7!", ";x"],
        ["r17 semicolon-separated header whose last cell ends in an open bracket, a word in the password column", "name;password;remarks (\nsql;", "sunshine", ";x"],
        // A token after "key" or "token" that starts like a drive path is still a token.
        ["r17 key before a token led by a drive letter", "key ", "C:/Xk9mP2vLq7" + "AbCdEfGh123456", ""],
        ["r17 token before a token led by a lower-case drive letter", "token ", "a:/Ab1Cd2Ef3Gh4" + "Ij5Kl6Mn7Op8Qr9", ""],
        ["r17 token before a token led by a drive letter, mixed case", "token ", "C:/Xk9mP2vLq7" + "Rt5Wz8Yb3NcQ", ""],
        ["r17 key before a token led by the letter D and a colon", "key ", "D:/Xk9mP2vLq7" + "Rt5Wz8Yb3NcQ", ""],
        ["r17 kubectl literal under any name, a token led by a drive letter", "kubectl create secret generic x --from-literal=CONN=", "C:/Xk9mP2vLq7" + "Rt5Wz8Yb3NcQ", ""],

        // DOP-114 round 2: a later password word after punctuation still names the password on a label line.
        ["r18 label line naming when a pwd was last set, then a password after a comma", "pwd_last_set,password\n", "Xk9!mP2vLq", ""],
        ["r18 label line naming a password's last change, then a password after a semicolon", "password_last_changed;password\n", "Xk9!mP2vLq", ""],
        ["r18 label line naming a password's last change, then a password in brackets", "password_last_changed (password)\n", "Xk9!mP2vLq", ""],
        ["r18 label line naming when a pwd was last set, then a password in backticks", "pwd_last_set yesterday; `password`\n", "Xk9!mP2vLq", ""],
        ["r18 label line holding a json array of names, then a password", "[\"pwd_last_set\", \"password\"]\n", "Xk9!mP2vLq", ""],
        ["r18 label line holding json names, then a password", "\"pwd_last_set\": 1, \"password\"\n", "Xk9!mP2vLq", ""],

        // An indented "pass:" or one with its value on the next line is a label, not the verb.
        ["r18 indented pass label before a passphrase led by a number", "  pass: ", "42 correct horse " + "battery", ""],
        ["r18 yaml list item pass label before a passphrase led by a number", "- pass: ", "7 blue ocean " + "tango", ""],
        ["r18 tab-indented pass label before a passphrase led by a number", "\tpass: ", "42 correct horse " + "battery", ""],
        ["r18 pass label after a word, a passphrase led by a number on the next line", "wifi pass:\n", "42 correct horse " + "battery", ""],

        // A column name holding a closed bracket is a column, not a call.
        ["r18 markdown header with a column of owners", "| Name | Owner(s) | Password |\n|---|---|---|\n| sql | team | ", "Xk9mP2vLq" + "7!", " |"],
        ["r18 tab-separated header with a column of owners", "Name\tOwner(s)\tPassword\nsql\tteam\t", "Xk9mP2vLq" + "7!", ""],
        ["r18 semicolon-separated header with a column of owners, a word in the password column", "Name;Owner(s);Password\nsql;team;", "sunshine", ""],
        ["r18 csv header with a column of owners, a word in the password column", "Name,Owner(s),Password\nsql,team,", "sunshine", ""],
        ["r18 fixed-width header with a creation time in UTC", "Name    Created(UTC)  Password\n----    ------------  --------\nsql     2026-11-02    ", "Xk9mP2vLq" + "7!", ""],
        ["r18 a value in a code tag on the line after a sensitive placeholder", "password = <sensitive>\n<code>", "Xk9!mP2vLq" + "7", "</code>"],
        ["r18 a value in a cell tag on the line after a sensitive placeholder", "password = <sensitive>\n<td>", "Xk9!mP2vLq" + "7", "</td>"],

        // DOP-124: an ordered-list marker before "pass:" is not a word the verb follows.
        ["r19 numbered list item pass label before a passphrase led by a number", "1. pass: ", "42 correct horse " + "battery", ""],
        ["r19 second numbered list item pass label before a passphrase led by a number", "2. pass: ", "7 blue ocean " + "tango", ""],
        ["r19 lettered list item pass label before a passphrase led by a number", "a) pass: ", "42 correct horse " + "battery", ""],
        ["r19 roman numeral list item pass label before a passphrase led by a number", "iv. pass: ", "42 correct horse " + "battery", ""],
        ["r19 hash-numbered list item pass label before a passphrase led by a number", "#1 pass: ", "42 correct horse " + "battery", ""],

        // "pass:" after a word that is not a subject that passes is a label.
        ["r19 pass label after a login pair before a passphrase led by a number", "login: admin pass: ", "7 blue ocean " + "tango", ""],
        ["r19 pass label after an ssid assignment before a passphrase led by a number", "ssid=home pass: ", "42 correct horse " + "battery", ""],
        ["r19 pass label after a word before a passphrase led by a number", "wifi pass: ", "42 correct horse " + "battery", ""],
        ["r19 pass label after a word, no blank before a passphrase led by a number", "wifi pass:", "42 correct horse " + "battery", ""],

        // A value in a tag under Terraform's placeholder is still read as the placeholder's value.
        ["r19 a value in a bold tag on the line after a sensitive placeholder", "password = <sensitive>\n<b>", "Xk9!mP2vLq" + "7", "</b>"],
        ["r19 a value in a span on the line after a sensitive placeholder", "password = <sensitive>\n<span>", "Xk9!mP2vLq" + "7", "</span>"],
        ["r19 a value in a pre tag on the line after a sensitive placeholder", "password = <sensitive>\n<pre>", "Xk9!mP2vLq" + "7", "</pre>"],
        ["r19 a value in a code tag on the line after a db_password placeholder", "db_password = <sensitive>\n<code>", "Xk9!mP2vLq" + "7", "</code>"],

        // A label line naming a password's state, then a password word joined to a name.
        ["r19 label line naming when a pwd was last set, then a kebab-case password name", "pwd_last_set yesterday; db-password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming when a pwd was last set, then a snake-case password name", "pwd_last_set yesterday; db_password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming when a pwd was last set, then a dotted password name", "pwd_last_set yesterday; admin.password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming when a pwd was last set, then a password path", "pwd_last_set yesterday; secrets/password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming when a pwd was last set, then an upper-case password name", "pwd_last_set yesterday; ADMIN_PASSWORD\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming when a pwd was last set, then a new password name", "pwd_last_set yesterday; new-password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming when a pwd was last set, then a password led by a digit", "pwd_last_set yesterday; 1password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming a password's last change, then a kebab-case password name", "password_last_changed and db-password\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming a password's last change, then an upper-case password name", "password_last_changed and ADMIN_PASSWORD\n", "Xk9!mP2vLq", ""],
        ["r19 label line naming a password's last change, then a password path", "password_last_changed and secrets/password\n", "Xk9!mP2vLq", ""],

        // DOP-124 round 1: Terraform's placeholder is read as a tag like any other, so the tagged value joins its assignment.
        ["r20 a tagged value after a sensitive placeholder, then another placeholder", "password = <sensitive>\n<code>", "Xk9!mP2vLq" + "7", "</code>\nstorage_key = <sensitive>"],
        ["r20 a value in a cell after a sensitive placeholder, then another cell", "password = <sensitive>\n<td>", "Xk9!mP2vLq" + "7", "</td><td>prod</td>"],
        ["r20 a tagged value after a sensitive placeholder, then words", "password = <sensitive>\n<code>", "Xk9!mP2vLq" + "7", "</code> rotated today"],
        ["r20 a value in a paragraph after a sensitive placeholder, then words", "password = <sensitive>\n<p>", "Xk9!mP2vLq" + "7", " is the value</p>"],
        ["r20 a storage key in a tag after a sensitive placeholder", "storage_key = <sensitive>\n<code>", "Xk9mP2vLq7AbCdEf" + "12345ZzQwErTy", "</code>"],
        ["r20 a hexadecimal key1 in a tag after a sensitive placeholder", "key1 = <sensitive>\n<code>", "0123456789abcdef" + "0123456789abcdef", "</code>"],
        ["r20 a function key in a cell after a sensitive placeholder", "functionKey = <sensitive>\n<td>", "Xk9mP2vLq7AbCdEf" + "12345ZzQwErTy", "</td>"],
        ["r20 a hexadecimal subscription key in a bold tag after a sensitive placeholder", "subscription_key = <sensitive>\n<b>", "0123456789abcdef" + "0123456789abcdef", "</b>"],
        ["r20 a host key in a tag after a sensitive placeholder", "host_key = <sensitive>\n<code>", "Xk9mP2vLq7AbCdEf" + "12345ZzQwErTy", "</code>"],
        ["r20 an 88-character base64 storage key in a tag after a sensitive placeholder", "storage_key = <sensitive>\n<code>", "Zm9vYmFyYmF6cXV4Zm9vYmFyYmF6cXV4Zm9vYmFyYmF6cXV4" + "Zm9vYmFyYmF6cXV4Zm9vYmFyYmF6cXV4Zm9vYmFyYmF6cXV4Zm9vYmE9==", "</code>"],

        // A name suffix counts only as a whole segment: "tomcat" does not end in "at", nor "druid" in "id".
        ["r20 label line naming a password for tomcat", "password_for_tomcat\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming an upper-case tomcat password", "PASSWORD_TOMCAT\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a druid password", "password_druid\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a squid password in camel case", "passwordSquid\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password for david", "password_for_david\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a wifi password for an ssid", "wifi_password_for_ssid\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming an android pwd", "pwd_android\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a sandbox environment password", "password_sandbox_env\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password for corporate", "password_for_corporate\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a service account password", "password_svc_account\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming an account password", "password_account\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a service account pwd joined", "pwd_serviceaccount\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a storage password", "password_storage\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a keystore password", "password_keystore\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a madrid password", "password-madrid\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming an sa account password in a sentence", "sql password_sa_account below\n", "Xk9!mP2vLq", ""],
        ["r20 upper-case druid password assignment", "PASSWORD_DRUID=", "Xk9!mP2vLq" + "7", ""],
        ["r20 heritage password assignment", "db_password_heritage = ", "Xk9!mP2vLq" + "7", ""],

        // A name naming when the password was set, changed or rotated, in any segment, is a state.
        ["r20 label line naming a password's last change time in camel case, then a password name", "passwordLastChangedAt, db-password\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password's last change time, then a password name", "password_last_changed_at; db-password\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming when a pwd was set and the date, then a password name", "pwd_set_at 2026-01-01; db-password\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password's update time, then an upper-case password name", "password_updated_at, ADMIN_PASSWORD\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password's change time in camel case, then a password name", "passwordChangedAt db-password\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password's rotation time, then a password name", "password_rotated_at; db-password\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming when a pwd was last set in camel case, then a password path", "pwdLastSetAt; secrets/password\n", "Xk9!mP2vLq", ""],
        ["r20 label line naming a password's last rotation, then a password name", "password_last_rotation; db-password\n", "Xk9!mP2vLq", ""],

        // A pronoun before "pass:" may name who holds the password.
        ["r20 pass label after both, a passphrase led by a number", "root and admin, both pass: ", "7 blue ocean " + "tango", ""],
        ["r20 pass label after all, a passphrase led by a number", "all pass: ", "7 blue ocean " + "tango", ""],
        ["r20 pass label after they, a passphrase led by a number", "they pass: ", "42 correct horse " + "battery", ""],

        // DOP-124 round 2: only the word straight after the password word, or "last" and the word after it, names a state.
        ["r21 label line naming a password for a date service in camel case", "passwordForDateService\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a time machine password in camel case", "passwordTimeMachine\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for a time machine", "password_for_time_machine\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a second time machine password", "password2_time_machine\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a version 2 time password", "password_v2_time\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for an age check", "password_for_age_check\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a pwd for an age database in kebab case", "pwd-for-age-db\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an upper-case pwd for a used database", "PWD_FOR_USED_DB\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for a used cars database", "password_for_used_cars_db\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for a ttl cache", "password_for_ttl_cache\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for a password reset tool", "password_for_password_reset_tool\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for a reset page", "password_for_reset_page\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for a reset page, a blank line between", "password_for_reset_page\n\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an upper-case password set for prod", "PASSWORD_SET_PROD\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming password set 2", "password_set_2\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password to set up", "password_set_up\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password set in pascal case", "PasswordSet\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an admin password set", "admin_password_set\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a contraseña set for prod in camel case", "contraseñaSetProd\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an updated database password", "db_password_updated\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an updated database password in camel case", "dbPasswordUpdated\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a modified password", "password_modified\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a rotated password", "password_rotated\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an age check password in camel case", "passwordAgeCheck\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a set password", "password_set\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an updated pwd", "pwd_updated\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming an updated contraseña in camel case", "contraseñaUpdated\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a clave set for prod", "clave_set_prod\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a pass for an age database", "pass_for_age_db\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a password for set up in camel case", "passwordForSetUp\n", "Xk9!mP2vLq", ""],
        ["r21 label line naming a rotated password, a code fence between", "password_rotated\n```\n", "Xk9!mP2vLq", ""],

        // A header cell naming a password keeps its column though it opens a paren it does not close.
        ["r21 markdown table whose password header opens a paren", "| user | password(prod |\n|---|---|\n| admin | ", "Xk9!mP2vLq", " |"],
        ["r21 markdown table whose third header, a password, opens a paren", "| user | host | password(prod |\n|---|---|---|\n| admin | db1 | ", "Xk9!mP2vLq", " |"],
        ["r21 tab-separated table whose password header opens a paren", "user\tpassword(prod\nadmin\t", "Xk9!mP2vLq", ""],
    ];

    // Technical lines the scanner does not catch yet, listed in docs/23 §9 "Known gaps". A row moves to Rows when its gap is
    // closed; it is never deleted.
    public static IEnumerable<object[]> KnownGaps =>
    [
        ["gap-pgpass: r5 pgpass", "db.fake.invalid:5432:app:admin:", Plain, ""],
        ["gap-sasl-passwd: r5 postfix sasl", "[smtp.fake.invalid]:587 user@fake.invalid:", Plain, ""],
        ["gap-passwords-array-as-text: r7 a single word in an array named passwords, as text", "{\"passwords\":[\"", "sunshine", "\"]}"],
        ["gap-empty-type-column: r10 name, type and value table with an empty type", "Name                           Type   Value\n----                           ----   -----\nAzure SQL Admin Password              ", "sunshine", ""],
        ["gap-name-two-blanks-short: r13 env table row whose name is two blanks short of its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nAzure SQL Admin Password Prod  ", "sunshine", ""],
        ["gap-lower-case-name-fills-column: r13 env table row whose lower-case name fills its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nsql admin password for prod db ", "sunshine", ""],
        ["gap-article-in-name: r14 env table row whose name holds a lower-case article and fills its column, past a line of dots", EnvTable + "PATH                           C:\\Windows\n...\nSQL Admin Password for the DBs ", "sunshine", ""],
        ["gap-invisible-and-article: r14 narrow env table row whose name holds a zero-width space and a lower-case article, one blank before a word", NarrowEnvTable + "the Admin\u200B Password ", "sunshine", ""],
        ["gap-invisible-in-kebab-name: r15 narrow env table row whose kebab-case name holds a zero-width space, two blanks before a word", NarrowEnvTable + "db-admin\u200B-password  ", "sunshine", ""],
        ["gap-tests-pass-count: r19 pass label after a word that passes, a passphrase led by a number", "tests pass: ", "7 blue ocean " + "tango", ""],
        ["gap-state-name-above-token: r21 a token alone under a name for when a password was last set", "pwd_last_set\n", "Xk9!mP2vLq", ""],
    ];

    [TestMethod]
    [DynamicData(nameof(Rows))]
    public void EveryEvasionIsCaughtWholly(string label, string before, string secret, string after)
    {
        var scan = Scanner().Scan(before + secret + after);

        Assert.IsTrue(Covers(scan, before, secret), $"{label}: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    [DynamicData(nameof(KnownGaps))]
    public void EachKnownGapIsStillOpen(string label, string before, string secret, string after)
    {
        var scan = Scanner().Scan(before + secret + after);

        Assert.IsFalse(Covers(scan, before, secret), $"{label} is caught now: move it to Rows and out of docs/23 §9 \"Known gaps\".");
    }

    private static bool Covers(SecretScan scan, string before, string secret) =>
        scan.Hits.Any(hit => hit.Kind is not (SecretKind.ScanIncomplete or SecretKind.CanarySearchIncomplete)
            && hit.Start <= before.Length && hit.Start + hit.Length >= before.Length + secret.Length);

    [TestMethod]
    public void TheCorpusHasEveryRow()
    {
        Assert.IsGreaterThanOrEqualTo(831, Rows.Count(), string.Create(CultureInfo.InvariantCulture, $"rows: {Rows.Count()}"));
    }

    [TestMethod]
    public void TheKnownGapsAreTheOnesDocs23Lists()
    {
        var rows = KnownGaps.Select(row => RowId((string)row[0])).Order(StringComparer.Ordinal);

        var listed = Docs23Ids("Known gaps", "gap-").Order(StringComparer.Ordinal);

        Assert.AreEqual(string.Join(", ", listed), string.Join(", ", rows));
    }

    internal static string RowId(string label) => label[..label.IndexOf(':', StringComparison.Ordinal)];

    // Each row's id, in backticks, under its bullet of a docs/23 §9 list.
    internal static IEnumerable<string> Docs23Ids(string list, string prefix)
    {
        var doc = File.ReadAllText(Path.Combine(Blueprints.BlueprintFiles.RepositoryRoot(), "docs", "23-agent-chat-design.md")).ReplaceLineEndings("\n");
        var start = doc.IndexOf($"\n- **{list}.**", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"docs/23 has no \"{list}\" list");
        var ends = new[] { doc.IndexOf("\n- **", start + 1, StringComparison.Ordinal), doc.IndexOf("\n\n", start, StringComparison.Ordinal), doc.Length };
        var section = doc[start..ends.Where(end => end > start).Min()];
        return Regex.Matches(section, "`(" + Regex.Escape(prefix) + "[a-z0-9-]+)`").Select(match => match.Groups[1].Value);
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());

    // A real PKCS#12 bundle, as .NET exports one, made fresh for each run.
    private static string Pkcs12()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=fake.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(1));
        return Convert.ToBase64String(certificate.Export(X509ContentType.Pfx));
    }

    private static string Guid(string seed) =>
        string.Join('-', Chars(Hex, 8, seed + "1"), Chars(Hex, 4, seed + "2"), Chars(Hex, 4, seed + "3"), Chars(Hex, 4, seed + "4"), Chars(Hex, 12, seed + "5"));

    private static string RecoveryCodes() =>
        string.Join('\n', Enumerable.Range(0, 4).Select(line => Chars(LowerBase32, 4, $"code{line}a") + "-" + Chars(LowerBase32, 4, $"code{line}b")));
}
