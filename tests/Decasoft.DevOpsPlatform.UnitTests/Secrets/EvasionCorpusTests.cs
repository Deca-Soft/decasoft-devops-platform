using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Security.Utilities;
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
        ["r3 passphrase after is", "the wifi password is ", "correct horse battery staple", ""],
        ["r3 passphrase after es", "la clave es ", "caballo correcto bateria grapa", ""],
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
        Assert.IsGreaterThanOrEqualTo(226, Rows.Count(), string.Create(CultureInfo.InvariantCulture, $"rows: {Rows.Count()}"));
    }

    private static SecretScanner Scanner() => new(CanarySet.None, new FakeTimeProvider());

    private static string Guid(string seed) =>
        string.Join('-', Chars(Hex, 8, seed + "1"), Chars(Hex, 4, seed + "2"), Chars(Hex, 4, seed + "3"), Chars(Hex, 4, seed + "4"), Chars(Hex, 12, seed + "5"));

    private static string RecoveryCodes() =>
        string.Join('\n', Enumerable.Range(0, 4).Select(line => Chars(LowerBase32, 4, $"code{line}a") + "-" + Chars(LowerBase32, 4, $"code{line}b")));
}
