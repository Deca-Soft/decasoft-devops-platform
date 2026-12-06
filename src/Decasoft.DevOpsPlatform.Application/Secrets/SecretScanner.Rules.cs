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
    private const int LongestKeywordAndSuffix = 48;

    private static readonly string[] KeywordStems =
        ["pass", "pw", "psw", "secret", "token", "key", "cred", "clave", "contrase", "llave", "pat", "totp", "seed"];

    /// <summary>Where each keyword of <see cref="KeywordAssignment"/> can start: the pattern is tried there and nowhere else.</summary>
    private static readonly string[] KeywordStarts =
    [
        "pass", "pw", "psw", "secret", "token", "api", "access", "private", "account", "primary", "secondary", "master", "cred",
        "clave", "contrase", "llave", "sas", "service", "validation", "decryption", "setup", "totp", "pat",
    ];

    // Each detector runs only when the text holds one of its words (one from each list): an ordinary text skips most of them.
    private static readonly Detector[] Detectors =
    [
        Rule(SecretKind.PrivateKey, PrivateKeyBlock(), Whole, [["-----begin", "putty-user-key"]], tokenShape: true),
        Rule(SecretKind.PrivateKey, UnarmoredPrivateKey(), Whole, [["b3blbnnzac1rzxktdje", "ibaak", "ibadanbgkqhkig9w0baqefaas", "mhccaqeei", "migha"]], tokenShape: true),
        Rule(SecretKind.Jwt, Jwt(), Whole, [["eyj"]], tokenShape: true),
        Rule(SecretKind.EntraClientSecret, EntraClientSecret(), Whole, [["q~"]], tokenShape: true),
        Rule(SecretKind.AzureDevOpsPat, AzureDevOpsPat(), Whole, [["azdo"]], tokenShape: true),
        new(SecretKind.AzureDevOpsLegacyPat, [], LegacyPats, TokenShape: true),
        Rule(SecretKind.GitHubToken, GitHubToken(), Whole, [["ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_"]], tokenShape: true),
        Rule(SecretKind.AnthropicKey, AnthropicKey(), Whole, [["sk-ant-"]], tokenShape: true),
        Rule(SecretKind.AwsAccessKeyId, AwsAccessKeyId(), Whole, [["akia", "asia", "abia", "acca"]], tokenShape: true),
        Rule(SecretKind.AzureKey, AzureFunctionKey(), Whole, [["azfu"]], tokenShape: true, anchors: ["AzFu"], anchorShift: 44),
        Rule(SecretKind.AzureKey, AzureSearchKey(), Whole, [["azse"]], tokenShape: true, anchors: ["AzSe"], anchorShift: 42),
        Rule(SecretKind.AzureKey, AzureShortIdentifiableKey(), Whole, [["+arm", "+aeh", "+asb", "aiot", "azca", "azeg"]], tokenShape: true, anchors: ["+ARm", "+AEh", "+ASb", "AIoT", "AzCa", "AZEG"], anchorShift: 33),
        Rule(SecretKind.AzureKey, AzureLongIdentifiableKey(), Whole, [["+ast", "acdb", "+aba", "+amc", "apim"]], tokenShape: true, anchors: ["+ASt", "ACDb", "+ABa", "+AMC", "APIM"], anchorShift: 76),
        Rule(SecretKind.AzureKey, AzureContainerRegistryKey(), Whole, [["+acr"]], tokenShape: true, anchors: ["+ACR"], anchorShift: 42),
        Rule(SecretKind.AzureKey, CommonAnnotatedKey(), Whole, [["jqqj9"]], tokenShape: true, anchors: ["JQQJ9"], anchorShift: 52),
        Rule(SecretKind.VendorToken, NuGetApiKey(), Whole, [["oy2"]], tokenShape: true),
        Rule(SecretKind.VendorToken, NpmToken(), Whole, [["npm_"]], tokenShape: true),
        Rule(SecretKind.VendorToken, DatabricksToken(), Whole, [["dapi"]], tokenShape: true),
        Rule(SecretKind.VendorToken, WebhookUrl(), Whole, [["hooks.slack.com", "webhook.office.com", "discord"]], tokenShape: true),
        Rule(SecretKind.VendorToken, VendorToken(), Whole, [["xox", "sg.", "_live_", "_test_", "sk-", "pypi-", "dckr_pat_", "aiza", "atatt3", "glpat-", "hvs.", "hf_", "glsa_", "pmak-", ".atlasv1."]], tokenShape: true),
        Rule(SecretKind.AzureKey, BareAccountKey(), (match, _) => HasMixedAlphabet(match.Value) ? (match.Index, match.Length) : null, [["=="]], tokenShape: true),
        Rule(SecretKind.AzureKey, LegacyCosmosKey(), Value(_ => true), [[".documents.azure.com"]]),
        Rule(SecretKind.AzureKey, LegacyServiceBusKey(), Value(_ => true), [[".servicebus.windows"]]),
        Rule(SecretKind.AzureKey, LegacyStorageKey(), Value(_ => true), [["accountname", "storagename", "storageaccount"]]),
        Rule(SecretKind.AzureKey, FunctionCode(), Value(IsSecretValue), [["code="]]),
        Rule(SecretKind.AzureKey, SubscriptionKey(), Value(value => value.Any(char.IsAsciiDigit) && !IsNotAValue(value)), [["subscription-key"]]),
        Rule(SecretKind.VendorToken, TwilioToken(), Value(_ => true), [["twilio"]]),
        Rule(SecretKind.KeywordToken, RecoveryCodes(), Value(_ => true), [["codes", "digos"]]),
        Rule(SecretKind.ConnectionStringSecret, ConnectionStringSecret(), JudgeConnectionString, [["password", "pwd", "accountkey", "sharedaccesskey"]]),
        Rule(SecretKind.SasSignature, SasSignature(), Value(_ => true), [["sig="]]),
        Rule(SecretKind.AwsSecretAccessKey, AwsSecretAccessKey(), Value(_ => true), [["secret"]]),
        Rule(SecretKind.KeywordToken, KeywordAssignment(), JudgeKeyword, [KeywordStems], anchors: KeywordStarts, gate: MaySeparate, rescanLine: true),
        Rule(SecretKind.KeywordToken, NameValuePair(), JudgeNamedValue, [["name", "key"], KeywordStems]),
        new(SecretKind.KeywordToken, [["value"], ["name", "key", "type"]], FieldGroups),
        new(SecretKind.KeywordToken, [["\"value\""]], ObjectValues),
        Rule(SecretKind.KeywordToken, TerraformRandomResult(), Value(value => !IsNotAValue(value)), [["random_"], ["result"]]),
        new(SecretKind.KeywordToken, [["sensitive_attributes"]], TerraformSensitiveValues),
        new(SecretKind.KeywordToken, [["\n"], KeywordStems], TableCells),
        new(SecretKind.CommandLinePassword, [["[\""]], ArgumentArrays),
        Rule(SecretKind.KeywordToken, XmlElement(), JudgeNamedValue, [["</"], KeywordStems]),
        Rule(SecretKind.KeywordToken, NetrcPassword(), OnLineAfter(NetrcLine()), [["password"], ["machine", "login", "default"]]),
        Rule(SecretKind.KeywordToken, NetrcPasswordAlone(), Value(Keyword.Password.Accepts), [["password"]]),
        Rule(SecretKind.KeywordToken, UseAsPassword(), Value(Keyword.Password.Accepts), [["us"], ["as", "como"]]),
        Rule(SecretKind.KeywordToken, BareKeywordValue(), Value(IsStrictToken), [["pass", "pwd", "contrase", "clave"]]),
        Rule(SecretKind.KeywordToken, ValueBeforeKeyword(), Value(IsStrictToken), [[" is ", " es "], ["pass", "contrase", "clave"]]),
        Rule(SecretKind.KeywordToken, LabelLineValue(), Value(IsStrictToken), [["\n"], ["pass", "pwd", "contrase", "clave"]]),
        Rule(SecretKind.KeywordToken, WrappedValue(), JudgeNamedValue, [["\"value\""], ["{"]]),
        Rule(SecretKind.KeywordToken, TerraformVariableDefault(), JudgeNamedValue, [["variable"], ["default"]]),
        Rule(SecretKind.KeywordToken, YamlBlockScalar(), JudgeNamedValue, [[": |", ": >", ":|", ":>"], KeywordStems]),
        Rule(SecretKind.KeywordToken, SettingElement(), JudgeNamedValue, [["<setting"], ["<value>"]]),
        Rule(SecretKind.KeywordToken, FormatListPair(), JudgeNamedValue, [["name"], ["value"]]),
        Rule(SecretKind.KeywordToken, QuotedPair(), JudgeNamedValue, [["\""], KeywordStems]),
        Rule(SecretKind.KeywordToken, NetworkCredentialPassword(), Value(Keyword.Password.Accepts), [["networkcredential"]]),
        Rule(SecretKind.KeywordToken, PrintedSecret(), Value(value => Keyword.Password.Accepts(value) || Keyword.Secret.Accepts(value)), [["-asplaintext", "base64", "tsv"]]),
        Rule(SecretKind.CommandLinePassword, YamlArgumentPair(), JudgeNamedValue, [["- -"], KeywordStems]),
        Rule(SecretKind.AuthorizationHeader, BearerToken(), Value(value => value.Any(char.IsAsciiDigit) && !IsNotAValue(value)), [["bearer"]]),
        Rule(SecretKind.KeyField, KeyField(), JudgeKeyField, [["key"]]),
        Rule(SecretKind.AzureKey, AzureKey(), JudgeAzureKey, [["value", "key"]]),
        Rule(SecretKind.AuthorizationHeader, AuthorizationHeader(), Value(_ => true), [["authorization"]]),
        Rule(SecretKind.UrlCredential, UrlPassword(), Value(Keyword.Password.Accepts), [["://"], ["@"]]),
        Rule(SecretKind.UrlCredential, UrlToken(), Value(Keyword.Secret.Accepts), [["://"], ["@"]]),
        Rule(SecretKind.SqlPassword, SqlIdentifiedBy(), Value(value => value.Length >= MinimumSqlPasswordLength && !IsNotAValue(value)), [["identified"]]),
        Rule(SecretKind.CommandLinePassword, SecretFlag(), JudgeFlag, [["-"], ["pass", "pw", "secret", "key", "token"]]),
        Rule(SecretKind.CommandLinePassword, JsonSecretFlag(), JudgeFlag, [["\"-"], ["pass", "pw", "secret", "key", "token"]]),
        Rule(SecretKind.CommandLinePassword, UppercasePasswordFlag(), Value(Keyword.Password.Accepts), [["-p"]]),
        Rule(SecretKind.CommandLinePassword, AttachedPasswordFlag(), Value(Keyword.Password.Accepts), [["-p"]]),
        Rule(SecretKind.CommandLinePassword, SpacedPasswordFlag(), OnLineAfter(PasswordFlagCommand()), [["-p"], ["mysql", "mariadb", "sshpass", "login", "sql", "postgres", "certutil", "signtool", "dotnet", "nuget", "mongo", "psexec"]]),
        Rule(SecretKind.CommandLinePassword, SlashPasswordFlag(), OnLineAfter(SlashPasswordCommand()), [["/p"], ["signtool", "freerdp", "cmdkey", "psexec"]]),
        Rule(SecretKind.CommandLinePassword, RedisPasswordFlag(), OnLineAfter(RedisCommand()), [["-a"], ["redis-cli"]]),
        Rule(SecretKind.CommandLinePassword, LdapPasswordFlag(), OnLineAfter(LdapCommand()), [["-w"], ["ldap"]]),
        Rule(SecretKind.CommandLinePassword, SchtasksPasswordFlag(), OnLineAfter(SchtasksCommand()), [["/rp"], ["schtasks"]]),
        Rule(SecretKind.CommandLinePassword, SecretValueFlag(), OnLineAfter(SecretSetCommand()), [["-value", "-secretvalue"], ["secret", "keys"]]),
        Rule(SecretKind.CommandLinePassword, MysqlPassPassword(), OnLineAfter(MysqlCommand()), [["-pass"], ["mysql", "mariadb"]]),
        Rule(SecretKind.CommandLinePassword, NamedVariableValue(), JudgeNamedValue, [["setx", "set -", "setenvironmentvariable", "user-secrets"], KeywordStems]),
        Rule(SecretKind.CommandLinePassword, PipedPassword(), Value(Keyword.Password.Accepts), [["|", "<<<"], ["login", "password-stdin", "convertto-securestring"]]),
        Rule(SecretKind.CommandLinePassword, OpensslKeyFlag(), OnLineAfter(OpensslCommand()), [["-k"], ["openssl"]]),
        Rule(SecretKind.CommandLinePassword, UserColonPassword(), Value(Keyword.Password.Accepts), [["-u", "--user"], [":"]]),
        Rule(SecretKind.CommandLinePassword, UserPercentPassword(), Value(Keyword.Password.Accepts), [["-u", "--user"], ["%"]]),
        Rule(SecretKind.CommandLinePassword, SecureStringLiteral(), Value(value => value.Length > 0 && !IsNotAValue(value)), [["convertto-securestring"]]),
        Rule(SecretKind.CommandLinePassword, OpensslPassArgument(), Value(Keyword.Password.Accepts), [["pass:"]]),
        Rule(SecretKind.CommandLinePassword, NetUserPassword(), Value(Keyword.Password.Accepts), [["net"], ["user"]]),
        Rule(SecretKind.CommandLinePassword, NetUsePassword(), Value(Keyword.Password.Accepts), [["net"], ["use"]]),
        Rule(SecretKind.CommandLinePassword, HtpasswdPassword(), Value(Keyword.Password.Accepts), [["htpasswd"]]),
        Rule(SecretKind.CommandLinePassword, EchoIntoLogin(), Value(Keyword.Password.Accepts), [["echo"], ["login"]]),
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
        "guardado",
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
        "equipo", "guardada", "guardamos", "env", "environment",
    };

    // The flags that carry a password on the command line of each tool, for argument arrays ("exec" forms, JSON args).
    private static readonly Dictionary<string, string[]> PasswordFlagsByCommand = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mysql"] = ["-p"], ["mysqldump"] = ["-p"], ["mysqladmin"] = ["-p"], ["mariadb"] = ["-p"], ["sshpass"] = ["-p"],
        ["sqlcmd"] = ["-P"], ["bcp"] = ["-P"], ["redis-cli"] = ["-a"], ["mongosh"] = ["-p"], ["mongo"] = ["-p"],
        ["psexec"] = ["-p"], ["psexec64"] = ["-p"], ["certutil"] = ["-p"], ["signtool"] = ["-p", "/p"], ["docker"] = ["-p"],
        ["podman"] = ["-p"], ["az"] = ["-p"], ["dotnet"] = ["-p"], ["nuget"] = ["-p"],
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

    private static Detector Rule(
        SecretKind kind,
        Regex pattern,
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
        Regex pattern, Judge judge, string[]? anchors, int anchorShift, Func<string, int, bool>? gate, bool rescanLine, CopyText copy)
    {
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
            if (match.Success)
            {
                var hit = judge(match, copy);
                yield return hit;
                next = hit is var (hitStart, hitLength) ? (rescanLine ? hitStart + hitLength : match.Index + Math.Max(1, match.Length)) : Resume(match);
            }
        }
    }

    // 52 characters of lower-case base32 with at least one digit: 52 letters alone are a word run, not a token. One pass over
    // the text; this detector has no word to wait for, so it runs on every text.
    private static IEnumerable<(int Start, int Length)?> LegacyPats(CopyText copy)
    {
        var text = copy.Text;
        for (var at = 0; at < text.Length;)
        {
            if (!char.IsAsciiLetterOrDigit(text[at]))
            {
                at++;
                continue;
            }

            var start = at;
            var base32 = true;
            var digit = false;
            while (at < text.Length && char.IsAsciiLetterOrDigit(text[at]))
            {
                base32 &= text[at] is (>= 'a' and <= 'z') or (>= '2' and <= '7');
                digit |= text[at] is >= '2' and <= '7';
                at++;
            }

            if (at - start == LegacyPatLength && base32 && digit)
            {
                yield return (start, LegacyPatLength);
            }
        }
    }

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

        return at < text.Length && (text[at] != '-' || (at + 1 < text.Length && text[at + 1] is ' ' or '\t' or '>'));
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
        if (FileExtension().IsMatch(match.Groups["suffix"].Value)
            || (pipe && !copy.Text.AsSpan(copy.LineStart(match.Index), match.Index - copy.LineStart(match.Index)).Contains('|')))
        {
            return null;
        }

        var context = (match.Groups["lead"].Success ? ValueContext.ConnectionString : ValueContext.None)
            | (match.Groups["explicit"].Success ? ValueContext.Explicit : ValueContext.None)
            | (match.Groups["next"].Success ? ValueContext.NextLine : ValueContext.None)
            | (pipe ? ValueContext.Pipe : ValueContext.None)
            | (match.Groups["explicit"].Success && !match.Groups["word"].Success ? ValueContext.Bare : ValueContext.None);
        var keyword = Keyword.Of(match);
        var verb = match.Groups["verb"];
        var value = match.Groups["value"];
        var first = value.Success ? value.Value.Split([' ', '\t'], 2)[0] : string.Empty;
        if (verb.Value is "to" or "en" && ResourceName().IsMatch(first))
        {
            return JudgeVerbs(match, keyword);
        }

        // "the password is WINTERISCOMING": capitals alone read as a name anywhere else.
        if (verb.Value is "is" or "es" && keyword.TakesPasswords && ShoutedWord().IsMatch(first) && Entropy(first) >= MinimumSingleClassPasswordEntropy)
        {
            return (value.Index, first.Length);
        }

        var judged = JudgeValue(match.Groups["q"], value, keyword, context);
        return judged is null && verb.Success ? JudgeVerbs(match, keyword) : judged;
    }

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
        if (quoted.Success && keyword.TakesPasswords && explicitly && context.HasFlag(ValueContext.Bare) && IsPassphrase(quoted.Value))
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
        if (context.HasFlag(ValueContext.Pipe))
        {
            rest = rest.Split('|', 2)[0].TrimEnd();
        }

        rest = WithoutUnmatchedClosers(rest.TrimEnd('|', '*', '`').TrimEnd());
        if (keyword.TakesPasswords && explicitly && rest.EndsWith(';') && !rest[..^1].Any(char.IsWhiteSpace))
        {
            rest = rest[..^1];
        }

        if (rest.Length == 0 || (IsBracketed(rest) && !BracedValue().IsMatch(rest)) || HasUnmatchedCloser(rest) || CodeExpression().IsMatch(rest))
        {
            return null;
        }

        if (keyword.TakesPasswords && explicitly && context.HasFlag(ValueContext.Bare) && IsPassphrase(rest))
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
            : context.HasFlag(ValueContext.ConnectionString) || ConnectionStringTail().IsMatch(rest) ? [segment]
            : IsProse(rest) || (!single && (!keyword.TakesPasswords || context.HasFlag(ValueContext.Pipe))) ? [token]
            : [rest, token];

        foreach (var candidate in candidates)
        {
            if (candidate.Length > 0 && keyword.Accepts(candidate))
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

        foreach (var verb in LaterVerb().Matches(value.Value).Take(MostLaterVerbs))
        {
            var token = verb.Groups["token"];
            var verbWord = verb.Groups["verb"].Value;
            if (token.Length >= MinimumWordPasswordLength && !(verbWord is "to" or "en" && ResourceName().IsMatch(token.Value)) && keyword.Accepts(token.Value))
            {
                return (value.Index + token.Index, token.Length);
            }
        }

        return null;
    }

    // "passphrase: the quick brown fox jumps": three to eight plain words standing alone after an explicit password label.
    private static bool IsPassphrase(string value)
    {
        var words = value.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 3 and <= 8
            && value.Trim().Length <= 64
            && !value.TrimEnd().EndsWith('.')
            && words.All(word => PassphraseWord().IsMatch(word) && !PassphraseDenyWords.Contains(word))
            && IsPassword(value);
    }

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

    // "[parameters('x')]", "{ get; set; }": an opening bracket that closes is code or an expression; "[Fk9…!" never closes.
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
    private static bool HasUnmatchedCloser(string value) =>
        value.Count(character => character == ')') > value.Count(character => character == '(')
        || value.Count(character => character == ']') > value.Count(character => character == '[');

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
        return value.Success && !CodeExpression().IsMatch(value.Value) && (IsStrong(value.Value) || (suffix.All(char.IsAsciiDigit) && HexKey().IsMatch(value.Value))) ? (value.Index, value.Length) : null;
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

    // One pass over the JSON objects of the text, nested ones included: a "value" is judged by the "name" or "key" beside it
    // in the same object, and any "value" whose object holds a Key Vault secret id is a secret read back from Key Vault.
    private static IEnumerable<(int Start, int Length)?> ObjectValues(CopyText copy)
    {
        var text = copy.Text;
        var objects = new Stack<ObjectFields>();
        for (var at = 0; at < text.Length; at++)
        {
            switch (text[at])
            {
                case '{':
                    objects.Push(new ObjectFields());
                    break;
                case '}' when objects.Count > 0:
                    var closed = objects.Pop();
                    foreach (var value in closed.Values)
                    {
                        var secret = text.Substring(value.Start, value.Length);
                        yield return closed.Keyword is { } keyword && secret.Length > 0 && (keyword.Accepts(secret) || keyword.AcceptsWord(secret)) ? value : null;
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
            var header = copy.Line(index);
            var rule = copy.Line(index + 1);
            var shape = header.Contains('|') && MarkdownRule().IsMatch(rule) ? TableShape.Markdown
                : DashRule().IsMatch(rule) ? TableShape.Fixed
                : header.Contains('\t') ? TableShape.Tabs
                : header.Contains(';') ? TableShape.Semicolons
                : header.Contains(',') ? TableShape.Commas
                : TableShape.None;
            if (shape == TableShape.None)
            {
                continue;
            }

            var ruleStart = lines[index + 1].Start;
            var columns = shape == TableShape.Fixed ? Cells(rule, shape, ruleStart) : Cells(header, shape, lines[index].Start);
            var headerCells = shape == TableShape.Fixed ? FixedSpans(header, columns, ruleStart, lines[index].Start) : columns;
            var names = headerCells.Select(cell => CellText(copy.Text, cell).Trim('*', '`', '"', '?', ':').Trim()).ToList();
            if (names.Count < 2 || !names.All(name => name.Length == 0 || name == "#" || ColumnName().IsMatch(name)))
            {
                continue;
            }

            var keyNamed = names.Any(name => name.Equals("KeyName", StringComparison.OrdinalIgnoreCase) || name.Equals("Key", StringComparison.OrdinalIgnoreCase));
            var keywords = names
                .Select(name => KeyColumn().IsMatch(name) || (keyNamed && name.Equals("Value", StringComparison.OrdinalIgnoreCase)) ? Keyword.Strong : Keyword.OfName(name))
                .ToList();
            if (keywords.All(keyword => keyword is null))
            {
                continue;
            }

            var separator = shape switch { TableShape.Markdown => '|', TableShape.Tabs => '\t', TableShape.Semicolons => ';', TableShape.Commas => ',', _ => ' ' };
            var row = index + (shape is TableShape.Markdown or TableShape.Fixed ? 2 : 1);
            for (; row < lines.Count && row < index + MostTableRows; row++)
            {
                var line = copy.Line(row);
                if (line.Trim().Length == 0 || !line.Contains(separator))
                {
                    break;
                }

                var cells = shape == TableShape.Fixed ? FixedSpans(line, columns, ruleStart, lines[row].Start) : Cells(line, shape, lines[row].Start);
                for (var column = 0; column < keywords.Count && column < cells.Count; column++)
                {
                    if (keywords[column] is not { } keyword)
                    {
                        continue;
                    }

                    var (start, length) = Trimmed(copy.Text, cells[column]);
                    var cell = copy.Text.Substring(start, length);
                    yield return cell.Length > 0 && !IsProse(cell) && !CodeExpression().IsMatch(cell) && (keyword.Accepts(cell) || keyword.AcceptsWord(cell))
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

    // A fixed-width cell runs from its column's dashes to the next column's; the last one to the end of the line.
    private static List<(int Start, int Length)> FixedSpans(string line, List<(int Start, int Length)> columns, int ruleStart, int lineStart)
    {
        var body = line.TrimEnd('\r');
        var cells = new List<(int Start, int Length)>();
        for (var column = 0; column < columns.Count; column++)
        {
            var start = Math.Min(body.Length, columns[column].Start - ruleStart);
            var end = column + 1 < columns.Count ? Math.Min(body.Length, columns[column + 1].Start - ruleStart) : body.Length;
            cells.Add((lineStart + start, Math.Max(0, end - start)));
        }

        return cells;
    }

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

    private static bool IsPassword(string value)
    {
        value = value.Trim();
        if (IsNotAValue(value) || TitleWord().IsMatch(value))
        {
            return false;
        }

        var classes = Classes(value, countSeparators: true);
        return (value.Length >= MinimumPasswordLength && classes >= 2 && Entropy(value) >= MinimumPasswordEntropy)
            || (value.Length >= MinimumSingleClassPasswordLength && classes == 1 && Entropy(value) >= MinimumSingleClassPasswordEntropy && !IdentifierShaped().IsMatch(value));
    }

    // A secret, token or key is machine-made: a name made only of letters ("order_id", "DefaultAzureCredential") is a reference,
    // and it holds no space.
    private static bool IsSecretValue(string value)
    {
        value = value.Trim();
        return !IsNotAValue(value)
            && !WordsOnly().IsMatch(value)
            && !UnicodeLettersOnlyName().IsMatch(value)
            && value.Length >= MinimumSecretLength
            && Classes(value, countSeparators: true) >= 2
            && Entropy(value) >= MinimumSecretEntropy;
    }

    private static bool IsStrong(string value)
    {
        value = value.Trim();
        return !IsNotAValue(value)
            && !value.Any(char.IsWhiteSpace)
            && value.Length >= MinimumStrongLength
            && Classes(value, countSeparators: false) >= 3
            && Entropy(value) >= MinimumStrongEntropy;
    }

    // "password: sunshine": one word on its own after an explicit "password:" or "pwd=" is what the password was set to.
    private static bool IsPlainWord(string value)
    {
        value = value.Trim();
        return value.Length >= MinimumWordPasswordLength
            && !value.Any(char.IsWhiteSpace)
            && value[^1] is not (',' or ')' or '(')
            && !IsNotAValue(value)
            && !LabelWords.Contains(value)
            && !KeywordInName().IsMatch(value)
            && !CodeExpression().IsMatch(value);
    }

    /// <summary>A placeholder, a variable, a reference to code or configuration, a mask, or a URL with no password in it.</summary>
    private static bool IsNotAValue(string value)
    {
        value = value.Trim();
        return value.Length == 0
            || PlaceholderWords.Contains(value)
            || value.Distinct().Count() == 1
            || IsPlaceholderName(value)
            || NotAValue().IsMatch(value)
            || UrlWithoutCredentials().IsMatch(value)
            || (LettersOnlyName().IsMatch(value) && KeywordInName().IsMatch(value));
    }

    // "the one we set in the vault", "stored in Key Vault": words of a sentence or of where a secret lives. A passphrase
    // ("correct horse battery staple") has none of them.
    private static bool IsProse(string rest)
    {
        var words = rest.TrimEnd('.', '\u2026', '!', '?').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2
            && (rest.Contains(", ", StringComparison.Ordinal)
                || rest.Contains("? ", StringComparison.Ordinal)
                || words.Any(word => ProseWords.Contains(word.Trim(',', ';', ':', '(', ')', '`', '"', '\'', '*', '.')) || KeywordInName().IsMatch(word)));
    }

    private static bool IsPlaceholderName(string value) =>
        value.TrimStart().StartsWith('{') && IsTemplateName(value.Trim().TrimStart('{').TrimEnd('}').Trim());

    // "{CorrectHorseBatteryStaple}" is an ODBC value; "{password}" and "{DbPass}" are templates.
    private static bool IsTemplateName(string inner) =>
        PlaceholderWords.Contains(inner) || (inner.Length < 12 && TemplateName().IsMatch(inner));

    private static bool IsNameSuffix(string suffix)
    {
        var bare = suffix.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal);
        return bare.Length > 0 && NameSuffixes.Any(word => bare.EndsWith(word, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasMixedAlphabet(string value) =>
        value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetterUpper) && value.Any(char.IsAsciiLetterLower);

    // Separators ("-", "_", ".", "/", ":") join the words of a name; in a password any symbol counts.
    private static int Classes(string value, bool countSeparators) =>
        (value.Any(char.IsLower) ? 1 : 0)
        + (value.Any(char.IsUpper) ? 1 : 0)
        + (value.Any(char.IsDigit) ? 1 : 0)
        + (value.Any(character => !char.IsLetterOrDigit(character) && (countSeparators || character is not ('-' or '_' or '.' or '/' or ':'))) ? 1 : 0);

    private static double Entropy(string value)
    {
        var counts = new Dictionary<char, int>();
        foreach (var character in value)
        {
            counts[character] = counts.GetValueOrDefault(character) + 1;
        }

        return counts.Values.Sum(count =>
        {
            var share = (double)count / value.Length;
            return -share * Math.Log2(share);
        });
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

    private sealed record Detector(SecretKind Kind, string[][] Needles, Finder Find, bool TokenShape = false)
    {
        public bool MayMatch(string text) =>
            Needles.All(anyOf => anyOf.Any(needle => text.Contains(needle, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The keyword a match or a name carries, and how strictly its value is judged.</summary>
    private sealed class Keyword(bool password, bool nameLike, Func<string, bool>? accept = null)
    {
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

        public bool Accepts(string value) => accept?.Invoke(value) ?? (NameLike ? IsStrong(value) : password ? IsPassword(value) : IsSecretValue(value));

        public bool AcceptsWord(string value) => password && !NameLike && accept is null && IsPlainWord(value);

        // "Token validation failed:" names a message, as "tokenUrl" names a field: a last qualifier word that names a state
        // or a part makes the keyword a name.
        public static Keyword Of(Match match) =>
            new(match.Groups["pw"].Success, IsNameSuffix(match.Groups["suffix"].Value)
                || (match.Groups["word"] is { Success: true } word && NameSuffixes.Contains(word.Value.Trim('(', ')', '`', '.').ToLowerInvariant())));

        public static Keyword? OfName(string name)
        {
            var match = KeywordInName().Match(name);
            return match.Success ? new Keyword(match.Groups["pw"].Success, IsNameSuffix(name[(match.Index + match.Length)..])) : null;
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

        public List<(int Start, int Length)> Values { get; } = [];
    }

    /// <summary>A copy's text, with the lines a rule asks for worked out once.</summary>
    private sealed class CopyText(string text)
    {
        private readonly Dictionary<Regex, Dictionary<int, int>> _commands = [];
        private int[]? _lineStarts;
        private List<(int Start, int Length)>? _lines;

        public string Text { get; } = text;

        public List<(int Start, int Length)> Lines => _lines ??= [.. LineStarts.Select((start, index) =>
            (start, (index + 1 < LineStarts.Length ? LineStarts[index + 1] - 1 : Text.Length) - start))];

        private int[] LineStarts => _lineStarts ??= [0, .. Text.Select((character, at) => (character, at)).Where(pair => pair.character == '\n').Select(pair => pair.at + 1)];

        public string Line(int index) => Text.Substring(Lines[index].Start, Lines[index].Length);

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
