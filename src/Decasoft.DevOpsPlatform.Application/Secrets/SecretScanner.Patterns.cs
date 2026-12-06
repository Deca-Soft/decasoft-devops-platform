using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

// Every quantifier that can repeat is bounded or anchored on a character class that cannot run past a line, so no
// pattern backtracks over the whole text: the regex timeout is a backstop, not the plan.
public sealed partial class SecretScanner
{
    private const int RegexTimeoutMilliseconds = 200;
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;
    private const RegexOptions IgnoreCase = Options | RegexOptions.IgnoreCase;

    // English and Spanish only (Sebs, 2026-12-06). "pass" and "pw" stand alone or end a camelCase name, so "passed" is not one.
    private const string PasswordWords =
        @"password|passwd|passphrase|pswd|psw|pwd|contrase(?:\u00F1|n)a|clave"
        + @"|(?<![A-Za-z])pass(?![A-Za-z])|(?-i:(?<=[a-z])Pass)(?![a-z])|(?<![A-Za-z])pw(?![A-Za-z])|(?-i:(?<=[a-z])Pw)(?![a-z])";

    private const string SecretWords =
        @"secret|token|api[_-]?key|access[_-]?key|private[_-]?key|account[_-]?key|primary[_-]?key|secondary[_-]?key|master[_-]?key|credentials?|sas[_-]?token";

    private const string FlagWords = @"password|passwd|passphrase|secret|account-?key|sas-?token|token|pwd|pass(?![a-z])";

