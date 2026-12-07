using System.Buffers;
using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

public sealed partial class SecretScanner
{
    private const int MinimumPasswordLength = 6;
    private const int MinimumSingleClassPasswordLength = 12;
    private const int MinimumWordPasswordLength = 4;
    private const double MinimumPasswordEntropy = 2.0;
    private const double MinimumSingleClassPasswordEntropy = 3.0;
    private const int MinimumSecretLength = 8;
    private const double MinimumSecretEntropy = 2.5;
    private const int MinimumStrongLength = 16;
    private const double MinimumStrongEntropy = 3.5;
    private const int MinimumSqlPasswordLength = 3;
    private const int TerraformPathReach = 2048;
    private const int MostTableRows = 1000;
    private const int MostArguments = 64;
    private const int LongestArgument = 512;
    private const int LegacyPatLength = 52;
    private const int MostLaterVerbs = 8;
    private const int LongestVerbChain = 160;
    private const int LongestKeywordAndSuffix = 48;
    private const int JwkReach = 2048;
    private const int MostLabelWords = 10;
    private const int MostWordsBeforeKeyword = 7;
    private const int ContraContext = 32;
    private const int LongestStrictToken = 64;
    private const int MostTsvKeyLines = 4;
    private const int MinimumTsvKeyLength = 16;
    private const int MostLinesBeforeValue = 3;
    private const int MinimumTitleWordPassword = 5;
    private const int MostColumnNameWords = 3;
    private const int MostSpacesInProse = 2;
    private const int LongestShortNameWord = 3;
    private const int MinimumMachineTokenLength = 20;
    private const int WorkPerClockReading = 256;
    private const int CharactersPerWork = 256;
    private const int AtlasTokenIdLength = 14;
    private const int AccountKeyBodyLength = 86;
    private const int LinesBeforeContra = 3;
    private const int LinesBeforeCredentialFile = 3;
    private const int MinimumHexKeyLength = 32;
    private const int LongestHashFieldName = 32;
    private const int MostInsertedRows = 256;
    private const int MaximumUserNameLength = 64;
    private const int MinimumLongApiKeyLength = 52;
    private const int LongestInsertedRow = 4096;
    private const int LinesAfterRewrittenKeyword = 3;

    private static readonly string[] KeywordStems =
        ["pass", "pw", "psw", "secret", "token", "key", "cred", "clave", "contrase", "llave", "pat", "totp", "seed"];

    /// <summary>Where each keyword of <see cref="KeywordAssignment"/> can start: the pattern is tried there and nowhere else.</summary>
    private static readonly string[] KeywordStarts =
    [
        "pass", "pw", "psw", "secret", "token", "api", "access", "private", "account", "primary", "secondary", "master", "cred",
        "clave", "contrase", "llave", "sas", "service", "validation", "decryption", "setup", "totp", "pat", "key",
    ];

    private static readonly string[] VendorTokenPrefixes =
    [
        "xox", "sg.", "sk_live_", "sk_test_", "rk_live_", "rk_test_", "atatt3", "glpat-", "hvs.", "hf_", "glsa_", "pmak-", "sk-", "pypi-",
        "dckr_pat_", "aiza",
    ];

    private static readonly string[] VendorPrefixes =
    [
        "squ_", "sqp_", "sqa_", "akcp", "api-", "pul-", "gocspx-", "ya29.", "1//0", "xapp-", "bkua_", "ccipat_", "atbb", "dp.", "hrku-",
        "shpat_", "shpca_", "shppa_", "shpss_", "key-", "dop_v1_", "doo_v1_", "dor_v1_", "lin_", "secret_", "ntn_", "nrak-", "nrii-",
        "nraa-", "sntry", "gsk_", "rubygems_", "age-secret-key-", "sq0csp-", "eaaa", "glrt-", "gldt-", "glptt-", "glcbt-", "gr1348941",
        "whsec_", "tskey-", "dt0c01.", "flyv1", "nfp_", "sbp_", "pscale_", "rnd_", "cfpat-", "figd_", "pat", "xkeysib-", "cmvmdgtuojaxoj",
        "st.", "ops_eyj", "sk.eyj", "aaaa", "sdk-",
    ];

    private static readonly string[] ToolNames =
    [
        "plink", "pscp", "psftp", "lftp", "sqlplus", "expdp", "impdp", "rman", "exp", "imp", "requirepass", "masterauth", "auth",
        "openssl", "winrs", "rar", "winrar", "unrar", "rabbitmqctl", "ssh-keygen", "send", "curl", "gh", "nuget", "npm", "yarn",
        "pnpm", "--oauth2-bearer", "mc", "ngrok",
    ];

    // Each detector runs only when the text holds one of its words (one from each list): an ordinary text skips most of them.
    private static readonly Detector[] Detectors =
    [
        Rule(SecretKind.PrivateKey, PrivateKeyBlock, Whole, [["-----begin", "putty-user-key", "begin ssh2"]], tokenShape: true),
        Rule(SecretKind.PrivateKey, UnarmoredPrivateKey, Whole, [["b3blbnnzac1rzxktdje", "ibaak", "ibadanbgkqhkig9w0baqefaas", "mhccaqeei", "migha", "agedmii", "ibazcc"]], tokenShape: true),
        Rule(SecretKind.PrivateKey, JwkPrivateMember, JudgeJwkMember, [["\"kty\""]]),
        Rule(SecretKind.Jwt, Jwt, Whole, [["eyj"]], tokenShape: true),
        Rule(SecretKind.EntraClientSecret, EntraClientSecret, Whole, [["q~"]], tokenShape: true),
        Rule(SecretKind.AzureDevOpsPat, AzureDevOpsPat, Whole, [["azdo"]], tokenShape: true),
        new(SecretKind.AzureDevOpsLegacyPat, [], LegacyPats, TokenShape: true),
        Rule(SecretKind.GitHubToken, GitHubToken, Whole, [["ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_"]], tokenShape: true),
        Rule(SecretKind.AnthropicKey, AnthropicKey, Whole, [["sk-ant-"]], tokenShape: true),
        Rule(SecretKind.AwsAccessKeyId, AwsAccessKeyId, Whole, [["akia", "asia", "abia", "acca"]], tokenShape: true),
        Rule(SecretKind.AzureKey, AzureFunctionKey, Whole, [["azfu"]], tokenShape: true, anchors: ["AzFu"], anchorShift: 44),
        Rule(SecretKind.AzureKey, AzureSearchKey, Whole, [["azse"]], tokenShape: true, anchors: ["AzSe"], anchorShift: 42),
        Rule(SecretKind.AzureKey, AzureShortIdentifiableKey, Whole, [["+arm", "+aeh", "+asb", "aiot", "azca", "azeg"]], tokenShape: true, anchors: ["+ARm", "+AEh", "+ASb", "AIoT", "AzCa", "AZEG"], anchorShift: 33),
        Rule(SecretKind.AzureKey, AzureLongIdentifiableKey, Whole, [["+ast", "acdb", "+aba", "+amc", "apim"]], tokenShape: true, anchors: ["+ASt", "ACDb", "+ABa", "+AMC", "APIM"], anchorShift: 76),
        Rule(SecretKind.AzureKey, AzureContainerRegistryKey, Whole, [["+acr"]], tokenShape: true, anchors: ["+ACR"], anchorShift: 42),
        Rule(SecretKind.AzureKey, CommonAnnotatedKey, Whole, [["jqqj9"]], tokenShape: true, anchors: ["JQQJ9"], anchorShift: 52),
        Rule(SecretKind.VendorToken, NuGetApiKey, Whole, [["oy2"]], tokenShape: true),
        Rule(SecretKind.VendorToken, NpmToken, Whole, [["npm_"]], tokenShape: true),
        Rule(SecretKind.VendorToken, DatabricksToken, Whole, [["dapi"]], tokenShape: true),
        Rule(SecretKind.VendorToken, WebhookUrl, Whole, [["hooks.slack.com", "webhook.office.com", "discord"]], tokenShape: true),
        Rule(SecretKind.VendorToken, VendorToken, Whole, [VendorTokenPrefixes], tokenShape: true, anchors: VendorTokenPrefixes),
        Rule(SecretKind.VendorToken, TerraformCloudToken, Whole, [[".atlasv1."]], tokenShape: true, anchors: [".atlasv1."], anchorShift: AtlasTokenIdLength),
        Rule(
            SecretKind.VendorToken,
            MoreVendorTokens,
            Whole,
            [VendorPrefixes],
            tokenShape: true,
            anchors: VendorPrefixes),
        Rule(SecretKind.VendorToken, NumberedVendorTokens, Whole, [["-us", ":aa"]], tokenShape: true),
        Rule(SecretKind.AzureKey, BareAccountKey, JudgeBareAccountKey, [["=="]], tokenShape: true, anchors: ["=="], anchorShift: AccountKeyBodyLength),
        Rule(SecretKind.AzureKey, LegacyCosmosKey, Value(_ => true), [[".documents.azure.com"]]),
        Rule(SecretKind.AzureKey, LegacyServiceBusKey, Value(_ => true), [[".servicebus.windows"]]),
        Rule(SecretKind.AzureKey, LegacyStorageKey, Value(_ => true), [["accountname", "storagename", "storageaccount"]]),
        Rule(SecretKind.AzureKey, FunctionCode, Value(IsSecretValue), [["code="]]),
        Rule(SecretKind.AzureKey, SubscriptionKey, Value(value => value.Any(char.IsAsciiDigit) && !IsNotAValue(value)), [["subscription-key"]]),
        Rule(SecretKind.VendorToken, TwilioToken, Value(_ => true), [["twilio"]]),
        Rule(SecretKind.KeywordToken, RecoveryCodes, Value(_ => true), [["codes", "digos"]]),
        Rule(SecretKind.ConnectionStringSecret, ConnectionStringSecret, JudgeConnectionString, [["password", "pwd", "accountkey", "sharedaccesskey"]], anchors: [";", "password", "pwd", "accountkey", "sharedaccesskey"]),
        Rule(SecretKind.SasSignature, SasSignature, Value(_ => true), [["sig="]]),
        Rule(SecretKind.AwsSecretAccessKey, AwsSecretAccessKey, Value(_ => true), [["secret"]]),
        Rule(SecretKind.KeywordToken, KeywordAssignment, JudgeKeyword, [KeywordStems], anchors: KeywordStarts, gate: MaySeparate, rescanLine: true),
        new(SecretKind.KeywordToken, [["\n"], ["pass", "pw", "contrase", "clave"]], ValuesOnLaterLines),
        Rule(SecretKind.KeywordToken, MachineTokenAfterWord, JudgeMachineToken, [["token", "key", "secret"]], anchors: ["token", "key", "secret", "api", "client"]),
        Rule(SecretKind.KeywordToken, NameValuePair, JudgeNamedValue, [["name", "key"], KeywordStems], anchors: ["name:", "\"name\"", "\"key\"", "<add"]),
        new(SecretKind.KeywordToken, [["value"], ["name", "key", "type"]], FieldGroups),
        new(SecretKind.KeywordToken, [["\"value\""]], ObjectValues),
        Rule(SecretKind.KeywordToken, TerraformRandomResult, Value(value => !IsNotAValue(value)), [["random_"], ["result"]]),
        new(SecretKind.KeywordToken, [["sensitive_attributes"]], TerraformSensitiveValues),
        new(SecretKind.KeywordToken, [["\n"], KeywordStems], TableCells),
        new(SecretKind.CommandLinePassword, [["[\""]], ArgumentArrays),
        Rule(SecretKind.KeywordToken, XmlElement, JudgeNamedValue, [["</"], KeywordStems]),
        Rule(SecretKind.KeywordToken, NetrcPassword, OnLineAfter(NetrcLine()), [["password"], ["machine", "login", "default"]]),
        Rule(SecretKind.KeywordToken, NetrcPasswordAlone, Value(value => Keyword.Password.Accepts(value) && !VersionOrDate().IsMatch(value) && !AlgorithmName().IsMatch(value)), [["password"]]),
        Rule(SecretKind.KeywordToken, UseAsPassword, Value(Keyword.Password.Accepts), [["us"], ["as", "como"]]),
        Rule(SecretKind.KeywordToken, BareKeywordValue, Value(IsStrictToken), [["pass", "pw", "psw", "contrase", "clave"]]),
        new(SecretKind.KeywordToken, [["pass", "contrase", "clave"]], ValuesBeforeKeywords),
        Rule(SecretKind.KeywordToken, LabelLineValue, Value(IsStrictToken), [["\n"], ["pass", "pwd", "contrase", "clave"]]),
        Rule(SecretKind.KeywordToken, WrappedValue, JudgeNamedValue, [["value\""], ["{"], ["pass", "pwd", "secret", "token", "key"]]),
        Rule(SecretKind.KeywordToken, XmlValueChild, JudgeNamedValue, [["<value>"], KeywordStems]),
        Rule(SecretKind.KeywordToken, TerraformVariableDefault, JudgeNamedValue, [["variable"], ["default"]]),
        Rule(SecretKind.KeywordToken, YamlBlockScalar, JudgeNamedValue, [[": |", ": >", ":|", ":>"], KeywordStems]),
        Rule(SecretKind.KeywordToken, SettingElement, JudgeNamedValue, [["<setting"], ["<value>"]]),
        Rule(SecretKind.KeywordToken, FormatListPair, JudgeNamedValue, [["name"], ["value"]]),
        Rule(SecretKind.KeywordToken, QuotedPair, JudgeQuotedPair, [["\"", "'"], KeywordStems]),
        Rule(SecretKind.KeywordToken, NetworkCredentialPassword, Value(Keyword.Password.Accepts), [["networkcredential"]]),
        Rule(SecretKind.KeywordToken, PrintedSecret, Value(value => Keyword.Password.Accepts(value) || Keyword.Secret.Accepts(value)), [["-asplaintext", "base64", "tsv", "-raw", "-json", "show-secrets", "-field", "secretsmanager", "secrets versions", "op read", "/run/secrets/", "following password"]]),
        Rule(SecretKind.KeywordToken, GeneratedSecretLine, Value(value => Keyword.Password.Accepts(value) || Keyword.Secret.Accepts(value)), [["unseal key", "new value"]]),
        new(SecretKind.AzureKey, [["keys"], ["tsv"]], TsvKeys),
        Rule(SecretKind.CommandLinePassword, YamlArgumentPair, JudgeNamedValue, [["- -", "- \"-", "- '-"], KeywordStems]),
        Rule(SecretKind.AuthorizationHeader, BearerToken, Value(IsBearerToken), [["bearer"]]),
        new(SecretKind.KeywordToken, [["cookie"]], CookieValues),
        Rule(SecretKind.KeyField, KeyField, JudgeKeyField, [["key"]]),
        Rule(SecretKind.AzureKey, AzureKey, JudgeAzureKey, [["value", "key"]]),
        Rule(SecretKind.AuthorizationHeader, AuthorizationHeader, Value(value => !IsNotAValue(value)), [["authorization"]]),
        Rule(SecretKind.UrlCredential, UrlPassword, Value(Keyword.Password.Accepts), [["://"], ["@"]]),
        Rule(SecretKind.UrlCredential, UrlToken, Value(Keyword.Secret.Accepts), [["://"], ["@"]]),
        Rule(SecretKind.SqlPassword, SqlIdentifiedBy, Value(value => value.Length >= MinimumSqlPasswordLength && !IsNotAValue(value)), [["identified"]]),
        Rule(SecretKind.CommandLinePassword, SecretFlag, JudgeFlag, [["-"], ["pass", "pw", "secret", "key", "token"]]),
        Rule(SecretKind.CommandLinePassword, JsonSecretFlag, JudgeFlag, [["\"-"], ["pass", "pw", "secret", "key", "token"]]),
        Rule(SecretKind.CommandLinePassword, UppercasePasswordFlag, Value(Keyword.Password.Accepts), [["-p"]]),
        Rule(SecretKind.CommandLinePassword, AttachedPasswordFlag, Value(Keyword.Password.Accepts), [["-p"]]),
        Rule(SecretKind.CommandLinePassword, SpacedPasswordFlag, OnLineAfter(PasswordFlagCommand()), [["-p"], ["mysql", "mariadb", "sshpass", "login", "sql", "postgres", "certutil", "signtool", "dotnet", "nuget", "mongo", "psexec", "cqlsh", "racadm", "rdesktop", "twine"]]),
        Rule(SecretKind.CommandLinePassword, SlashPasswordFlag, OnLineAfter(SlashPasswordCommand()), [["/p"], ["signtool", "freerdp", "cmdkey", "psexec"]]),
        Rule(SecretKind.CommandLinePassword, RedisPasswordFlag, OnLineAfter(RedisCommand()), [["-a"], ["redis-cli"]]),
        Rule(SecretKind.CommandLinePassword, LdapPasswordFlag, OnLineAfter(LdapCommand()), [["-w"], ["ldap"]]),
        Rule(SecretKind.CommandLinePassword, SchtasksPasswordFlag, OnLineAfter(SchtasksCommand()), [["/rp"], ["schtasks"]]),
        Rule(SecretKind.CommandLinePassword, SecretValueFlag, OnLineAfter(SecretSetCommand()), [["-value", "-secretvalue"], ["secret", "keys"]]),
        Rule(SecretKind.CommandLinePassword, MysqlPassPassword, OnLineAfter(MysqlCommand()), [["-pass"], ["mysql", "mariadb"]]),
        Rule(SecretKind.CommandLinePassword, NamedVariableValue, JudgeNamedValue, [["setx", "set -", "setenvironmentvariable", "user-secrets"], KeywordStems]),
        Rule(SecretKind.CommandLinePassword, PipedPassword, Value(Keyword.Password.Accepts), [["|", "<<<"], ["login", "password-stdin", "convertto-securestring"]], anchors: ["printf", "login", "--password-stdin", "\"", "'"]),
        Rule(SecretKind.CommandLinePassword, OpensslKeyFlag, OnLineAfter(OpensslCommand()), [["-k"], ["openssl"]]),
        Rule(SecretKind.CommandLinePassword, UserColonPassword, Value(Keyword.Password.Accepts), [["-u", "--user"], [":"]]),
        Rule(SecretKind.CommandLinePassword, AuthColonPassword, OnLineAfter(AuthOptionCommand()), [["-a", "-u", "--auth", "--proxy-user"], [":"], ["curl", "http", "wget", "svn", "hg"]]),
        Rule(SecretKind.CommandLinePassword, UserPercentPassword, Value(Keyword.Password.Accepts), [["-u", "--user"], ["%"]]),
        Rule(SecretKind.CommandLinePassword, SecureStringLiteral, Value(value => value.Length > 0 && !IsNotAValue(value)), [["convertto-securestring"]]),
        Rule(SecretKind.CommandLinePassword, OpensslPassArgument, Value(Keyword.Password.Accepts), [["pass:"]]),
        Rule(SecretKind.CommandLinePassword, NetUserPassword, Value(Keyword.Password.Accepts), [["net"], ["user"]]),
        Rule(SecretKind.CommandLinePassword, NetUsePassword, Value(Keyword.Password.Accepts), [["net"], ["use"]]),
        Rule(SecretKind.CommandLinePassword, HtpasswdPassword, Value(Keyword.Password.Accepts), [["htpasswd"]]),
        Rule(SecretKind.CommandLinePassword, EchoIntoLogin, Value(Keyword.Password.Accepts), [["echo"], ["login", "sudo", "passwd"]]),
        Rule(
            SecretKind.CommandLinePassword,
            ToolPassword,
            Value(value => Keyword.Password.Accepts(value) || Keyword.Secret.Accepts(value)),
            [ToolNames],
            anchors: ToolNames,
            gate: AfterNonWordCharacter),
        Rule(SecretKind.CommandLinePassword, ChpasswdLine, Value(Keyword.Password.Accepts), [["chpasswd"]]),
        Rule(SecretKind.CommandLinePassword, SqlpackagePassword, OnLineAfter(SqlpackageCommand()), [["sqlpackage"]]),
        Rule(SecretKind.CommandLinePassword, LiteralFromCommandLine, JudgeLiteral, [["--from-literal"]]),
        Rule(SecretKind.BasicCredential, BasicFormat, JudgeBasicFormat, [["basic {0}"]]),
        Rule(SecretKind.CommandLinePassword, HereDocumentPassword, Value(Keyword.Password.Accepts), [["<<"], ["mysql", "mariadb"]]),
        Rule(SecretKind.KeywordToken, ChangedPasswordFor, Value(Keyword.Password.Accepts), [["cambi"], ["por"]]),
        Rule(SecretKind.KeywordToken, LoginWithPassword, Value(Keyword.Password.Accepts), [["login", "logon"]]),
        Rule(SecretKind.UrlCredential, DriverDsn, Value(Keyword.Password.Accepts), [["@tcp(", "@unix(", "jdbc:oracle:thin:"]]),
        new(SecretKind.KeywordToken, [["(", "credential", "pdo", "mysqli"]], CredentialArguments),
        Rule(SecretKind.KeywordToken, PositionalCredential, Value(Keyword.Password.Accepts), [["login", "bind", "authenticate", "basicauth", "changeuserpassword", "auth"], ["\"", "'"]], anchors: ["login", "simple_bind", "bind", "authenticate", "basicauth", "changeuserpassword", "auth"]),
        Rule(SecretKind.KeywordToken, SecretSetterCall, JudgeNamedValue, [["(\"", "('"], KeywordStems]),
        Rule(SecretKind.KeywordToken, DockerfileEnv, JudgeNamedValue, [["env "], KeywordStems]),
        Rule(
            SecretKind.KeywordToken,
            DevicePassword,
            Value(Keyword.Password.Accepts),
            [["psk", "wpa_passphrase", "shared", "isakmp", "radius-server", "tacacs-server", "snmp-server", "password 0", "password 7", "secret 0", "secret 7", "key 0", "key 7"]],
            anchors: ["psk", "wpa_passphrase", "pre-shared", "preshared", "password", "secret", "key", "crypto", "radius-server", "tacacs-server", "snmp-server"]),
        Rule(SecretKind.KeywordToken, CredentialFileLine, JudgeCredentialFileLine, [["pgpass", "sasl_passwd"]]),
        Rule(SecretKind.SqlPassword, SqlProcedurePassword, Value(value => value.Length >= MinimumSqlPasswordLength && !IsNotAValue(value)), [["sp_addlogin", "sp_password", "set password"]]),
        new(SecretKind.SqlPassword, [["insert"], ["values"], KeywordStems], InsertedValues),
    ];