    private const string QuotedValue = @"""(?<q>(?:[^""\\\r\n]|\\.)*)""|'(?<q>(?:[^'\r\n]|'')*)'|`(?<q>[^`\r\n]*)`";

    private const string ArgumentValue = @"""(?<value>(?:[^""\\\r\n]|\\.)*)""|'(?<value>(?:[^'\r\n]|'')*)'|(?<value>[^\s""']+)";

    // An unterminated block is still a key: the rest of the text is taken.
    [GeneratedRegex(@"-----BEGIN[ \t]+(?:[A-Z0-9]+[ \t]+)*PRIVATE[ \t]+KEY(?:[ \t]+BLOCK)?-----[\s\S]*?(?:-----END[ \t]+(?:[A-Z0-9]+[ \t]+)*PRIVATE[ \t]+KEY(?:[ \t]+BLOCK)?-----|\z)|PuTTY-User-Key-File-[0-9]+:[\s\S]*?(?:Private-MAC:[ \t]*[0-9A-F]+|\z)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{5,}\.eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*", Options, RegexTimeoutMilliseconds)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?<![A-Za-z0-9_~.-])[A-Za-z0-9_~.-]{3}[0-9]Q~[A-Za-z0-9_~.-]{31,34}(?![A-Za-z0-9_~.-])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex EntraClientSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z0-9]{76}AZDO[A-Za-z0-9]{4}(?![A-Za-z0-9])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureDevOpsPat();

    // Lower-case base32 with at least one digit: 52 letters alone are a word run, not a token.
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?=[a-z2-7]{0,51}[2-7])[a-z2-7]{52}(?![A-Za-z0-9])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex LegacyAzureDevOpsPat();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{36,251}|github_pat_[A-Za-z0-9_]{70,255})(?![A-Za-z0-9_])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])sk-ant-[A-Za-z0-9_-]{20,}", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AnthropicKey();

    [GeneratedRegex(@"(?<![A-Z0-9])(?:AKIA|ASIA|ABIA|ACCA)[A-Z0-9]{16}(?![A-Z0-9])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AwsAccessKeyId();

    // ODBC quotes a value in braces and escapes a closing brace by doubling it.
    [GeneratedRegex(@"(?<lead>;\s*)?(?:Password|Pwd|AccountKey|SharedAccessKey)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|\{(?<braced>)(?<value>(?:[^}\r\n]|\}\})*)\}|(?<value>[^;""'{\r\n][^;\r\n]*))(?<trail>\s*;)?", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])sig=(?<value>[A-Za-z0-9%+/=]{16,})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SasSignature();

    [GeneratedRegex(@"aws_?secret_?access_?key[""']?\s*(?::|=>|=)\s*[""']?(?<value>[A-Za-z0-9/+=]{40})(?![A-Za-z0-9/+=])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AwsSecretAccessKey();

    // Tried only where a keyword starts (KeywordStarts), hence \G. Separators: assignment, Markdown label or table cell, "->", " - ", up to four words then "is", "be", ":" or "=",
    // and a quote straight after the keyword (SQL's PASSWORD 'x'). ConvertTo-SecureString and SQL's N prefix are skipped.
    [GeneratedRegex(
        @"\G(?<lead>(?<=;[ \t]{0,8}))?(?:(?<pw>" + PasswordWords + @")|(?<secret>" + SecretWords + @"))(?<suffix>[A-Za-z0-9_.-]{0,32}?)"
        + @"(?:[*_`""'\]]{0,3}[ \t]*(?::=|=>|->|[:=]|(?<pipe>\|))[ \t]*[*_`]{0,3}[ \t]*"
        + @"|[ \t]+-[ \t]+"
        + @"|(?<prose>(?:[ \t]+[\p{L}\p{N}_'-]+){0,4}?[ \t]+(?:is|are|was|were|will[ \t]+be|be|es|era|ser[a\u00E1])[ \t]*[:=]?[ \t]+)"
        + @"|(?:[ \t]+[\p{L}\p{N}_'-]+){1,4}?[ \t]*[:=][ \t]*"
        + @"|[ \t]+(?=N?['""]))"
        + @"(?:ConvertTo-SecureString[ \t]+(?:-String[ \t]+)?|N(?=['""]))?"
        + @"(?:" + QuotedValue + @"|\{[ \t]*""value""[ \t]*:[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""|(?<value>[^\s][^\r\n]*))",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex KeywordAssignment();

    // A secret named in a sibling field: YAML and Kubernetes "- name: X" then "value: \u2026", JSON {"name": X, "value": \u2026}, and
    // .NET's <add key="X" value="\u2026"/>.
    [GeneratedRegex(
        @"(?:-?[ \t]*name:[ \t]*[""']?(?<name>[\w.-]{1,128})[""']?[ \t]*\r?\n[ \t]*(?:-[ \t]*)?value:[ \t]*"
        + @"|""(?:name|key)""[ \t]*:[ \t]*""(?<name>[^""\r\n]{1,128})""[ \t]*,[ \t]*""value""[ \t]*:[ \t]*"
        + @"|<add[ \t]+key[ \t]*=[ \t]*""(?<name>[^""\r\n]{1,128})""[ \t]+value[ \t]*=[ \t]*)"
        + @"(?:" + QuotedValue + @"|(?<value>[^\s""'][^\r\n]*))",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex NameValuePair();

    [GeneratedRegex(@"<(?<name>[A-Za-z_][\w:.-]{0,63})(?:[ \t][^<>\r\n]{0,256})?>(?<q>[^<\r\n]{1,512})</\k<name>[ \t]*>", Options, RegexTimeoutMilliseconds)]
    private static partial Regex XmlElement();

    // .netrc writes the password straight after its word, on a line that names a machine or login, or on its own line.
    [GeneratedRegex(@"\bpassword[ \t]+(?<value>\S+)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NetrcPassword();

    [GeneratedRegex(@"\b(?:machine|login|default)\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NetrcLine();

    [GeneratedRegex(@"^[ \t]*password[ \t]+(?<value>\S+)[ \t]*\r?$", IgnoreCase | RegexOptions.Multiline, RegexTimeoutMilliseconds)]
    private static partial Regex NetrcPasswordAlone();

    [GeneratedRegex(@"(?<![A-Za-z0-9])key(?<suffix>[A-Za-z0-9_.-]{0,32}?)[""']?[ \t]*(?::|=>|=)[ \t]*(?:""(?<value>(?:[^""\\\r\n]|\\.)*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s""',;]+))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex KeyField();

    // Azure returns its keys (storage, Service Bus, Cosmos DB) as 44, 64 or 88 base64 characters in a "value" or "*key" field.
    [GeneratedRegex(@"(?:value|key)\w{0,24}[""']?[ \t]*[:=][ \t]*[""']?(?<value>[A-Za-z0-9+/]{86}==|[A-Za-z0-9+/]{43}=|[A-Za-z0-9+/]{64})(?![A-Za-z0-9+/=])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AzureKey();

    [GeneratedRegex(@"Authorization[""']?\s*[:=]\s*[""']?(?:Basic|Bearer|Token|Digest|SharedKey)\s+(?<value>[^\s""',;]{16,})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex(@"\bBasic\s+(?<value>[A-Za-z0-9+/]{8,}={0,2})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex BasicCredential();

    [GeneratedRegex(@"(?<![A-Za-z0-9+.-])[A-Za-z][A-Za-z0-9+.-]{1,20}://[^\s:/@'""<>]{0,128}:(?<value>[^\s/@'""<>]{1,256})@", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UrlPassword();

    [GeneratedRegex(@"(?<![A-Za-z0-9+.-])[A-Za-z][A-Za-z0-9+.-]{1,20}://(?<value>[^\s:/@'""<>]{16,256})@", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UrlToken();

    [GeneratedRegex(@"\bIDENTIFIED[ \t]+(?:WITH[ \t]+\w+[ \t]+)?BY[ \t]+(?:PASSWORD[ \t]+)?N?(?:'(?<value>(?:[^'\r\n]|'')*)'|""(?<value>[^""\r\n]*)""|(?<value>[^\s;'""]+))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SqlIdentifiedBy();

    // Any option named for a secret (PowerShell's -Password too), followed by a space, "=" or ":".
    [GeneratedRegex(@"(?<![\w-])-{1,2}(?<flag>[\w-]{0,40}?(?:" + FlagWords + @")[\w-]{0,40})(?:[ \t]+|=|:)(?:""(?<value>(?:[^""\\\r\n]|\\.)*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s""'|;&()]+))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SecretFlag();

    [GeneratedRegex(@"""(?<flag>-{1,2}[\w-]{0,40}?(?:" + FlagWords + @")[\w-]{0,40})""[ \t]*,[ \t]*""(?<value>(?:[^""\\\r\n]|\\.)*)""", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex JsonSecretFlag();

    // sqlcmd and bcp take -P.
    [GeneratedRegex(@"(?<![\w-])-P(?:[ \t]+|=)(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UppercasePasswordFlag();

    // MySQL clients take the password attached to -p.
    [GeneratedRegex(@"(?<![\w-])-p(?=[^\s=:-])(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AttachedPasswordFlag();

    [GeneratedRegex(@"(?<![\w-])-p[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex SpacedPasswordFlag();

    [GeneratedRegex(@"\b(?:mysql|mysqldump|mysqladmin|mariadb|sshpass|docker[ \t]+login|podman[ \t]+login|az(?:[ \t]+[\w-]+){0,3}?[ \t]+login|az[ \t]+sql)\b", Options, RegexTimeoutMilliseconds)]
    private static partial Regex PasswordFlagCommand();

    [GeneratedRegex(@"(?<![\w-])-k[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex OpensslKeyFlag();

    [GeneratedRegex(@"\bopenssl\b", Options, RegexTimeoutMilliseconds)]
    private static partial Regex OpensslCommand();

    // curl -u and --user take "user:password".
    [GeneratedRegex(@"(?<![\w-])(?:-u|--user)(?:[ \t]+|=)[""']?[^\s:'""]{0,128}:(?<value>[^\s'""]+)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UserColonPassword();

    [GeneratedRegex(@"ConvertTo-SecureString[ \t]+(?:-String[ \t]+)?(?:""(?<value>(?:[^""`\r\n]|`.)*)""|'(?<value>(?:[^'\r\n]|'')*)')", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SecureStringLiteral();

    // openssl's -pass, -passin and -passout take "pass:<password>".
    [GeneratedRegex(@"(?<![\w-])pass:(?<value>[^\s'""]+)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex OpensslPassArgument();

    [GeneratedRegex(@"\bnet[ \t]+user[ \t]+(?:""[^""\r\n]+""|[^\s""]+)[ \t]+(?:""(?<value>[^""\r\n]*)""|(?<value>[^\s/*""]\S*))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NetUserPassword();

    [GeneratedRegex(@"\bhtpasswd[ \t]+-[A-Za-z]*b[A-Za-z]*[ \t]+(?:-\S+[ \t]+){0,4}(?:\S+[ \t]+)?\S+[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex HtpasswdPassword();

    [GeneratedRegex(@"\becho[ \t]+(?:-n[ \t]+)?(?:""(?<value>[^""\r\n]*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s|]+))[ \t]*\|[ \t]*(?:sudo[ \t]+)?(?:docker|podman|helm|oras|nerdctl|az)\b[^\r\n|]{0,128}?\blogin\b", Options, RegexTimeoutMilliseconds)]
    private static partial Regex EchoIntoLogin();

    [GeneratedRegex(@"(?<pw>" + PasswordWords + @")|(?<secret>" + SecretWords + ")", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex KeywordInName();

    // Soft line breaks (quoted-printable "=" and a shell's "\"), string concatenations and line breaks.
    [GeneratedRegex(@"=\r?\n|[""'][ \t]*\+[ \t]*\r?\n?[ \t]*[""']|\\\r?\n[ \t]*|\r?\n[ \t]*", Options, RegexTimeoutMilliseconds)]
    private static partial Regex Joined();

    [GeneratedRegex(@"(?<![A-Za-z0-9+/_=-])[A-Za-z0-9+/_-]{40,400}={0,2}(?![A-Za-z0-9+/_=-])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex Base64Run();

    [GeneratedRegex(@"\\(?:u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{2}|[ntr""'\\/])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex StringEscape();

    [GeneratedRegex(@"^\.(?:txt|json|ya?ml|xml|env|key|pem|pfx|ps1|sh|conf|config|ini|csv|log)$", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex FileExtension();

    [GeneratedRegex(@";[ \t]*[A-Za-z][A-Za-z0-9 _.]{0,40}=", Options, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringTail();

    [GeneratedRegex(@"^[A-Z][a-z]+$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TitleWord();

    [GeneratedRegex(@"^(?:[A-Za-z]+(?:[_.-][A-Za-z0-9]+)+|[A-Z][A-Z0-9_]*)$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex IdentifierShaped();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z_.-]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex LettersOnlyName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.-]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TemplateName();

    // Templates and variables, ARM expressions and masks, and code that reads a secret from somewhere rather than holding it.
    [GeneratedRegex(
        @"^(?:\{\{.*\}\}|<[A-Za-z_][\w .-]{0,40}>|\$\(.*\)|\$\{.*\}|%[A-Za-z_]\w*%|\$(?:env:)?[A-Za-z_][A-Za-z_]*|\$[A-Z0-9_]+|\[.*\]|\*+"
        + @"|[A-Za-z_][A-Za-z_]*(?:\.[A-Za-z_]\w*)+(?:\[[^\]]*\]|\([^)]*\))*[;,]?|[A-Za-z_][\w.]*\(.*\)[;,]?)$",
        Options,
        RegexTimeoutMilliseconds)]
    private static partial Regex NotAValue();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*://[^@\s]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UrlWithoutCredentials();
}