    private static readonly string[] NameSuffixes =
    [
        "name", "id", "ids", "uri", "url", "ref", "reference", "count", "type", "path", "file", "version", "length", "expiry",
        "expires", "expiresat", "expiration", "lifetime", "endpoint", "header", "policy", "policies", "profile", "profiles",
        "hint", "reset", "required", "changed", "field", "label", "prompt", "minlength", "maxlength", "complexity", "rotation",
        "store", "vault", "env", "variable", "param", "parameter", "mode", "enabled", "disabled", "status", "stdin", "provider",
        "filter", "at", "date", "time", "timestamp", "hash", "salt", "algorithm", "format", "failed", "failure", "error",
        "errors", "expired", "missing", "invalid", "denied", "rejected", "succeeded", "validation", "ttl", "lastset", "age", "rate",
        "percentage", "created", "until", "used", "hashing",
    ];

    // Words naming when a password was set, changed or expires ("pwd_last_set"), not a field about it ("passwordProfile"). No
    // "at": "passwordFormat" is no state.
    private static readonly HashSet<string> StateWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "set", "lastset", "changed", "lastchanged", "rotated", "rotation", "updated", "modified", "reset", "created", "expiry", "expires",
        "expiresat", "expiration", "expired", "lifetime", "ttl", "age", "until", "used", "date", "time", "timestamp",
    };

    // "password_set_up", "PasswordSet" and "password_rotated" may name the password itself: these name a state only after
    // "last" or before a time word ("password_set_at"), so a token under them is still read.
    private static readonly HashSet<string> AmbiguousStateWords = new(StringComparer.OrdinalIgnoreCase) { "set", "rotated", "updated", "modified" };

    private static readonly HashSet<string> StateTimeWords = new(StringComparer.OrdinalIgnoreCase) { "at", "date", "time", "timestamp", "utc" };

    private static readonly HashSet<string> PlaceholderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "changeme", "change-me", "password", "passwd", "secret", "token", "none", "null", "nil", "empty", "redacted", "todo",
        "tbd", "example", "sample", "placeholder", "yourpassword", "your-password", "your_password", "mypassword", "true",
        "false", "undefined", "string", "required", "optional", "hidden", "masked", "secure", "securestring", "notset",
        "not-set", "unset", "bitwarden", "1password", "keepass", "keepassxc", "lastpass", "keeper", "dashlane",
    };

    // A single word after "password:" is taken as the password unless it names a state, a label or a variable of code.
    private static readonly HashSet<string> LabelWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ninguna", "ninguno", "vacia", "vac\u00EDa", "oculta", "oculto", "requerida", "requerido", "opcional", "obligatoria",
        "obligatorio", "prompt", "prompted", "generated", "random", "unknown", "blank", "default", "same", "expired",
        "expiring", "valid", "invalid", "reset", "changed", "incorrect", "wrong", "correct", "missing", "enabled", "disabled",
        "locked", "unlocked", "weak", "strong", "protected", "encrypted", "hashed", "value", "values", "input", "args", "data",
        "result", "text", "self", "this", "item", "user", "username", "field", "param", "params", "request", "response",
        "form", "model", "entity", "json", "body", "config", "settings", "options", "here", "below", "above", "attached",
        "abajo", "adjunta", "adjunto", "igual", "misma", "mismo", "n/a", "rotated", "updated", "renewed", "revoked", "pending",
        "sent", "stored", "saved", "cambiada", "cambiado", "rotada", "rotado", "actualizada", "actualizado", "vencida", "vencido",
        "expirada", "expirado", "bloqueada", "bloqueado", "generada", "generado", "enviada", "enviado", "pendiente", "guardada",
        "guardado", "unchanged", "sin cambios",
    };

    // Words of a sentence or of a pointer to where a secret lives: a value made of these is prose, not a passphrase.
    private static readonly HashSet<string> ProseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "of", "in", "on", "at", "to", "for", "from", "with", "by", "as", "is", "are", "was", "were", "be",
        "it", "this", "that", "these", "those", "one", "we", "you", "i", "our", "your", "my", "not", "no", "and", "or", "but",
        "see", "use", "same", "set", "which", "what", "where", "when", "how", "there", "here", "please", "can", "will",
        "should", "has", "have", "had", "do", "does", "did", "el", "la", "los", "las", "un", "una", "de", "del", "en", "con",
        "por", "para", "que", "es", "son", "fue", "y", "o", "lo", "se", "su", "sus", "al", "como", "esta", "est\u00E1", "ver",
        "vault", "keyvault", "variable", "variables", "pipeline", "group", "library", "portal", "secret", "secrets",
        "environment", "settings", "config", "configuration", "file", "repo", "repository", "stored", "saved", "kept",
        "rotated", "managed", "guardamos", "guardada", "guardado", "all", "each", "every", "its", "his", "her", "their", "them",
        "they", "he", "she", "any", "some", "more", "most", "very", "also", "just", "only", "then", "than", "into", "about",
        "after", "before", "over", "under", "again", "if", "so", "esa", "ese", "eso", "este", "estos", "estas", "esas", "esos",
        "mi", "mis", "tu", "tus", "nuestra", "nuestro", "otra", "otro", "cada", "todo", "toda", "todos", "todas", "muy",
        "m\u00E1s", "mas", "ya", "sin", "sobre", "entre", "cuando", "donde",
    };

    // A passphrase after "password:" is a few plain words; these words point elsewhere, deny, or name a state instead.
    private static readonly HashSet<string> PassphraseDenyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "vault", "keyvault", "pipeline", "portal", "variable", "variables", "library", "secret", "secrets", "config", "settings",
        "file", "repo", "repository", "stored", "saved", "see", "ver", "ask", "same", "igual", "misma", "mismo", "one", "not",
        "no", "never", "nunca", "prompted", "generated", "required", "pending", "pendiente", "sent", "enviada", "enviado",
        "rotated", "rotada", "updated", "actualizada", "change", "changed", "cambiar", "next", "logon", "login", "by", "from",
        "will", "stored", "kept", "managed", "manager", "bitwarden", "keepass", "lastpass", "1password", "keeper", "team",
        "equipo", "guardada", "guardamos", "env", "environment", "check", "with", "tomorrow", "expires", "must", "least",
        "characters", "shared", "folder", "emailed", "owner", "during", "setup", "rotation", "que", "pedila", "pedile",
        "ped\u00EDsela", "pedisela", "preguntale", "pregunt\u00E1", "pregunta", "consult\u00E1", "consulta", "est\u00E1", "tiene",
        "ten\u00E9s", "mand\u00E9", "pas\u00E9", "avisale", "due\u00F1o", "dueno", "gestor", "vence", "expira", "ma\u00F1ana", "ayer",
        "hoy", "us\u00E1", "mir\u00E1", "buscala", "ah\u00ED", "all\u00ED", "ac\u00E1", "aqu\u00ED",
    };

    // Articles and copulas a passphrase may hold ("la casa es azul", "sky is purple tonight"); two other prose words make
    // the value a sentence.
    private static readonly HashSet<string> PassphraseGlueWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "el", "la", "los", "las", "un", "una", "is", "es", "are", "was", "era", "y", "and",
    };

    // Words a sentence holds and a row's name does not ("Do not share the root password"), matched in lower case only: a name's
    // "ES", "MI" or "My" is a word of the name. "a" is left out because names hold it ("Password of a VM").
    private static readonly HashSet<string> SentenceWords = new(StringComparer.Ordinal)
    {
        "the", "an", "is", "are", "was", "were", "be", "been", "this", "that", "these", "those", "we", "you", "he", "she",
        "they", "our", "your", "my", "his", "her", "their", "its", "not", "no", "never", "do", "does", "did", "don't", "has",
        "have", "had", "please", "el", "la", "los", "las", "un", "una", "es", "son", "fue", "era", "se", "lo", "nunca", "mi",
        "tu", "su", "nuestra", "nuestro",
    };

    // A closed list of test and build words, not any plural or pronoun: "jenkins pass:" and "root and admin, both pass:" may
    // label a password, and a label read as the verb drops a passphrase led by a number.
    private static readonly HashSet<string> PassingSubjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "tests", "builds", "checks", "rules", "runs", "suites", "jobs", "pipelines", "specs", "cases", "steps", "stages", "gates", "scans",
    };

    private static readonly System.Buffers.SearchValues<char> TableSeparators = System.Buffers.SearchValues.Create("|\t;,");

    private static readonly SearchValues<char> CodeMarks = SearchValues.Create("([?|&;),}]-");

    private static readonly SearchValues<char> LowerBase32 = SearchValues.Create("abcdefghijklmnopqrstuvwxyz234567");

    private static readonly SearchValues<char> HeaderCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 \t\r_.()/-*`\"?:#|;,");

    private static readonly HashSet<string> CodeKeywords = new(StringComparer.Ordinal)
    {
        "new", "await", "return", "raise", "throw", "yield", "lambda", "not", "typeof", "nameof", "default", "async", "var", "let", "const",
    };

    private static readonly HashSet<string> NameSuffixSet = new(NameSuffixes, StringComparer.Ordinal);

    // Every keyword KeywordInName finds holds one of these stems: a text without any is not searched with the pattern, whose
    // lookbehinds make it slow to try at every position.
    private static readonly SearchValues<string> KeywordStemValues = SearchValues.Create(KeywordStems, StringComparison.OrdinalIgnoreCase);

    // A header row names a secret or has a "Name" column: every column name a table is read by holds one of these.
    private static readonly SearchValues<string> ColumnNameWords = SearchValues.Create([.. KeywordStems, "name"], StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<char> Base64Characters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/_-");

    private static readonly SearchValues<char> ControlCharacters = SearchValues.Create(
        string.Concat(Enumerable.Range(0, 0x20).Where(code => code is not ('\t' or '\n' or '\r')).Concat(Enumerable.Range(0x7F, 0x21)).Select(code => (char)code)));

    private static readonly HashSet<string> KnownMisspellings = new(StringComparer.Ordinal) { "pasword", "contrasea" };

    // Words before "key" that make it a database, cache or SSH key, not a secret.
    private static readonly HashSet<string> NonSecretKeyQualifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "idempotency", "cache", "primary", "foreign", "host", "partition", "imported", "sort", "row", "public", "ssh-host",
    };

    // Cookies a browser or a load balancer sets for itself: affinity, telemetry, analytics and preferences.
    private static readonly HashSet<string> OrdinaryCookies = new(StringComparer.OrdinalIgnoreCase)
    {
        "ARRAffinity", "ARRAffinitySameSite", "ai_session", "ai_user", "_ga", "_gid", "_gat", "MicrosoftApplicationsTelemetryDeviceId",
        ".AspNetCore.Culture", "culture", "lang", "theme",
    };

    private static readonly HashSet<string> WordsBeforeKeyword = new(StringComparer.OrdinalIgnoreCase)
    {
        "is", "es", "was", "fue", "as", "como", "the", "la", "el", "new", "nueva", "admin", "sa", "de", "del", "for", "para",
    };

    private static readonly HashSet<string> ShortPasswordForms = new(StringComparer.Ordinal) { "p/w", "pword", "passw", "psswd", "pss", "contr" };

    // The flags that carry a password on the command line of each tool, for argument arrays ("exec" forms, JSON args).
    private static readonly Dictionary<string, string[]> PasswordFlagsByCommand = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mysql"] = ["-p"], ["mysqldump"] = ["-p"], ["mysqladmin"] = ["-p"], ["mariadb"] = ["-p"], ["sshpass"] = ["-p"],
        ["sqlcmd"] = ["-P"], ["bcp"] = ["-P"], ["redis-cli"] = ["-a"], ["mongosh"] = ["-p"], ["mongo"] = ["-p"],
        ["psexec"] = ["-p"], ["psexec64"] = ["-p"], ["certutil"] = ["-p"], ["signtool"] = ["-p", "/p"], ["docker"] = ["-p"],
        ["podman"] = ["-p"], ["az"] = ["-p"], ["dotnet"] = ["-p"], ["nuget"] = ["-p"], ["mongodump"] = ["-p"],
        ["mongorestore"] = ["-p"], ["cqlsh"] = ["-p"], ["racadm"] = ["-p"], ["rdesktop"] = ["-p"], ["twine"] = ["-p"],
        ["plink"] = ["-pw"], ["pscp"] = ["-pw"],
    };

    private static readonly Dictionary<string, string[]> UserFlagsByCommand = new(StringComparer.OrdinalIgnoreCase)
    {
        ["curl"] = ["-u", "--user"],
    };

    private delegate (int Start, int Length)? Judge(Match match, CopyText copy);

    private delegate IEnumerable<(int Start, int Length)?> Finder(CopyText copy);

    [Flags]
    private enum ValueContext
    {
        None = 0,
        ConnectionString = 1,
        Explicit = 2,
        NextLine = 4,
        Pipe = 8,
        Bare = 16,
        AfterPass = 32,
    }

    private enum TableShape
    {
        None,
        Markdown,
        Fixed,
        Tabs,
        Semicolons,
        Commas,
    }

    private enum ColumnFit
    {
        Exact,
        Whole,
        Split,
    }

    private readonly record struct FixedLayout(List<int> Columns, bool ByScannedColumns);

    private static Detector Rule(
        SecretKind kind,
        Func<Regex> pattern,
        Judge judge,
        string[][] needles,
        bool tokenShape = false,
        string[]? anchors = null,
        int anchorShift = 0,
        Func<string, int, bool>? gate = null,
        bool rescanLine = false) =>
        new(kind, needles, copy => Matches(pattern, judge, anchors, anchorShift, gate, rescanLine, copy), tokenShape);

    /// <summary>
    /// Each match judged. A rejected match does not hide the text after its keyword: the search goes on from where its value
    /// starts; with <paramref name="rescanLine"/>, an accepted one goes on after the value it accepted. A pattern with many alternatives behind lookbehinds is slow to try at every position; one starting with \G
    /// is tried only where an anchor word starts, <paramref name="anchorShift"/> characters before it.
    /// </summary>
    private static IEnumerable<(int Start, int Length)?> Matches(
        Func<Regex> lazyPattern, Judge judge, string[]? anchors, int anchorShift, Func<string, int, bool>? gate, bool rescanLine, CopyText copy)
    {
        var pattern = lazyPattern();
        var text = copy.Text;
        if (anchors is null)
        {
            for (var at = 0; at <= text.Length;)
            {
                var match = pattern.Match(text, at);
                if (!match.Success)
                {
                    yield break;
                }

                var hit = judge(match, copy);
                yield return hit;
                at = hit is null ? Resume(match) : match.Index + Math.Max(1, match.Length);
            }

            yield break;
        }

        var starts = new List<int>();
        foreach (var anchor in anchors)
        {
            for (var at = text.IndexOf(anchor, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(anchor, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (at >= anchorShift)
                {
                    starts.Add(at - anchorShift);
                }
            }
        }

        starts.Sort();
        var next = 0;
        foreach (var start in starts)
        {
            if (start < next || (gate is not null && !gate(text, start)))
            {
                continue;
            }

            var match = pattern.Match(text, start);
            if (!match.Success)
            {
                // Yielded so the caller reads its clock: a long text of anchors that never match would not be timed otherwise.
                yield return null;
                continue;
            }

            var hit = judge(match, copy);
            yield return hit;
            next = hit is var (hitStart, hitLength) ? (rescanLine ? hitStart + hitLength : match.Index + Math.Max(1, match.Length)) : Resume(match);
        }
    }

    // 52 characters of lower-case base32 with at least one digit: 52 letters alone are a word run, not a token. This detector
    // has no word to wait for, so it runs on every text: only every 52nd character is looked at until one is in a run.
    private static IEnumerable<(int Start, int Length)?> LegacyPats(CopyText copy)
    {
        var text = copy.Text;
        for (var probe = LegacyPatLength - 1; probe < text.Length;)
        {
            if (!char.IsAsciiLetterOrDigit(text[probe]))
            {
                probe += LegacyPatLength;
                continue;
            }

            var start = probe;
            while (start > 0 && char.IsAsciiLetterOrDigit(text[start - 1]))
            {
                start--;
            }

            var end = probe + 1;
            while (end < text.Length && char.IsAsciiLetterOrDigit(text[end]))
            {
                end++;
            }

            var run = text.AsSpan(start, end - start);
            if (run.Length == LegacyPatLength && run.IndexOfAnyExcept(LowerBase32) < 0 && run.IndexOfAnyInRange('2', '7') >= 0)
            {
                yield return (start, LegacyPatLength);
            }

            probe = end + LegacyPatLength;
        }
    }

    // Every tool pattern starts at a word boundary or after a character that is not a word character ("gh" inside "high" is
    // not tried).
    private static bool AfterNonWordCharacter(string text, int start) => start == 0 || !(char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_');

    // After a keyword and its suffix comes a separator, a quote or a word; a run of flags ("-password-token-secret-") does
    // not, and is passed over without running the pattern.
    private static bool MaySeparate(string text, int start)
    {
        var at = start;
        var end = Math.Min(text.Length, start + LongestKeywordAndSuffix);
        while (at < end && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '.' or '-'))
        {
            at++;
        }

        if (at >= text.Length)
        {
            return false;
        }

        if (text[at] is not (' ' or '\t'))
        {
            return true;
        }

        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }

        return at < text.Length && (text[at] != '-'
            || (at + 1 < text.Length && text[at + 1] is ' ' or '\t' or '>')
            || (at + 2 < text.Length && text[at + 1] == '-' && text[at + 2] is ' ' or '\t'));
    }

    private static int Resume(Match match)
    {
        var value = match.Groups["q"].Success ? match.Groups["q"] : match.Groups["value"];
        return value.Success && value.Index > match.Index ? value.Index : match.Index + 1;
    }

    private static (int Start, int Length)? Whole(Match match, CopyText copy) => (match.Index, match.Length);

    private static Judge Value(Func<string, bool> accept) =>
        (match, _) => (match.Groups["value"].Success ? match.Groups["value"] : match.Groups["q"]) is { Success: true } value && accept(value.Value)
            ? (value.Index, value.Length)
            : null;

    // "pw.txt |" is a file and a shell pipe, not a key and a Markdown cell: a cell needs a table row around it.
    private static (int Start, int Length)? JudgeKeyword(Match match, CopyText copy)
    {
        var pipe = match.Groups["pipe"].Success;
        if (FileExtension().IsMatch(match.Groups["suffix"].Value) || (match.Groups["loose"].Success && !IsLooseSeparatorKeyword(match, copy.Text))
            || (pipe && !copy.Text.AsSpan(copy.LineStart(match.Index), match.Index - copy.LineStart(match.Index)).Contains('|')))
        {
            return null;
        }

        var context = (match.Groups["lead"].Success ? ValueContext.ConnectionString : ValueContext.None)
            | (match.Groups["explicit"].Success ? ValueContext.Explicit : ValueContext.None)
            | (match.Groups["next"].Success ? ValueContext.NextLine : ValueContext.None)
            | (pipe ? ValueContext.Pipe : ValueContext.None)
            | (match.Groups["explicit"].Success && !match.Groups["word"].Success ? ValueContext.Bare : ValueContext.None)
            | (IsPassVerb(match, copy) ? ValueContext.AfterPass : ValueContext.None);
        var keyword = Keyword.Of(match);
        var verb = match.Groups["verb"];
        var value = match.Groups["value"];
        var first = value.Success ? value.Value.Split([' ', '\t'], 2)[0] : string.Empty;
        if (verb.Value is "to" or "en" && (ResourceName().IsMatch(first) || !match.Groups["q"].Success && !IsStrongToken(first.TrimEnd('.', ',', ';'))))
        {
            return JudgeVerbs(match, keyword);
        }

        // "the password is WINTERISCOMING": capitals alone read as a name anywhere else.
        if (verb.Value is "is" or "es" && keyword.TakesPasswords && ShoutedWord().IsMatch(first) && Entropy(first) >= MinimumSingleClassPasswordEntropy)
        {
            return (value.Index, first.Length);
        }

        // "the password is Tormenta": a capitalised word alone at the end of the line, which is a name anywhere else.
        if (verb.Value is "is" or "es" && keyword.TakesPasswords && value.Value.TrimEnd() == first && first.Length >= MinimumTitleWordPassword
            && TitleWord().IsMatch(first) && !LabelWords.Contains(first) && !PlaceholderWords.Contains(first))
        {
            return (value.Index, first.Length);
        }

        // "la clave se la pas\u00E9 a mi compa\u00F1ero": after "a" or "en" with words between, only a token that cannot be a word.
        if (verb.Value is "a" or "en" && match.Groups["word"].Success)
        {
            return IsStrictToken(first) ? (value.Index, first.Length) : JudgeVerbs(match, keyword);
        }

        if (match.Groups["secret"].Value.StartsWith("cred", StringComparison.OrdinalIgnoreCase) && value.Success && UserThenPassword(value) is { } password)
        {
            return password;
        }

        var judged = JudgeValue(match.Groups["q"], value, keyword, context);
        return judged is null && verb.Success ? JudgeVerbs(match, keyword) : judged;
    }

    // "password, X", "password? X", "password's X": these separators also join words of a sentence or of a list, so they count only
    // after a password word that stands alone ("db-password,True" and "claves, avisame" are not one).
    private static bool IsLooseSeparatorKeyword(Match match, string text) =>
        match.Groups["pw"].Success
        && match.Groups["suffix"].Length == 0
        && (match.Index == 0 || char.IsWhiteSpace(text[match.Index - 1]) || text[match.Index - 1] is '*' or '"' or '\'' or '`' or '(' or '[');

    // "creds: admin / X", "credentials: admin:X": what follows the user name is a password.
    private static (int Start, int Length)? UserThenPassword(Group value)
    {
        var line = value.Value.TrimEnd();
        var slash = line.LastIndexOf(" / ", StringComparison.Ordinal);
        var at = slash >= 0 ? slash + 3 : line.IndexOf(':', StringComparison.Ordinal) + 1;
        if (at <= 0)
        {
            return null;
        }

        var user = line[..(slash >= 0 ? slash : at - 1)].Trim();
        var password = line[at..].TrimStart();
        return user.Length is > 0 and <= MaximumUserNameLength && user.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-' or '@' or '\\')
            && !password.Any(char.IsWhiteSpace) && Keyword.Password.Accepts(password)
                ? (value.Index + line.Length - password.Length, password.Length)
                : null;
    }

    // ['db-password', 'storage-key'] is a list of names; define('DB_PASSWORD', 'X') is a name and its value.
    private static (int Start, int Length)? JudgeQuotedPair(Match match, CopyText copy) =>
        match.Groups["single"].Success && UnicodeLettersOnlyName().IsMatch(match.Groups["q"].Value) ? null : JudgeNamedValue(match, copy);

    private static (int Start, int Length)? JudgeNamedValue(Match match, CopyText copy) =>
        Keyword.OfName(match.Groups["name"].Value) is { } keyword ? JudgeValue(match.Groups["q"], match.Groups["value"], keyword, ValueContext.Explicit) : null;

    /// <summary>
    /// A quoted value is judged whole. An unquoted one is judged as the rest of its line and as its first token, so a value
    /// holding a comma, a semicolon or a space is still read whole; a connection string's field ends at its semicolon, and
    /// a rest of line that reads as a sentence or as code is not a value.
    /// </summary>
    private static (int Start, int Length)? JudgeValue(Group quoted, Group value, Keyword keyword, ValueContext context)
    {
        var explicitly = context.HasFlag(ValueContext.Explicit);
        if (quoted.Success && keyword.TakesPasswords && explicitly && context.HasFlag(ValueContext.Bare) && IsPassphrase(quoted.Value, context))
        {
            return (quoted.Index, quoted.Length);
        }

        if (quoted.Success)
        {
            return quoted.Length > 0 && (keyword.Accepts(quoted.Value) || (explicitly && keyword.AcceptsWord(quoted.Value))) ? (quoted.Index, quoted.Length) : null;
        }

        if (!value.Success)
        {
            return null;
        }

        var rest = value.Value.TrimEnd();
        if (!keyword.TakesPasswords || rest.Any(char.IsWhiteSpace))
        {
            rest = rest.TrimEnd('.', '!', '?').TrimEnd();
        }

        if (context.HasFlag(ValueContext.Pipe))
        {
            rest = rest.Split('|', 2)[0].TrimEnd();
        }

        rest = WithoutUnmatchedClosers(rest.TrimEnd('|', '*', '`').TrimEnd());
        if (keyword.TakesPasswords && explicitly && rest.EndsWith(';') && !rest[..^1].Any(char.IsWhiteSpace))
        {
            rest = rest[..^1];
        }

        if (rest.Length == 0)
        {
            return null;
        }

        // A bracketed expression or code is never a value. Tested last: most values are refused before it, more cheaply.
        return JudgeRest(rest, value, keyword, context) is { } judged
            && !((IsBracketed(rest) && !BracedValue().IsMatch(rest)) || HasUnmatchedCloser(rest) || IsCodeExpression(rest))
                ? judged
                : null;
    }

    private static (int Start, int Length)? JudgeRest(string rest, Group value, Keyword keyword, ValueContext context)
    {
        var explicitly = context.HasFlag(ValueContext.Explicit);
        if (keyword.TakesPasswords && explicitly && context.HasFlag(ValueContext.Bare) && IsPassphrase(rest, context))
        {
            return (value.Index, rest.Length);
        }

        var single = !rest.Any(char.IsWhiteSpace);
        if (context.HasFlag(ValueContext.NextLine))
        {
            return single && rest[^1] != ':' && rest[0] is not ('-' or '#') && (keyword.Accepts(rest) || keyword.AcceptsWord(rest)) ? (value.Index, rest.Length) : null;
        }

        var token = rest.Split([' ', '\t'], 2)[0];
        var field = token.Split([';', ','], 2)[0];
        var segment = rest.Split(';', 2)[0].TrimEnd();
        string[] candidates = keyword.NameLike ? [field]
            : context.HasFlag(ValueContext.ConnectionString) || (rest.Contains(';', StringComparison.Ordinal) && rest.Contains('=', StringComparison.Ordinal) && ConnectionStringTail().IsMatch(rest)) ? [segment]
            : IsProse(rest) || (!single && (!keyword.TakesPasswords || context.HasFlag(ValueContext.Pipe))) ? [token]
            : [rest, token];

        foreach (var candidate in candidates)
        {
            // A value with a blank in it is a passphrase or nothing ("pending rotation", "3 pods pending").
            if (candidate.Length > 0 && (!candidate.Any(char.IsWhiteSpace) || (keyword.TakesPasswords ? IsPassphrase(candidate, context) : !WordsOnly().IsMatch(candidate)))
                && keyword.Accepts(candidate))
            {
                return (value.Index, candidate.Length);
            }
        }

        var word = candidates[^1] == segment ? segment : rest;
        return explicitly && !word.Any(char.IsWhiteSpace) && keyword.AcceptsWord(word) ? (value.Index, word.Length) : null;
    }

    // "the password to log in is X", "was changed to X", "la clave en producci\u00F3n es X": when the value after the first verb
    // is not one, the token after each later verb on the line is judged.
    private static (int Start, int Length)? JudgeVerbs(Match match, Keyword keyword)
    {
        var value = match.Groups["value"];
        if (!value.Success)
        {
            return null;
        }

        // The value may start with the later verb itself ("qued\u00F3 en X"), so a blank goes before it.
        foreach (var verb in LaterVerb().Matches(" " + value.Value[..Math.Min(value.Length, LongestVerbChain)]).Take(MostLaterVerbs))
        {
            var token = verb.Groups["token"];
            var verbWord = verb.Groups["verb"].Value;
            if (token.Length >= MinimumWordPasswordLength && !(verbWord is "to" or "en" && (ResourceName().IsMatch(token.Value) || !IsStrongToken(token.Value.TrimEnd('.', ',', ';'))))
                && keyword.Accepts(token.Value))
            {
                return (value.Index + token.Index - 1, token.Length);
            }
        }

        return null;
    }

    // "the rules pass: 123 asks on harmless text": "pass" is also a verb, and the words after it, led by a number, a count. A year
    // ("tests pass: 2024 summer sale tango") reads as part of a passphrase.
    private static bool IsPassphrase(string value, ValueContext context) =>
        !(context.HasFlag(ValueContext.AfterPass) && StartsWithCount(value)) && IsPassphrase(value);

    private static bool StartsWithCount(string value)
    {
        var first = value.TrimStart().Split([' ', '\t'], 2)[0];
        return first.Length > 0 && char.IsAsciiDigit(first[0]) && first.All(character => char.IsAsciiDigit(character) || character is ',' or '.')
            && !(first.Length == 4 && first[..2] is "19" or "20");
    }

    // "tests pass: 606" is a verb, "wifi pass:", "login: admin pass:" and "1. pass:" are labels: only the word before tells them apart.
    private static bool IsPassVerb(Match match, CopyText copy)
    {
        var colon = match.Groups["explicit"];
        if (!match.Groups["pw"].Value.Equals("pass", StringComparison.Ordinal) || match.Groups["suffix"].Length > 0
            || colon.Value != ":" || match.Groups["next"].Success
            || colon.Index + 1 >= copy.Text.Length || copy.Text[colon.Index + 1] is not (' ' or '\t')
            || match.Index == 0 || copy.Text[match.Index - 1] is not (' ' or '\t'))
        {
            return false;
        }

        var end = match.Index - 1;
        while (end > 0 && copy.Text[end - 1] is ' ' or '\t')
        {
            end--;
        }

        var start = end;
        while (start > 0 && !char.IsWhiteSpace(copy.Text[start - 1]))
        {
            start--;
        }

        return PassingSubjects.Contains(copy.Text[start..end]);
    }

    // "password: correct horse battery 42 staple": three to eight words standing alone after an explicit password label, one
    // of them holding a digit or a symbol. Words alone ("rotate monthly please") read as a sentence; they are left to the
    // layer that asks before sending (DOP-81).
    private static bool IsPassphrase(string value)
    {
        var words = value.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 3 and <= 8
            && value.Trim().Length <= 64
            && !value.TrimEnd().EndsWith('.')
            && words.All(word => PassphraseWord().IsMatch(word) && !PassphraseDenyWords.Contains(word))
            && words.Any(word => word.Any(character => !char.IsLetter(character) && character is not ('\'' or '-')))
            && words.Count(word => ProseWords.Contains(word) && !PassphraseGlueWords.Contains(word)) < 2
            && IsPassword(value);
    }

    // A token that cannot be a word or a name: a password holding a symbol, or 12 characters of three classes.
    private static bool IsStrongToken(string value) =>
        IsPassword(value) && (value.Any(character => !char.IsLetterOrDigit(character)) || (value.Length >= MinimumSingleClassPasswordLength && Classes(value, countSeparators: false) >= 3));

    // With no separator, only a token that cannot be a word: 8 characters, 3 classes, letters and digits; not a path, URL,
    // date, version or algorithm name.
    private static bool IsStrictToken(string value)
    {
        value = value.TrimEnd('.', ',', ';', ':');
        return value.Length >= 8
            && Classes(value, countSeparators: false) >= 3
            && value.Any(char.IsAsciiLetter)
            && value.Any(char.IsAsciiDigit)
            && !value.Contains('/', StringComparison.Ordinal)
            && !value.Contains('\\', StringComparison.Ordinal)
            && !VersionOrDate().IsMatch(value)
            && !AlgorithmName().IsMatch(value)
            && !IsNotAValue(value);
    }

    // "[parameters('x')]", "{ get; set; }": an opening bracket that closes is code or an expression; "[Fk9\u2026!" never closes.
    private static bool IsBracketed(string value)
    {
        if (value.Length < 2 || value[0] is not ('[' or '(' or '{'))
        {
            return false;
        }

        var depth = 0;
        foreach (var character in value)
        {
            depth += character is '[' or '(' or '{' ? 1 : character is ']' or ')' or '}' ? -1 : 0;
            if (depth == 0)
            {
                return true;
            }
        }

        return false;
    }

    // "ct)).Value;": more closers than openers means the value is the tail of a call around it.
    private static bool HasUnmatchedCloser(string value)
    {
        var (parentheses, brackets) = (0, 0);
        foreach (var character in value)
        {
            parentheses += character switch { '(' => 1, ')' => -1, _ => 0 };
            brackets += character switch { '[' => 1, ']' => -1, _ => 0 };
        }

        return parentheses < 0 || brackets < 0;
    }

    // "{ Password = null }": a closer whose opener sits before the value belongs to the code around it.
    private static string WithoutUnmatchedClosers(string value)
    {
        while (value.Length > 0 && value[^1] is ')' or '}' or ']' && value.Count(character => character == Opener(value[^1])) < value.Count(character => character == value[^1]))
        {
            value = value[..^1].TrimEnd();
        }

        return value;

        static char Opener(char closer) => closer switch { ')' => '(', '}' => '{', _ => '[' };
    }

    private static (int Start, int Length)? JudgeConnectionString(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        var text = value.Value.TrimEnd();
        var braced = match.Groups["braced"].Success;
        var accepted = (match.Groups["lead"].Success || (match.Groups["trail"].Success && ConnectionStringNextField().IsMatch(copy.Text, match.Index + match.Length)))
            && text.Length > 0
            && !(braced ? IsTemplateName(text) : IsNotAValue(text))
            && text.Distinct().Skip(1).Any();
        return accepted ? (value.Index, text.Length) : null;
    }

    // "value" alone is any field; a key read from Azure ("az storage account keys list") has a key name beside it.
    private static (int Start, int Length)? JudgeAzureKey(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        if (!HasMixedAlphabet(value.Value))
        {
            return null;
        }

        if (match.Value.StartsWith("value", StringComparison.OrdinalIgnoreCase))
        {
            var before = copy.Text.AsSpan(Math.Max(0, match.Index - 256), Math.Min(256, match.Index));
            if (!before.Contains("key", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return (value.Index, value.Length);
    }

    // "key1", "functionKey": 32 hexadecimal characters are a key there (API Management, Cognitive Services, Twilio).
    private static (int Start, int Length)? JudgeKeyField(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        var suffix = match.Groups["suffix"].Value;
        return value.Success && !IsCodeExpression(value.Value) && (IsStrong(value.Value) || (suffix.All(char.IsAsciiDigit) && HexKey().IsMatch(value.Value))) ? (value.Index, value.Length) : null;
    }

    // keytool's -storepass and -keypass, openssl's -passin and -passout: "pass" ends the flag rather than starting a word.
    private static (int Start, int Length)? JudgeFlag(Match match, CopyText copy)
    {
        var flag = match.Groups["flag"].Value.TrimStart('-');
        var keyword = Keyword.OfName(flag)
            ?? (flag.EndsWith("pass", StringComparison.OrdinalIgnoreCase) || flag.Equals("passin", StringComparison.OrdinalIgnoreCase) || flag.Equals("passout", StringComparison.OrdinalIgnoreCase)
                ? Keyword.Password
                : null);
        var value = match.Groups["value"];
        return keyword is not null && value.Success && !IsOption(value.Value) && keyword.Accepts(value.Value) ? (value.Index, value.Length) : null;
    }

    private static bool IsOption(string value) =>
        value.StartsWith('-') && value.TrimStart('-') is { Length: > 0 } bare && char.IsAsciiLetter(bare[0]) && bare.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    /// <summary>A flag that means a password only on the command line of some tools: mysql's -p, sshpass's -p, openssl's -k.</summary>
    private static Judge OnLineAfter(Regex command) =>
        (match, copy) => match.Groups["value"] is { Success: true } value
            && copy.CommandBefore(command, match.Index)
            && Keyword.Password.Accepts(value.Value)
                ? (value.Index, value.Length)
                : null;

    // { name: 'DB_PASSWORD', slotSetting: false, value: '\u2026' }, {value: \u2026, name: \u2026}, <add value="\u2026" key="\u2026"/>,
    // <input type="password" value="\u2026">, and a YAML list item with its value before its name.
    private static IEnumerable<(int Start, int Length)?> FieldGroups(CopyText copy)
    {
        foreach (Match group in FieldGroup().Matches(copy.Text))
        {
            // Every value ValueField reads is named "value".
            if (!copy.Text.AsSpan(group.Index, group.Length).Contains("value", StringComparison.OrdinalIgnoreCase))
            {
                yield return null;
                continue;
            }

            var span = group.Value;
            var keyword = PasswordInputType().IsMatch(span) ? Keyword.Password
                : NameField().Match(span) is { Success: true } name ? Keyword.OfName(name.Groups["name"].Value)
                : null;
            if (keyword is null || ValueField().Match(span) is not { Success: true } value)
            {
                yield return null;
                continue;
            }

            yield return JudgeValue(value.Groups["q"], value.Groups["value"], keyword, ValueContext.Explicit) is var (start, length)
                ? (group.Index + start, length)
                : null;
        }
    }

    // One pass over the JSON objects of the text: a "value" is judged by the "name", "key" or Key Vault secret id beside it,
    // or else by the nearest parent property that names a secret, as ScanJson does ({"credentials": {"prod": {"value": "X"}}}).
    private static IEnumerable<(int Start, int Length)?> ObjectValues(CopyText copy)
    {
        var text = copy.Text;
        var objects = new Stack<ObjectFields>();
        for (var at = 0; at < text.Length; at++)
        {
            switch (text[at])
            {
                case '{':
                    var opener = PropertyNameBefore(text, at);
                    var named = opener is not null && EndsWithKeyword(opener) ? Keyword.OfName(opener) : null;
                    objects.Push(new ObjectFields
                    {
                        Inherited = named ?? (objects.Count > 0 ? objects.Peek().Inherited?.Nested : null),
                        Direct = named is not null,
                    });
                    break;
                case '}' when objects.Count > 0:
                    var closed = objects.Pop();
                    foreach (var value in closed.Values)
                    {
                        yield return closed.Holds(text.Substring(value.Start, value.Length)) ? value : null;
                    }

                    break;
                case '"':
                    var property = JsonStringPropertyAt().Match(text, at);
                    if (property.Success && property.Index == at && objects.Count > 0)
                    {
                        var fields = objects.Peek();
                        var name = property.Groups["name"].Value;
                        var content = property.Groups["q"];
                        if (name is "value" or "Value")
                        {
                            fields.Values.Add((content.Index, content.Length));
                        }
                        else if (name is "name" or "Name" or "key" or "Key" && fields.Keyword is null)
                        {
                            fields.Keyword = Keyword.OfName(content.Value);
                        }
                        else if (name == "id" && KeyVaultSecretUrl().IsMatch(content.Value))
                        {
                            fields.Keyword = Keyword.AnyValue;
                        }

                        at = property.Index + property.Length - 1;
                    }
                    else
                    {
                        at = EndOfString(text, at);
                    }

                    break;
                default:
                    break;
            }
        }

        // A text cut off before its closing braces still says which values its objects hold.
        foreach (var open in objects)
        {
            foreach (var value in open.Values)
            {
                yield return open.Holds(text.Substring(value.Start, value.Length)) ? value : null;
            }
        }
    }

    private static string? PropertyNameBefore(string text, int open)
    {
        var at = SkipBlanksBack(text, open - 1);
        if (at < 0 || text[at] != ':')
        {
            return null;
        }

        at = SkipBlanksBack(text, at - 1);
        if (at < 1 || text[at] != '"')
        {
            return null;
        }

        var start = text.LastIndexOf('"', at - 1, Math.Min(at, LongestFieldName + 1));
        return start < 0 ? null : text[(start + 1)..at];
    }

    private static int SkipBlanksBack(string text, int at)
    {
        var stop = Math.Max(-1, at - LongestFieldName);
        while (at > stop && char.IsWhiteSpace(text[at]))
        {
            at--;
        }

        return at;
    }

    private static int EndOfString(string text, int open)
    {
        for (var at = open + 1; at < text.Length; at++)
        {
            if (text[at] == '\\')
            {
                at++;
            }
            else if (text[at] is '"' or '\n')
            {
                return at;
            }
        }

        return text.Length;
    }

    // Terraform state lists, after an instance's attributes, the ones that are sensitive. One pass: the string properties
    // since the previous list are kept, and each list names which of them to judge.
    private static IEnumerable<(int Start, int Length)?> TerraformSensitiveValues(CopyText copy)
    {
        var text = copy.Text;
        var properties = new List<(string Name, int Start, int Length)>();
        var at = 0;
        foreach (Match list in TerraformSensitiveAttributes().Matches(text))
        {
            properties.Clear();
            for (var property = JsonStringProperty().Match(text, at); property.Success && property.Index < list.Index; property = property.NextMatch())
            {
                properties.Add((property.Groups["name"].Value, property.Groups["q"].Index, property.Groups["q"].Length));
            }

            var start = list.Index + list.Length;
            var close = text.IndexOf(']', start);
            var end = Math.Min(close < 0 ? text.Length : close, start + TerraformPathReach);
            var names = TerraformAttributePath().Matches(text[start..end])
                .Select(path => path.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
            foreach (var (name, valueStart, length) in properties)
            {
                var secret = text.Substring(valueStart, length);
                if (names.Contains(name) && Keyword.AnyValue.Accepts(secret))
                {
                    yield return (valueStart, length);
                }
            }

            yield return null;
            at = end;
        }
    }

    // A table whose header names a password or secret column: tab or comma separated, Markdown, or fixed width with a dashed
    // rule under its header (PowerShell's Format-Table, az -o table, where a "Value" column beside "KeyName" holds keys).
    private static IEnumerable<(int Start, int Length)?> TableCells(CopyText copy)
    {
        var lines = copy.Lines;
        for (var index = 0; index + 1 < lines.Count; index++)
        {
            var headerSpan = copy.Text.AsSpan(lines[index].Start, lines[index].Length);
            var ruleSpan = copy.Text.AsSpan(lines[index + 1].Start, lines[index + 1].Length);
            if ((headerSpan.IndexOfAny(TableSeparators) < 0 && !ruleSpan.TrimStart().StartsWith("-", StringComparison.Ordinal))
                || headerSpan.IndexOfAny(ColumnNameWords) < 0)
            {
                continue;
            }

            var shape = headerSpan.Contains('|') && MarkdownRule().IsMatch(ruleSpan) ? TableShape.Markdown
                : DashRule().IsMatch(ruleSpan) ? TableShape.Fixed
                : headerSpan.Contains('\t') ? TableShape.Tabs
                : headerSpan.Contains(';') ? TableShape.Semicolons
                : headerSpan.Contains(',') ? TableShape.Commas
                : TableShape.None;
            if (shape == TableShape.None || (shape != TableShape.Fixed && !MayBeHeader(headerSpan)))
            {
                continue;
            }

            var firstRow = index + (shape is TableShape.Markdown or TableShape.Fixed ? 2 : 1);
            var rowSeparator = shape switch { TableShape.Markdown => '|', TableShape.Tabs => '\t', TableShape.Semicolons => ';', TableShape.Commas => ',', _ => ' ' };
            if (firstRow >= lines.Count || copy.Text.AsSpan(lines[firstRow].Start, lines[firstRow].Length) is var firstLine && (firstLine.Trim().IsEmpty || !firstLine.Contains(rowSeparator)))
            {
                continue;
            }

            List<FixedLayout>? layouts = null;
            List<string>? names;
            int headerCellCount;
            if (shape == TableShape.Fixed)
            {
                (layouts, names) = FixedHeader(copy, index);
                headerCellCount = names?.Count ?? 0;
            }
            else
            {
                var headerCells = Cells(copy.Line(index), shape, lines[index].Start);
                names = HeaderNames(copy.Text, headerCells, shape);
                headerCellCount = headerCells.Count;
            }

            if (names is null)
            {
                continue;
            }

            // Get-ChildItem Env: and Format-Table print a "Name" column and a "Value" column: each row's name says what its value is.
            var nameColumn = names.FindIndex(name => name.Equals("Name", StringComparison.OrdinalIgnoreCase));
            var valueColumn = names.FindIndex(name => name.Equals("Value", StringComparison.OrdinalIgnoreCase));
            var namedRows = nameColumn >= 0 && valueColumn > nameColumn;

            var keyNamed = names.Any(name => name.Equals("KeyName", StringComparison.OrdinalIgnoreCase) || name.Equals("Key", StringComparison.OrdinalIgnoreCase));
            var keywords = names
                .Select(name => KeyColumn().IsMatch(name) || (keyNamed && name.Equals("Value", StringComparison.OrdinalIgnoreCase)) ? Keyword.Strong : Keyword.OfName(name))
                .ToList();
            if (keywords.All(keyword => keyword is null) && !namedRows)
            {
                continue;
            }

            var separator = rowSeparator;
            var row = firstRow;
            var pastBareLine = false;
            for (; row < lines.Count && row < index + MostTableRows; row++)
            {
                var line = copy.Line(row);
                if (line.Trim().Length == 0)
                {
                    break;
                }

                // A "..." or "[truncated]" line under a fixed-width table marks rows left out: rows can follow it.
                if (!line.Contains(separator))
                {
                    if (shape == TableShape.Fixed)
                    {
                        pastBareLine = true;
                        continue;
                    }

                    break;
                }

                var cells = layouts is not null ? FixedRow(copy, row, layouts, namedRows ? nameColumn : -1, pastBareLine) : Cells(line, shape, lines[row].Start);
                if (cells is null)
                {
                    continue;
                }

                if (shape == TableShape.Commas && cells.Count != headerCellCount)
                {
                    break;
                }

                var name = namedRows && nameColumn < cells.Count ? CellText(copy.Text, cells[nameColumn]) : null;

                var rowKeyword = name is null ? null : Keyword.OfName(name);
                for (var column = 0; column < keywords.Count && column < cells.Count; column++)
                {
                    if ((column == valueColumn && rowKeyword is not null ? rowKeyword : keywords[column]) is not { } keyword)
                    {
                        continue;
                    }

                    var (start, length) = Trimmed(copy.Text, cells[column]);
                    var cell = copy.Text.Substring(start, length);
                    yield return cell.Length > 0 && !IsProse(cell) && !IsCodeExpression(cell) && (keyword.Accepts(cell) || keyword.AcceptsWord(cell))
                        ? (start, length)
                        : null;
                }
            }

            index = row - 1;
        }
    }

    private static List<(int Start, int Length)> Cells(string line, TableShape shape, int lineStart)
    {
        var body = line.TrimEnd('\r');
        var cells = new List<(int Start, int Length)>();
        if (shape == TableShape.Fixed)
        {
            for (var at = 0; at < body.Length;)
            {
                while (at < body.Length && body[at] is ' ' or '\t')
                {
                    at++;
                }

                var start = at;
                while (at < body.Length && body[at] is not (' ' or '\t'))
                {
                    at++;
                }

                if (at > start)
                {
                    cells.Add((lineStart + start, at - start));
                }
            }

            return cells;
        }

        var separator = shape switch { TableShape.Markdown => '|', TableShape.Tabs => '\t', TableShape.Semicolons => ';', _ => ',' };
        var first = 0;
        if (shape == TableShape.Markdown)
        {
            first = body.Length - body.TrimStart().Length;
            first += first < body.Length && body[first] == '|' ? 1 : 0;
            body = body.TrimEnd();
            body = body.EndsWith('|') ? body[..^1] : body;
        }

        for (var at = first; at <= body.Length;)
        {
            var end = body.IndexOf(separator, at);
            end = end < 0 ? body.Length : end;
            cells.Add((lineStart + at, end - at));
            at = end + 1;
        }

        return cells;
    }

    private static List<string>? HeaderNames(string text, List<(int Start, int Length)> cells, TableShape shape)
    {
        var names = cells.ConvertAll(cell => CellText(text, cell).Trim('*', '`', '"', '?', ':').Trim());
        // "getConnection(url, user, password)" is a call's arguments split at its commas; "Notes (see below", "Owner(s)" and a
        // secret's own cell, "password(prod", are still columns.
        return names.Count < 2 || !names.All(name => name.Length == 0 || name == "#" || ColumnName().IsMatch(name))
            || names.Any(name => OpensACall(name) && Keyword.OfName(name) is null or { NameLike: true })
            || (shape == TableShape.Commas && names.Any(name => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MostColumnNameWords))
            ? null
            : names;
    }

    private static bool OpensACall(string name)
    {
        for (var open = name.Length > 1 ? name.IndexOf('(', 1) : -1; open > 0; open = name.IndexOf('(', open + 1))
        {
            if ((char.IsLetterOrDigit(name[open - 1]) || name[open - 1] == '_') && name.IndexOf(')', open) < 0)
            {
                return true;
            }
        }

        return false;
    }

    // Format-Table pads by the characters as written, but a rule led by an invisible character, or a name padded to its visible
    // width, lines up only by the copy's own columns; a copy keeping escape bytes as text has only the scanned text's.
    private static (List<FixedLayout>? Layouts, List<string>? Names) FixedHeader(CopyText copy, int header)
    {
        var (ruleStart, ruleLength) = copy.Lines[header + 1];
        var rule = Cells(copy.Text.Substring(ruleStart, ruleLength), TableShape.Fixed, ruleStart);
        var own = rule.ConvertAll(cell => cell.Start - ruleStart);
        List<FixedLayout> layouts = copy.HasOwnColumns ? [new(own, ByScannedColumns: false)] : [];
        if (copy.HasScannedColumns)
        {
            var scanned = rule.ConvertAll(cell => copy.ColumnOf(cell.Start, ruleStart));
            layouts.Add(new(scanned, ByScannedColumns: true));
            if (copy.HasOwnColumns && !scanned.SequenceEqual(own))
            {
                layouts.Add(new(own, ByScannedColumns: true));
            }
        }

        var lineStart = copy.Lines[header].Start;
        var read = layouts.ConvertAll(layout =>
        {
            var cells = FixedSpans(copy, header, layout);
            return (Layout: layout, Names: HeaderNames(copy.Text, cells, TableShape.Fixed), Fit: FitOf(copy.Text, lineStart, cells));
        });
        var chosen = read.FindIndex(candidate => candidate.Names is not null && candidate.Fit != ColumnFit.Split);
        chosen = chosen >= 0 ? chosen : read.FindIndex(candidate => candidate.Names is not null);
        if (chosen < 0 || read[chosen].Names is not { } names)
        {
            return (null, null);
        }

        List<FixedLayout> lined = [read[chosen].Layout];
        lined.AddRange(read.Where((candidate, at) => at != chosen && candidate.Names?.SequenceEqual(names) == true).Select(candidate => candidate.Layout));
        return (lined, names);
    }

    // The header's layout reads any row, even one it splits ("administrator" run into the next column); another only a row padded
    // as Format-Table pads one or named as a name is, as prose holding an invisible character lines up by scanned columns.
    private static List<(int Start, int Length)>? FixedRow(CopyText copy, int row, List<FixedLayout> layouts, int nameColumn, bool pastBareLine)
    {
        var lineStart = copy.Lines[row].Start;
        var first = FixedSpans(copy, row, layouts[0]);
        for (var layout = 0; layout < layouts.Count; layout++)
        {
            var cells = layout == 0 ? first : FixedSpans(copy, row, layouts[layout]);
            var fit = FitOf(copy.Text, lineStart, cells);
            if (fit != ColumnFit.Split
                && (layout == 0 || (fit == ColumnFit.Exact && (IsPadded(copy.Text, lineStart, cells) || HasANameCell(copy.Text, cells, nameColumn))))
                && ReadsAsRow(copy.Text, cells, nameColumn, pastBareLine))
            {
                return cells;
            }
        }

        return ReadsAsRow(copy.Text, first, nameColumn, pastBareLine) ? first : null;
    }

    // A line of prose in a Name/Value table is passed over, not taken as its end: rows can follow it. A name of many words is
    // a row's only when the next column's text starts at its dashes, as a padded or cut name leaves it.
    private static bool ReadsAsRow(string text, List<(int Start, int Length)> cells, int nameColumn, bool pastBareLine) =>
        nameColumn < 0 || nameColumn >= cells.Count
        || CellText(text, cells[nameColumn]).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Length <= MostColumnNameWords
        || StartsAtItsColumn(text, cells, nameColumn + 1, pastBareLine);

    private static bool IsPadded(string text, int lineStart, List<(int Start, int Length)> cells) =>
        cells.TrueForAll(cell => cell.Start <= lineStart || text.AsSpan(cell.Start, cell.Length).IsWhiteSpace()
            || IsCutAtColumn(text, cell) || IsCutBefore(text, cell) || HasBlanksBefore(text, cell.Start, MostSpacesInProse + 1));

    private static bool HasANameCell(string text, List<(int Start, int Length)> cells, int nameColumn) =>
        nameColumn >= 0 && nameColumn < cells.Count && CellText(text, cells[nameColumn]) is { Length: > 0 } name && LooksLikeAName(name);

    // A row's name capitalizes its long words or writes them as identifiers, and holds no sentence word; a chat line ("Rotate
    // production DB passwords monthly", "Do not share the root password") misses one or both.
    private static bool LooksLikeAName(string name) =>
        name.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(word => word.Trim(',', ';', ':', '.', '"'))
            .All(word => !SentenceWords.Contains(word)
                && (word.Count(char.IsLetter) <= LongestShortNameWord || char.IsUpper(word[0]) || IsIdentifierWord(word)));

    private static bool IsIdentifierWord(string word) =>
        word.Contains('_', StringComparison.Ordinal) || word.Any(char.IsDigit) || word.Skip(1).Any(char.IsUpper);

    private static bool HasBlanksBefore(string text, int at, int count) =>
        at >= count && text.AsSpan(at - count, count).IndexOfAnyExcept(' ', '\t') < 0;

    // A fixed-width cell runs from its column's dashes to the next column's; the last one to the end of the line.
    private static List<(int Start, int Length)> FixedSpans(CopyText copy, int line, FixedLayout layout)
    {
        var (lineStart, length) = copy.Lines[line];
        var lineEnd = lineStart + copy.Text.AsSpan(lineStart, length).TrimEnd('\r').Length;
        var columns = layout.Columns;
        var starts = new int[columns.Count];
        var at = lineStart;
        for (var column = 0; column < columns.Count; column++)
        {
            starts[column] = at = layout.ByScannedColumns
                ? copy.AtColumn(lineStart, lineEnd, columns[column], at)
                : Math.Max(at, Math.Min(lineEnd, lineStart + columns[column]));
        }

        var cells = new List<(int Start, int Length)>(columns.Count);
        for (var column = 0; column < columns.Count; column++)
        {
            var end = column + 1 < columns.Count ? starts[column + 1] : lineEnd;
            cells.Add((starts[column], Math.Max(0, end - starts[column])));
        }

        return cells;
    }

    private static ColumnFit FitOf(string text, int lineStart, List<(int Start, int Length)> cells)
    {
        var fit = ColumnFit.Exact;
        foreach (var cell in cells)
        {
            if (cell.Start <= lineStart || text.AsSpan(cell.Start, cell.Length).IsWhiteSpace() || IsCutAtColumn(text, cell))
            {
                continue;
            }

            if (char.IsWhiteSpace(text[cell.Start]))
            {
                fit = ColumnFit.Whole;
            }
            else if (!char.IsWhiteSpace(text[cell.Start - 1]))
            {
                return ColumnFit.Split;
            }
        }

        return fit;
    }

    // Past a line with no blank the table may have ended and prose can line a word up with a column: there a name must be cut to
    // it, padded wider than a sentence's two spaces, or fill it to Format-Table's one blank and look like a name.
    private static bool StartsAtItsColumn(string text, List<(int Start, int Length)> cells, int next, bool pastBareLine)
    {
        if (next >= cells.Count)
        {
            return false;
        }

        var cell = cells[next];
        if (IsCutAtColumn(text, cell) || IsCutBefore(text, cell))
        {
            return true;
        }

        if (cell.Length == 0 || char.IsWhiteSpace(text[cell.Start]) || !HasBlanksBefore(text, cell.Start, 1))
        {
            return false;
        }

        return !pastBareLine || HasBlanksBefore(text, cell.Start, MostSpacesInProse + 1)
            || (!HasBlanksBefore(text, cell.Start, 2) && LooksLikeAName(CellText(text, cells[next - 1])));
    }

    // The readable copy's NFKC turns the "…" ending a name cut to its column into "...", two characters wider.
    private static bool IsCutAtColumn(string text, (int Start, int Length) cell) =>
        cell.Length > 2 && cell.Start >= 2 && text.AsSpan(cell.Start - 2, 3).SequenceEqual("...")
        && text[cell.Start + 1] is ' ' or '\t' && !char.IsWhiteSpace(text[cell.Start + 2]);

    private static bool IsCutBefore(string text, (int Start, int Length) cell) =>
        cell.Length > 0 && cell.Start >= 4 && text.AsSpan(cell.Start - 4, 4).SequenceEqual("... ") && !char.IsWhiteSpace(text[cell.Start]);

    private static string CellText(string text, (int Start, int Length) cell)
    {
        var (start, length) = Trimmed(text, cell);
        return text.Substring(start, length);
    }

    private static (int Start, int Length) Trimmed(string text, (int Start, int Length) cell)
    {
        var (start, length) = cell;
        while (length > 0 && char.IsWhiteSpace(text[start]))
        {
            start++;
            length--;
        }

        while (length > 0 && char.IsWhiteSpace(text[start + length - 1]))
        {
            length--;
        }

        return (start, length);
    }

    // ["mysql", "-u", "root", "-p", "\u2026"]: the first string names the command, which says which flags carry a password.
    private static IEnumerable<(int Start, int Length)?> ArgumentArrays(CopyText copy)
    {
        var text = copy.Text;
        for (var at = text.IndexOf('[', StringComparison.Ordinal); at >= 0 && at < text.Length; at = text.IndexOf('[', at + 1))
        {
            var arguments = StringArray(text, at);
            if (arguments.Count < 2)
            {
                continue;
            }

            var command = CommandName(text.Substring(arguments[0].Start, arguments[0].Length));
            for (var index = 1; index < arguments.Count; index++)
            {
                var flag = text.Substring(arguments[index - 1].Start, arguments[index - 1].Length);
                var keyword = Keyword.OfFlag(flag) ?? (index > 1 ? ArgumentFlag(command, flag) : null);
                if (keyword is null)
                {
                    continue;
                }

                var value = text.Substring(arguments[index].Start, arguments[index].Length);
                yield return keyword.Accepts(value) || keyword.AcceptsWord(value) ? arguments[index] : null;
            }

            at = arguments[^1].Start + arguments[^1].Length;
        }
    }

    /// <summary>The strings of a JSON-style array of strings opening at <paramref name="open"/>, as written (escapes kept).</summary>
    private static List<(int Start, int Length)> StringArray(string text, int open)
    {
        var strings = new List<(int Start, int Length)>();
        var at = SkipBlanks(text, open + 1);
        while (strings.Count < MostArguments && at < text.Length && text[at] == '"')
        {
            var start = ++at;
            while (at < text.Length && at - start <= LongestArgument && text[at] is not ('"' or '\r' or '\n'))
            {
                at += text[at] == '\\' ? 2 : 1;
            }

            if (at >= text.Length || text[at] != '"')
            {
                break;
            }

            strings.Add((start, at - start));
            at = SkipBlanks(text, at + 1);
            if (at >= text.Length || text[at] != ',')
            {
                break;
            }

            at = SkipBlanks(text, at + 1);
        }

        return strings;
    }

    private static int SkipBlanks(string text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t' or '\r' or '\n')
        {
            at++;
        }

        return at;
    }

    private static string CommandName(string argument)
    {
        var name = argument[(argument.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static Keyword? ArgumentFlag(string command, string flag) =>
        PasswordFlagsByCommand.TryGetValue(command, out var passwordFlags) && passwordFlags.Contains(flag, StringComparer.Ordinal) ? Keyword.Password
        : UserFlagsByCommand.TryGetValue(command, out var userFlags) && userFlags.Contains(flag, StringComparer.Ordinal) ? Keyword.UserAndPassword
        : null;

    // A private member counts only inside a JSON Web Key: its "kty" is near, as a key is a small object.
    private static (int Start, int Length)? JudgeJwkMember(Match match, CopyText copy)
    {
        var from = Math.Max(0, match.Index - JwkReach);
        var to = Math.Min(copy.Text.Length, match.Index + JwkReach);
        var value = match.Groups["value"];
        return copy.Text.AsSpan(from, to - from).Contains("\"kty\"", StringComparison.Ordinal) ? (value.Index, value.Length) : null;
    }

    // An opaque token after "Bearer" may hold no digit; a PascalCase name there is code ("Bearer AuthenticationHandler").
    private static bool IsBearerToken(string value) =>
        !IsNotAValue(value)
        && (value.Any(char.IsAsciiDigit)
            || (value.Any(char.IsAsciiLetterUpper) && value.Any(char.IsAsciiLetterLower) && Entropy(value) >= MinimumStrongEntropy && !PascalCaseName().IsMatch(value)));

    // With no separator after "token" or "key", only what a machine makes: long, mixed and random, not an id, a name, a
    // fingerprint ("SHA256:…") or a short hexadecimal digest.
    private static bool IsMachineToken(string value)
    {
        value = value.TrimEnd('.', ',', ';', ':');
        return value.Length >= MinimumMachineTokenLength
            && Classes(value, countSeparators: false) >= 2
            && Entropy(value) >= MinimumStrongEntropy
            && !IsNotAValue(value)
            && !GuidShaped().IsMatch(value)
            && !IdentifierShaped().IsMatch(value)
            && !value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)
            && !(value.Length < MinimumHexKeyLength && value.All(char.IsAsciiHexDigit))
            && !value.Contains("://", StringComparison.Ordinal)
            && !value.Contains('\\', StringComparison.Ordinal);
    }

    // "idempotency key \u2026", "host key SHA256:\u2026": a database, cache or SSH key is named by the word before it.
    private static (int Start, int Length)? JudgeMachineToken(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        return !NonSecretKeyQualifiers.Contains(PreviousWord(copy.Text, match.Index)) && IsMachineToken(value.Value) ? (value.Index, value.Length) : null;
    }

    private static string PreviousWord(string text, int at)
    {
        var end = at;
        while (end > 0 && text[end - 1] is ' ' or '\t')
        {
            end--;
        }

        var start = end;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '-'))
        {
            start--;
        }

        return text[start..end];
    }

    // packages.lock.json and package-lock.json hold 64-byte hashes in base64, the length of an Azure key.
    private static (int Start, int Length)? JudgeBareAccountKey(Match match, CopyText copy) =>
        HasMixedAlphabet(match.Value) && !HashFieldBefore().IsMatch(copy.Text.AsSpan(Math.Max(0, match.Index - LongestHashFieldName), Math.Min(LongestHashFieldName, match.Index)))
            ? (match.Index, match.Length)
            : null;

    // "az \u2026 keys list -o tsv" prints the keys as tab-separated fields on the lines after it, beside dates and key names.
    private static IEnumerable<(int Start, int Length)?> TsvKeys(CopyText copy)
    {
        var text = copy.Text;
        foreach (Match command in KeysListAsTsv().Matches(text))
        {
            var at = command.Index + command.Length;
            for (var line = 0; line < MostTsvKeyLines && at < text.Length; line++)
            {
                at += text[at] == '\r' ? 1 : 0;
                at += at < text.Length && text[at] == '\n' ? 1 : 0;
                var end = text.IndexOf('\n', at);
                end = end < 0 ? text.Length : end;
                for (var field = at; field < end;)
                {
                    var fieldEnd = text.IndexOf('\t', field, end - field);
                    fieldEnd = fieldEnd < 0 ? end : fieldEnd;
                    var (start, length) = Trimmed(text, (field, fieldEnd - field));
                    var value = text.Substring(start, length);
                    yield return length >= MinimumTsvKeyLength && !value.Any(char.IsWhiteSpace) && !GuidShaped().IsMatch(value) && IsSecretValue(value)
                        ? (start, length)
                        : null;
                    field = fieldEnd + 1;
                }

                at = end;
            }
        }
    }

    // A ".pgpass" or "sasl_passwd" line is only read as one when the file is named on it or on one of the three lines before.
    private static (int Start, int Length)? JudgeCredentialFileLine(Match match, CopyText copy)
    {
        var from = match.Index;
        for (var line = 0; line <= LinesBeforeCredentialFile && from > 0; line++)
        {
            from = copy.Text.LastIndexOf('\n', from - 1);
            from = from < 0 ? 0 : from;
        }

        var context = copy.Text.AsSpan(from, match.Index + match.Length - from);
        var value = match.Groups["value"];
        return (context.Contains("pgpass", StringComparison.OrdinalIgnoreCase) || context.Contains("sasl_passwd", StringComparison.OrdinalIgnoreCase))
            && Keyword.Password.Accepts(value.Value)
                ? (value.Index, value.Length)
                : null;
    }

    // kubectl create secret --from-literal=NAME=value: a value under a secret's name, or a machine token under any name.
    private static (int Start, int Length)? JudgeLiteral(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        var keyword = Keyword.OfName(match.Groups["name"].Value);
        return (keyword is not null ? keyword.Accepts(value.Value) || keyword.AcceptsWord(value.Value) : IsMachineToken(value.Value)) ? (value.Index, value.Length) : null;
    }

    // "Basic {0}" -f "<base64>": PowerShell builds the header from a user and password encoded in base64.
    private static (int Start, int Length)? JudgeBasicFormat(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        return Base64Text(value.Value) is { } decoded && decoded.IndexOf(':', StringComparison.Ordinal) is var colon and > 0
            && Keyword.Password.Accepts(decoded[(colon + 1)..])
                ? (value.Index, value.Length)
                : null;
    }

    // Constructors and drivers that take a secret as a literal argument at a known place: the Azure SDK's credentials and
    // the database drivers of Java, PHP and MySQL.
    private static IEnumerable<(int Start, int Length)?> CredentialArguments(CopyText copy)
    {
        var text = copy.Text;
        foreach (Match call in CredentialCall().Matches(text))
        {
            var literals = QuotedArguments(text, call.Index + call.Length - 1);
            var name = call.Groups["name"].Value;
            var place = name switch
            {
                "AzureNamedKeyCredential" => literals.Count - 1,
                "ClientSecretCredential" => 2,
                "AzureKeyCredential" or "AzureSasCredential" => 0,
                _ => 2,
            };
            if (place < 0 || place >= literals.Count || literals[place] is not var (start, length))
            {
                yield return null;
                continue;
            }

            var literal = text.Substring(start, length);
            var accepted = name switch
            {
                "AzureKeyCredential" => (literal.Length == MinimumHexKeyLength && literal.All(char.IsAsciiHexDigit)) || (literal.Length >= MinimumLongApiKeyLength && literal.All(char.IsAsciiLetterOrDigit)),
                "AzureNamedKeyCredential" or "AzureSasCredential" or "ClientSecretCredential" => IsSecretValue(literal),
                _ => Keyword.Password.Accepts(literal),
            };
            yield return accepted ? (start, length) : null;
        }
    }

    /// <summary>The arguments of a call whose "(" is at <paramref name="open"/>: each quoted literal's inside, or null.</summary>
    private static List<(int Start, int Length)?> QuotedArguments(string text, int open)
    {
        var arguments = new List<(int Start, int Length)?>();
        var at = open + 1;
        while (arguments.Count < MostArguments && at < text.Length)
        {
            at = SkipBlanks(text, at);
            (int Start, int Length)? argument = null;
            if (at < text.Length && text[at] is '"' or '\'')
            {
                var quote = text[at];
                var start = ++at;
                while (at < text.Length && at - start <= LongestArgument && text[at] != quote && text[at] != '\n')
                {
                    at += text[at] == '\\' ? 2 : 1;
                }

                argument = at < text.Length && text[at] == quote ? (start, at - start) : null;
                at++;
            }

            var depth = 0;
            while (at < text.Length && text[at] != '\n' && (depth > 0 || text[at] is not (',' or ')')))
            {
                depth += text[at] == '(' ? 1 : text[at] == ')' ? -1 : 0;
                at++;
            }

            arguments.Add(argument);
            if (at >= text.Length || text[at] != ',')
            {
                break;
            }

            at++;
        }

        return arguments;
    }

    private static IEnumerable<(int Start, int Length)?> CookieValues(CopyText copy)
    {
        foreach (Match header in CookieHeader().Matches(copy.Text))
        {
            var pairs = header.Groups["pairs"];
            foreach (Match pair in CookiePair().Matches(pairs.Value))
            {
                var value = pair.Groups["value"];
                yield return !OrdinaryCookies.Contains(pair.Groups["name"].Value) && IsSecretValue(value.Value) ? (pairs.Index + value.Index, value.Length) : null;
            }
        }
    }

    // "here is the new password for the db", then a token alone on a later line, with up to two blank lines or a code fence
    // between: a short line that names a password and holds no value of its own. A line that is one token is rare, so the
    // search starts from those.
    private static IEnumerable<(int Start, int Length)?> ValuesOnLaterLines(CopyText copy)
    {
        var lines = copy.Lines;
        for (var index = 1; index < lines.Count; index++)
        {
            var (start, length) = Trimmed(copy.Text, lines[index]);
            if (length < MinimumSecretLength || copy.Text.AsSpan(start, length).IndexOfAny(' ', '\t') >= 0)
            {
                continue;
            }

            var label = index - 1;
            while (label > 0 && index - label <= MostLinesBeforeValue && IsBlankOrFence(copy.Line(label)))
            {
                label--;
            }

            var candidate = copy.Text.Substring(start, length);
            yield return label < index && IsPasswordLabelLine(copy.Line(label)) && IsStrictToken(candidate) ? (start, length) : null;
        }
    }

    private static bool IsPasswordLabelLine(string line)
    {
        var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > MostLabelWords || IsBlankOrFence(line))
        {
            return false;
        }

        // A password word joined to a name or path names nothing ("forceChangePasswordNextSignIn", "C:\secrets\password.txt"),
        // unless an earlier one named its state: "pwd_last_set yesterday; db-password" lists the password beside its state.
        var first = KeywordInNameMatch(line);
        var pastState = false;
        for (var keyword = first; keyword.Success; keyword = keyword.NextMatch())
        {
            if (!keyword.Groups["pw"].Success)
            {
                continue;
            }

            var attached = AttachedName(line, keyword.Index + keyword.Length);
            var next = NextWord(line, keyword.Index + keyword.Length).ToLowerInvariant();
            var state = NamesAState(attached);
            if (!state && !NameSuffixSet.Contains(next))
            {
                if (keyword == first || pastState || !(char.IsLetterOrDigit(line[keyword.Index - 1]) || line[keyword.Index - 1] is '-' or '_' or '/' or '\\' or '.'))
                {
                    return !words.Any(IsStrictToken);
                }
            }
            else
            {
                pastState |= state || StateWords.Contains(next);
            }
        }

        return false;
    }

    private static string AttachedName(string text, int at)
    {
        var end = at;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or '-' or '.'))
        {
            end++;
        }

        return text[at..end];
    }

    private static bool IsBlankOrFence(string line) => line.Trim().Length == 0 || CodeFence().IsMatch(line);

    private static string NextWord(string text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t' or '_' or '-' or '.')
        {
            at++;
        }

        var start = at;
        while (at < text.Length && char.IsLetter(text[at]))
        {
            at++;
        }

        return text[start..at];
    }

    // "X is the sa password", "X es la contrase\u00F1a del sa", "X was the new admin password": a strong token, then only
    // copulas, articles and a few qualifiers, then the keyword. Not when the keyword goes on to name a field ("password
    // policy") or the token is a label ("sshd[1203]: Failed password").
    private static IEnumerable<(int Start, int Length)?> ValuesBeforeKeywords(CopyText copy)
    {
        var text = copy.Text;
        foreach (Match keyword in PasswordWordAfterBlank().Matches(text))
        {
            if (NameSuffixSet.Contains(NextWord(text, keyword.Index + keyword.Length).ToLowerInvariant()))
            {
                continue;
            }

            var end = keyword.Index;
            for (var words = 0; words <= MostWordsBeforeKeyword; words++)
            {
                while (end > 0 && text[end - 1] is ' ' or '\t')
                {
                    end--;
                }

                var start = end;
                while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
                {
                    start--;
                }

                if (start == end)
                {
                    break;
                }

                var token = text[start..end];
                if (token.All(character => char.IsLetter(character) || character is '\'' or '-'))
                {
                    if (!WordsBeforeKeyword.Contains(token))
                    {
                        yield return null;
                        break;
                    }

                    end = start;
                    continue;
                }

                var value = token.TrimStart('"', '\'', '`', '(');
                yield return words > 0 && value.Length is >= 8 and <= 64 && !value.EndsWith(':') && value.IndexOfAny(['"', '\'', '`']) < 0
                    && IsStrictToken(value) && IsStrongToken(value)
                    ? (end - value.Length, value.Length)
                    : null;
                break;
            }
        }
    }

    // INSERT INTO Users (Name, Password) VALUES ('admin', 'X'): each quoted value judged by the column at its place.
    private static IEnumerable<(int Start, int Length)?> InsertedValues(CopyText copy)
    {
        var text = copy.Text;
        foreach (Match insert in SqlInsert().Matches(text))
        {
            var columns = insert.Groups["columns"].Value.Split(',').Select(column => column.Trim().Trim('[', ']', '"', '`')).ToList();
            var keywords = columns.Select(column => Keyword.OfName(column) is { NameLike: false } keyword ? keyword : null).ToList();
            var at = insert.Index + insert.Length;
            for (var row = 0; row < MostInsertedRows && SkipBlanks(text, at) is var open && open < text.Length && text[open] == '('; row++)
            {
                var close = ClosingParenthesis(text, open);
                var values = SqlLiterals(text, open + 1, close);
                for (var index = 0; index < keywords.Count && index < values.Count; index++)
                {
                    if (keywords[index] is not { } keyword || values[index] is not var (start, length))
                    {
                        continue;
                    }

                    var literal = text.Substring(start, length);
                    yield return keyword.Accepts(literal) || keyword.AcceptsWord(literal) ? (start, length) : null;
                }

                at = SkipBlanks(text, Math.Min(text.Length, close + 1));
                if (at >= text.Length || text[at] != ',')
                {
                    break;
                }

                at++;
            }
        }
    }

    private static int ClosingParenthesis(string text, int open)
    {
        var quoted = false;
        for (var at = open + 1; at < text.Length && at - open <= LongestInsertedRow; at++)
        {
            if (text[at] == '\'')
            {
                quoted = !quoted;
            }
            else if (text[at] == ')' && !quoted)
            {
                return at;
            }
        }

        return Math.Min(text.Length, open + LongestInsertedRow);
    }

    /// <summary>The values of a VALUES row in order: the inside of each quoted literal, or null for anything else.</summary>
    private static List<(int Start, int Length)?> SqlLiterals(string text, int from, int end)
    {
        var values = new List<(int Start, int Length)?>();
        for (var at = from; at <= end;)
        {
            while (at < end && text[at] is ' ' or '\t')
            {
                at++;
            }

            at += at < end && text[at] is 'N' or 'n' && at + 1 < end && text[at + 1] == '\'' ? 1 : 0;
            (int Start, int Length)? value = null;
            if (at < end && text[at] == '\'')
            {
                var start = ++at;
                while (at < end && (text[at] != '\'' || (at + 1 < end && text[at + 1] == '\'')))
                {
                    at += text[at] == '\'' ? 2 : 1;
                }

                value = (start, at - start);
                at++;
            }

            while (at < end && text[at] != ',')
            {
                at++;
            }

            values.Add(value);
            at++;
        }

        return values;
    }

    private static bool IsPassword(string value)
    {
        value = value.Trim();
        if (value.Length < MinimumPasswordLength)
        {
            return false;
        }

        var classes = Classes(value, countSeparators: true);
        return ((classes >= 2 && Entropy(value) >= MinimumPasswordEntropy)
                || (value.Length >= MinimumSingleClassPasswordLength && classes == 1 && Entropy(value) >= MinimumSingleClassPasswordEntropy && !IdentifierShaped().IsMatch(value)))
            && !IsNotAValue(value)
            && !TitleWord().IsMatch(value);
    }

    // A secret, token or key is machine-made: a name made only of letters ("order_id", "DefaultAzureCredential") is a reference,
    // and it holds no space.
    private static bool IsSecretValue(string value)
    {
        value = value.Trim().TrimEnd('.', ',', ';', ':');
        return value.Length >= MinimumSecretLength
            && Classes(value, countSeparators: true) >= 2
            && Entropy(value) >= MinimumSecretEntropy
            && !IsNotAValue(value)
            && !WordsOnly().IsMatch(value)
            && !UnicodeLettersOnlyName().IsMatch(value);
    }

    private static bool IsStrong(string value)
    {
        value = value.Trim();
        return value.Length >= MinimumStrongLength
            && Classes(value, countSeparators: false) >= 3
            && !value.Any(char.IsWhiteSpace)
            && Entropy(value) >= MinimumStrongEntropy
            && !IsNotAValue(value);
    }

    // KeywordInName's ignore-case match reads the Kelvin sign as "k"; an ordinal ignore-case search does not.
    private static bool HasKeywordStem(string text) => text.AsSpan().ContainsAny(KeywordStemValues) || text.Contains('\u212A', StringComparison.Ordinal);

    // A header whose cells are all column names (ColumnName, once trimmed) holds no other ASCII character.
    private static bool MayBeHeader(ReadOnlySpan<char> header)
    {
        while (header.IndexOfAnyExcept(HeaderCharacters) is var at and >= 0)
        {
            if (header[at] < 0x80)
            {
                return false;
            }

            header = header[(at + 1)..];
        }

        return true;
    }

    // CodeExpression needs one of these marks, or a leading keyword such as "new" or "await" and a blank.
    private static bool IsCodeExpression(string value)
    {
        if (value.AsSpan().IndexOfAny(CodeMarks) < 0)
        {
            var blank = value.AsSpan().IndexOfAny(' ', '\t');
            if (blank <= 0 || !CodeKeywords.Contains(value[..blank]))
            {
                return false;
            }
        }

        return CodeExpression().IsMatch(value);
    }

    private static bool HasKeywordInName(string text) => HasKeywordStem(text) && KeywordInName().IsMatch(text);

    private static Match KeywordInNameMatch(string text) => HasKeywordStem(text) ? KeywordInName().Match(text) : Match.Empty;

    // "password: sunshine": one word on its own after an explicit "password:" or "pwd=" is what the password was set to.
    private static bool IsPlainWord(string value)
    {
        value = value.Trim();
        return value.Length >= MinimumWordPasswordLength
            && !value.Any(char.IsWhiteSpace)
            && value[^1] is not (',' or ')' or '(')
            && !IsNotAValue(value)
            && !LabelWords.Contains(value)
            && !HasKeywordInName(value)
            && !IsCodeExpression(value);
    }

    /// <summary>A placeholder, a variable, a reference to code or configuration, a mask, or a URL with no password in it.</summary>
    private static bool IsNotAValue(string value)
    {
        value = value.Trim();
        return value.Length == 0
            || PlaceholderWords.Contains(value)
            || value.AsSpan().IndexOfAnyExcept(value[0]) < 0
            || IsPlaceholderName(value)
            || NotAValue().IsMatch(value)
            || UrlWithoutCredentials().IsMatch(value)
            || (LettersOnlyName().IsMatch(value.TrimEnd('.', ',', ';', ':')) && HasKeywordInName(value));
    }

    // "the one we set in the vault", "stored in Key Vault": words of a sentence or of where a secret lives. A passphrase
    // ("correct horse battery staple") has none of them.
    private static bool IsProse(string rest)
    {
        var words = rest.TrimEnd('.', '\u2026', '!', '?').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2
            && (rest.Contains(", ", StringComparison.Ordinal)
                || rest.Contains("? ", StringComparison.Ordinal)
                || words.Any(word => ProseWords.Contains(word.Trim(',', ';', ':', '(', ')', '`', '"', '\'', '*', '.')) || HasKeywordInName(word)));
    }

    private static bool IsPlaceholderName(string value) =>
        value.TrimStart().StartsWith('{') && IsTemplateName(value.Trim().TrimStart('{').TrimEnd('}').Trim());

    // "{CorrectHorseBatteryStaple}" is an ODBC value; "{password}" and "{DbPass}" are templates.
    private static bool IsTemplateName(string inner) =>
        PlaceholderWords.Contains(inner) || (inner.Length < 12 && TemplateName().IsMatch(inner));

    private static bool IsNameSuffix(string suffix)
    {
        foreach (var word in NameSuffixes)
        {
            if (EndsWithSegment(suffix, word))
            {
                return true;
            }
        }

        return false;
    }

    // "tomcat" does not end in "at", nor "android" in "id": a suffix word counts only from the start of a segment, so a name
    // ending in another word ("password_for_tomcat") still names the password itself.
    private static bool EndsWithSegment(string name, string word)
    {
        var at = name.Length;
        for (var index = word.Length - 1; index >= 0; index--)
        {
            do
            {
                at--;
            }
            while (at >= 0 && IsNameSeparator(name[at]));

            if (at < 0 || char.ToLowerInvariant(name[at]) != word[index])
            {
                return false;
            }
        }

        return at == 0 || IsSegmentStart(name, at);
    }

    // Only the segment straight after the password word, or "last" and the one after it: "password_for_reset_page" and
    // "passwordTimeMachine" name a password, "passwordLastChangedAt" and "password_updated_at" its state.
    private static bool NamesAState(string name)
    {
        var first = Segment(name, 0, out var end);
        var second = Segment(name, end, out _);
        return first.Equals("last", StringComparison.OrdinalIgnoreCase) ? StateWords.Contains(second)
            : StateWords.Contains(first) && (second.Length == 0 ? !AmbiguousStateWords.Contains(first) : StateTimeWords.Contains(second));
    }

    private static string Segment(string name, int from, out int end)
    {
        var start = from;
        while (start < name.Length && !char.IsLetterOrDigit(name[start]))
        {
            start++;
        }

        end = start;
        while (end < name.Length && char.IsLetterOrDigit(name[end]) && (end == start || !IsSegmentStart(name, end)))
        {
            end++;
        }

        return name[start..end];
    }

    private static bool IsNameSeparator(char character) => character is '_' or '-' or '.';

    private static bool IsSegmentStart(string name, int at) =>
        !char.IsLetterOrDigit(name[at - 1]) || (char.IsUpper(name[at]) && char.IsLower(name[at - 1]));

    private static bool HasMixedAlphabet(string value) =>
        value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetterUpper) && value.Any(char.IsAsciiLetterLower);

    // Separators ("-", "_", ".", "/", ":") join the words of a name; in a password any symbol counts.
    private static int Classes(string value, bool countSeparators)
    {
        bool lower = false, upper = false, digit = false, other = false;
        foreach (var character in value)
        {
            lower |= char.IsLower(character);
            upper |= char.IsUpper(character);
            digit |= char.IsDigit(character);
            other |= !char.IsLetterOrDigit(character) && (countSeparators || character is not ('-' or '_' or '.' or '/' or ':'));
        }

        return (lower ? 1 : 0) + (upper ? 1 : 0) + (digit ? 1 : 0) + (other ? 1 : 0);
    }

    // The terms are summed in the order each character first appears, so the result is the same to the last bit whatever
    // holds the counts.
    private static double Entropy(string value)
    {
        Span<int> ascii = stackalloc int[128];
        Dictionary<char, int>? others = null;
        foreach (var character in value)
        {
            if (character < 128)
            {
                ascii[character]++;
            }
            else
            {
                others ??= [];
                others[character] = others.GetValueOrDefault(character) + 1;
            }
        }

        var sum = 0.0;
        foreach (var character in value)
        {
            int count;
            if (character < 128)
            {
                count = ascii[character];
                ascii[character] = 0;
            }
            else
            {
                count = others![character];
                others[character] = 0;
            }

            if (count > 0)
            {
                var share = (double)count / value.Length;
                sum += -share * Math.Log2(share);
            }
        }

        return sum;
    }

    [GeneratedRegex(@"[ \t](?<verb>is|are|was|were|be|es|era|ser\u00E1|sera|to|a|en|como|qued\u00F3|quedo)[ \t]*:?[ \t]+(?<token>[^\s]+)|:[ \t]+(?<token>[^\s]+)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex LaterVerb();

    [GeneratedRegex(@"\G""(?<name>[^""\\\r\n]{1,128})""[ \t]*:[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""", Options, RegexTimeoutMilliseconds)]
    private static partial Regex JsonStringPropertyAt();

    [GeneratedRegex(@"^[A-Z]{12,64}$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex ShoutedWord();

    [GeneratedRegex(@"^[\p{L} ]+$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex WordsOnly();

    [GeneratedRegex(@"^[a-z][a-z0-9]*(?:-[a-z0-9]+)+[?.!,]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex ResourceName();

    [GeneratedRegex(@"^[\p{L}\p{N}'-]+$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex PassphraseWord();

    [GeneratedRegex(@"^(?:v?[0-9]+(?:\.[0-9]+){1,3}(?:[-+][\w.]+)?|[0-9]{4}-[0-9]{2}-[0-9]{2}\w*|[0-9]{1,2}/[0-9]{1,2}/[0-9]{2,4})$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex VersionOrDate();

    [GeneratedRegex(@"^\p{L}[\p{L}_.-]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UnicodeLettersOnlyName();

    [GeneratedRegex(@"^(?:primary|secondary)?key[0-9]?$", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex KeyColumn();

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} _.()/-]{0,39}$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex ColumnName();

    [GeneratedRegex(@"^(?:[A-Z][a-z]+){2,}$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex PascalCaseName();

    [GeneratedRegex(@"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex GuidShaped();

    private sealed record Detector(SecretKind Kind, string[][] Needles, Finder Find, bool TokenShape = false)
    {
        public bool MayMatch(Needles found) => Needles.All(anyOf => anyOf.Any(found.Contains));
    }

    /// <summary>
    /// Which words a copy holds, each looked up once, as most detectors share their words and a copy is long. Upper case is
    /// what an ordinal ignore-case search compares.
    /// </summary>
    private sealed class Needles(string text)
    {
        private readonly string _folded = text.ToUpperInvariant();
        private readonly Dictionary<string, bool> _found = new(StringComparer.Ordinal);

        public bool Contains(string needle)
        {
            if (!_found.TryGetValue(needle, out var found))
            {
                found = _folded.Contains(needle.ToUpperInvariant(), StringComparison.Ordinal);
                _found.Add(needle, found);
            }

            return found;
        }
    }

    /// <summary>The keyword a match or a name carries, and how strictly its value is judged.</summary>
    // "clave" is also an ordinary Spanish word ("Clave: primaria"): after it, a single plain word is never a password.
    private sealed class Keyword(bool password, bool nameLike, Func<string, bool>? accept = null, bool allowsWord = true)
    {
        public static readonly Keyword MachineToken = new(password: false, nameLike: false, value => value.Length >= MinimumMachineTokenLength && Classes(value, countSeparators: false) >= 2 && !IsNotAValue(value));

        public static readonly Keyword Password = new(password: true, nameLike: false);

        public static readonly Keyword Secret = new(password: false, nameLike: false);

        public static readonly Keyword Strong = new(password: false, nameLike: true);

        public static readonly Keyword AnyValue = new(password: false, nameLike: false, value => !IsNotAValue(value));

        public static readonly Keyword UserAndPassword = new(
            password: false,
            nameLike: false,
            value => value.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 && IsPassword(value[(colon + 1)..]));

        public bool NameLike { get; } = nameLike;

        public bool TakesPasswords => password && !NameLike && accept is null;

        // Past another name the parent may be a group of settings ({"secrets": {"region": {"value": …}}}): the value must
        // itself look secret.
        public Keyword Nested => TakesPasswords ? this : Strong;

        public bool Accepts(string value) => accept?.Invoke(value) ?? (NameLike ? IsStrong(value) : password ? IsPassword(value) : IsSecretValue(value));

        public bool AcceptsWord(string value) => password && !NameLike && accept is null && allowsWord && IsPlainWord(value);

        // "Token validation failed:" names a message, as "tokenUrl" names a field: a last qualifier word that names a state
        // or a part makes the keyword a name.
        public static Keyword Of(Match match) =>
            match.Groups["bare"].Success ? Strong
            : match.Groups["barepat"].Success ? MachineToken
            : new(
                match.Groups["pw"].Success,
                IsNameSuffix(match.Groups["suffix"].Value) || (match.Groups["word"] is { Success: true } word && NamesTheKeyword(word.Value.Trim('(', ')', '`', '.').ToLowerInvariant(), match)),
                allowsWord: !match.Groups["pw"].Value.StartsWith("clave", StringComparison.OrdinalIgnoreCase));

        // "the password used to log in is X": "used" before a verb is a participle, not the name of a field.
        private static bool NamesTheKeyword(string word, Match match) =>
            NameSuffixSet.Contains(word) && !(word == "used" && match.Groups["verb"].Success);

        public static Keyword? OfName(string name)
        {
            var match = KeywordInNameMatch(name);
            return match.Success
                ? new Keyword(match.Groups["pw"].Success, IsNameSuffix(name[(match.Index + match.Length)..]), allowsWord: !match.Value.StartsWith("clave", StringComparison.OrdinalIgnoreCase))
                : null;
        }

        public static Keyword? OfFlag(string flag)
        {
            var bare = flag.TrimStart('-');
            return bare.Length == 0 || flag.Length == bare.Length ? null : OfName(bare);
        }
    }

    private sealed class ObjectFields
    {
        public Keyword? Keyword { get; set; }

        public Keyword? Inherited { get; init; }

        public bool Direct { get; init; }

        public List<(int Start, int Length)> Values { get; } = [];

        // A single word counts beside a password name or right under it, never past another name (docs/23 §9).
        public bool Holds(string value) =>
            value.Length > 0 && ((Keyword ?? (Direct ? Inherited : null)) is { } named
                ? named.Accepts(value) || named.AcceptsWord(value)
                : Inherited?.Accepts(value) == true);
    }

    /// <summary>
    /// A copy's text, with the lines a rule asks for worked out once, and, for a copy made readable, the scanned text's columns.
    /// </summary>
    private sealed class CopyText(string text, ReadableText? readable = null)
    {
        private readonly Dictionary<Regex, Dictionary<int, int>> _commands = [];
        private int[]? _lineStarts;
        private List<(int Start, int Length)>? _lines;

        public string Text { get; } = text;

        public List<(int Start, int Length)> Lines => _lines ??= [.. LineStarts.Select((start, index) =>
            (start, (index + 1 < LineStarts.Length ? LineStarts[index + 1] - 1 : Text.Length) - start))];

        private int[] LineStarts => _lineStarts ??= FindLineStarts(Text);

        public string Line(int index) => Text.Substring(Lines[index].Start, Lines[index].Length);

        public bool HasScannedColumns => readable is not null;

        public bool HasOwnColumns => readable is not { KeepsEscapeText: true };

        // Format-Table pads by the characters as written, which the readable copy folds (a trademark sign to "TM") or drops (a
        // zero-width space, a combining mark), and not by the escape sequences that colour it: columns are the scanned text's.
        public int ColumnOf(int at, int lineStart) =>
            readable is null ? at - lineStart : ScannedColumn(readable, ScannedLineStart(readable, lineStart), at);

        /// <summary>The first place from <paramref name="from"/> on the line that stands at or past <paramref name="column"/>.</summary>
        public int AtColumn(int lineStart, int lineEnd, int column, int from)
        {
            if (readable is null)
            {
                return Math.Min(lineEnd, lineStart + column);
            }

            var scannedLineStart = ScannedLineStart(readable, lineStart);
            var at = from;
            while (at < lineEnd && ScannedColumn(readable, scannedLineStart, at) < column)
            {
                at++;
            }

            return at;
        }

        private static int ScannedColumn(ReadableText readable, int scannedLineStart, int at) =>
            readable.Width(scannedLineStart, readable.Original(at, 1).Start);

        private static int ScannedLineStart(ReadableText readable, int lineStart)
        {
            if (lineStart == 0)
            {
                return 0;
            }

            var (start, length) = readable.Original(lineStart - 1, 1);
            return start + length;
        }

        private static int[] FindLineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1))
            {
                starts.Add(at + 1);
            }

            return [.. starts];
        }

        public int LineStart(int index)
        {
            var line = Array.BinarySearch(LineStarts, index);
            return LineStarts[line >= 0 ? line : ~line - 1];
        }

        /// <summary>Whether <paramref name="command"/> starts on the line of <paramref name="index"/>, before it.</summary>
        public bool CommandBefore(Regex command, int index)
        {
            var lineStart = LineStart(index);

            if (!_commands.TryGetValue(command, out var firstByLine))
            {
                firstByLine = [];
                _commands.Add(command, firstByLine);
            }

            if (!firstByLine.TryGetValue(lineStart, out var first))
            {
                var lineEnd = Text.IndexOf('\n', lineStart);
                var found = command.Match(Text, lineStart, (lineEnd < 0 ? Text.Length : lineEnd) - lineStart);
                first = found.Success ? found.Index : int.MaxValue;
                firstByLine.Add(lineStart, first);
            }

            return first < index;
        }
    }
}
