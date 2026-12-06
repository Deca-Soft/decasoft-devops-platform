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
        @"password|passwd|passphrase|passcode|pswd|psw|pwd|contrase(?:\u00F1|n)a|contrasenia|clave(?![ \t]+(?:primaria|for(?:a|\u00E1)nea|(?:u|\u00FA)nica|compuesta|natural|candidata|sustituta)\b)"
        + @"|(?<![A-Za-z])pass(?![A-Za-z]|-?through)|(?-i:(?<=[a-z])Pass)(?![a-z])|(?<![A-Za-z])pw(?![A-Za-z])|(?-i:(?<=[a-z])Pw)(?![a-z])";

    private const string SecretWords =
        @"secret|token|api[_-]?key|access[_-]?key|private[_-]?key|account[_-]?key|primary[_-]?key|secondary[_-]?key|master[_-]?key"
        + @"|service[_-]?principal[_-]?key|validation[_-]?key|decryption[_-]?key|setup[ _-]?key|totp[ _-]?seed"
        + @"|credentials?|credencial(?:es)?|creds?(?![A-Za-z])|llave|sas[_-]?token|(?-i:(?<![A-Za-z])PAT(?![A-Za-z]))";

    private const string FlagWords = @"password|passwd|passphrase|secret|account-?key|sas-?token|token|pwd|pass(?:in|out)?(?![a-z])";

    private const string QuotedValue = @"""(?<q>(?:[^""\\\r\n]|\\.)*)""|'(?<q>(?:[^'\r\n]|'')*)'|`(?<q>[^`\r\n]*)`";

    private const string ArgumentValue = @"""(?<value>(?:[^""\\\r\n]|\\.)*)""|'(?<value>(?:[^'\r\n]|'')*)'|(?<value>[^\s""']+)";

    private const string Word = @"(?>[\p{L}\p{N}_'@(`][\p{L}\p{N}_'@.()`-]{0,39})";

    private const string Base64Left = @"(?<![A-Za-z0-9+/_-])";

    private const string Base64Right = @"(?![A-Za-z0-9+/_=-])";

    // An unterminated block is still a key: the rest of the text is taken.
    [GeneratedRegex(@"-----BEGIN[ \t]+(?:[A-Z0-9]+[ \t]+)*PRIVATE[ \t]+KEY(?:[ \t]+BLOCK)?-----[\s\S]*?(?:-----END[ \t]+(?:[A-Z0-9]+[ \t]+)*PRIVATE[ \t]+KEY(?:[ \t]+BLOCK)?-----|\z)|PuTTY-User-Key-File-[0-9]+:[\s\S]*?(?:Private-MAC:[ \t]*[0-9A-F]+|\z)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{5,}\.eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*", Options, RegexTimeoutMilliseconds)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?<![A-Za-z0-9_~.-])[A-Za-z0-9_~.-]{3}[0-9]Q~[A-Za-z0-9_~.-]{31,34}(?![A-Za-z0-9_~.-])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex EntraClientSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z0-9]{76}AZDO[A-Za-z0-9]{4}(?![A-Za-z0-9])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureDevOpsPat();


    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{36,251}|github_pat_[A-Za-z0-9_]{70,255})(?![A-Za-z0-9_])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])sk-ant-[A-Za-z0-9_-]{20,}", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AnthropicKey();

    [GeneratedRegex(@"(?<![A-Z0-9])(?:AKIA|ASIA|ABIA|ACCA)[A-Z0-9]{16}(?![A-Z0-9])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AwsAccessKeyId();

    // Azure's identifiable keys, ported from Microsoft's patterns (github.com/microsoft/security-utilities,
    // GeneratedRegexPatterns/PreciselyClassifiedSecurityKeys.json, MIT License: see THIRD-PARTY-NOTICES.md). Each is tried
    // only where its signature starts, from the length of the characters before the signature (anchorShift).
    [GeneratedRegex(@"\G(?<![A-Za-z0-9_-])[A-Za-z0-9_-]{44}AzFu[A-Za-z0-9_-]{5}[AQgw]==(?![A-Za-z0-9_-])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureFunctionKey();

    [GeneratedRegex(@"\G" + Base64Left + @"[A-Za-z0-9]{42}AzSe[A-D][A-Za-z0-9]{5}" + Base64Right, Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureSearchKey();

    // Relay (+ARm), Event Hubs (+AEh), Service Bus (+ASb), IoT (AIoT), Redis (AzCa) and Event Grid (AZEG).
    [GeneratedRegex(@"\G" + Base64Left + @"[A-Za-z0-9+/]{33}(?:\+ARm|\+AEh|\+ASb|AIoT|AzCa|AZEG)[A-P][A-Za-z0-9+/]{5}=" + Base64Right, Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureShortIdentifiableKey();

    // Storage (+ASt), Cosmos DB (ACDb), Batch (+ABa), Machine Learning (+AMC) and API Management (APIM).
    [GeneratedRegex(@"\G" + Base64Left + @"[A-Za-z0-9+/]{76}(?:\+ASt|ACDb|\+ABa|\+AMC|APIM)[A-Za-z0-9+/]{5}[AQgw]==" + Base64Right, Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureLongIdentifiableKey();

    [GeneratedRegex(@"\G" + Base64Left + @"[A-Za-z0-9+/]{42}\+ACR[A-D][A-Za-z0-9+/]{5}" + Base64Right, Options, RegexTimeoutMilliseconds)]
    private static partial Regex AzureContainerRegistryKey();

    // Common annotated security keys (CASK): Azure OpenAI, AI Services, Azure DevOps and others, with the optional "..==" tail.
    [GeneratedRegex(@"\G(?<![A-Za-z0-9])[A-Za-z0-9]{52}JQQJ9[9DH][A-Za-z0-9][A-L][A-Za-z0-9]{16}[A-Za-z][A-Za-z0-9]{7}(?:[A-Za-z0-9]{2}==)?(?![A-Za-z0-9+/=])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex CommonAnnotatedKey();

    [GeneratedRegex(@"(?<![A-Za-z0-9])oy2[a-z2-7]{43}(?![A-Za-z0-9])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NuGetApiKey();

    [GeneratedRegex(@"(?<![A-Za-z0-9])npm_[A-Za-z0-9]{36}(?![A-Za-z0-9])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex NpmToken();

    [GeneratedRegex(@"(?<![0-9a-f-])dapi[0-9a-f-]{32,34}(?![0-9a-f-])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex DatabricksToken();

    [GeneratedRegex(@"\.documents\.azure\.com[^\r\n]{0,1024}?(?<![0-9A-Za-z/+])(?<value>[0-9A-Za-z/+]{86}==)(?!=)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex LegacyCosmosKey();

    [GeneratedRegex(@"\.servicebus\.windows[^\r\n]{0,1024}?(?<![0-9A-Za-z/+])(?<value>[0-9A-Za-z/+]{43}=)(?!=)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex LegacyServiceBusKey();

    [GeneratedRegex(@"(?:AccountName|StorageName|StorageAccount)[ \t]*=[^\r\n]{1,1024}?(?:Account|Storage)Key[ \t]*=[ \t]*(?<value>[0-9A-Za-z\\/+]{86}==)(?!=)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex LegacyStorageKey();

    // The length of Azure's 64-byte keys; a SHA-512 after "sha512-" (npm integrity) or an HMAC after "Signature:" is the same shape.
    [GeneratedRegex(@"(?<![A-Za-z0-9+/=-])(?<!sha512-)(?<![Ss]ignature:[ \t]{0,4})[A-Za-z0-9+/]{86}==(?![A-Za-z0-9+/=])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex BareAccountKey();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])code=(?<value>[A-Za-z0-9_%=/+-]{20,256})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex FunctionCode();

    [GeneratedRegex(@"(?:subscription-key|Ocp-Apim-Subscription-Key)[""']?[ \t]*[:=][ \t]*[""']?(?<value>[A-Za-z0-9]{16,128})(?![A-Za-z0-9])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SubscriptionKey();

    [GeneratedRegex(@"twilio[\w \t-]{0,24}?[""']?[ \t]*[:=][ \t]*[""']?(?<value>[0-9a-f]{32})(?![0-9a-f])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex TwilioToken();

    [GeneratedRegex(@"https://hooks\.slack\.com/(?:services|workflows|triggers)/[A-Za-z0-9_/-]{20,200}|https://[\w.-]{1,128}\.webhook\.office\.com/webhookb2/[^\s""'<>]{20,512}|https://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/api/webhooks/[0-9]{5,30}/[A-Za-z0-9_-]{50,100}", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex WebhookUrl();

    // Prefixes GitHub secret scanning names for Slack, SendGrid, Stripe, OpenAI, PyPI, Docker Hub, Google, Atlassian, GitLab,
    // Vault, Hugging Face, Grafana, Postman and Terraform Cloud.
    [GeneratedRegex(
        @"(?<![A-Za-z0-9-])xox[abpre]-[A-Za-z0-9-]{10,250}"
        + @"|(?<![A-Za-z0-9_.-])SG\.[A-Za-z0-9_-]{22}\.[A-Za-z0-9_-]{43}(?![A-Za-z0-9_-])"
        + @"|(?<![A-Za-z0-9_])[sr]k_(?:live|test)_[A-Za-z0-9]{24,247}(?![A-Za-z0-9])"
        + @"|(?<![A-Za-z0-9_-])ATATT3[A-Za-z0-9_=-]{150,}"
        + @"|(?<![A-Za-z0-9_-])glpat-[A-Za-z0-9_-]{20,}"
        + @"|(?<![A-Za-z0-9_.-])hvs\.[A-Za-z0-9_-]{24,}"
        + @"|(?<![A-Za-z0-9_-])hf_[A-Za-z0-9]{30,}"
        + @"|(?<![A-Za-z0-9_-])glsa_[A-Za-z0-9]{32}_[A-Fa-f0-9]{8}"
        + @"|(?<![A-Za-z0-9_-])PMAK-[a-f0-9]{24}-[a-f0-9]{34}"
        + @"|(?<![A-Za-z0-9])[A-Za-z0-9]{14}\.atlasv1\.[A-Za-z0-9_=-]{60,}"
        + @"|(?<![A-Za-z0-9_-])sk-(?!ant-)(?:proj-|svcacct-|admin-)?(?=[A-Za-z0-9_-]{0,255}[0-9])[A-Za-z0-9_-]{32,256}"
        + @"|(?<![A-Za-z0-9_-])pypi-AgEI[A-Za-z0-9_-]{50,}"
        + @"|(?<![A-Za-z0-9_-])dckr_pat_[A-Za-z0-9_-]{20,}"
        + @"|(?<![A-Za-z0-9_-])AIza[0-9A-Za-z_-]{35}(?![A-Za-z0-9_-])",
        Options,
        RegexTimeoutMilliseconds)]
    private static partial Regex VendorToken();

    // A private key without its PEM armour: OpenSSH, PKCS#1 RSA, PKCS#8 and SEC 1 EC keys start with these base64 bytes.
    [GeneratedRegex(@"(?<![A-Za-z0-9+/])(?:b3BlbnNzaC1rZXktdjE|MII[A-Za-z0-9+/]{2,3}IBAAK(?:CAQEA|CAgEA|CAYEA)|MII[A-Za-z0-9+/]{2,3}IBADANBgkqhkiG9w0BAQEFAAS|MHcCAQEEI|MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHB)[A-Za-z0-9+/=]{60,}", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UnarmoredPrivateKey();

    [GeneratedRegex(@"\bBearer[ \t]+(?<value>[A-Za-z0-9._~+/=-]{20,})", Options, RegexTimeoutMilliseconds)]
    private static partial Regex BearerToken();

    [GeneratedRegex(
        @"(?:(?:recovery|backup)[ \t]+codes?|c(?:o|\u00F3)digos[ \t]+de[ \t]+(?:recuperaci(?:o|\u00F3)n|respaldo))[^\r\n]{0,64}\r?\n"
        + @"(?<value>(?:[ \t]{0,8}(?:[-*\u2022]|[0-9]{1,2}[.)])?[ \t]{0,4}[A-Za-z0-9]{4,12}(?:[- ][A-Za-z0-9]{4,12})?[ \t]*\r?\n){2,31}"
        + @"[ \t]{0,8}(?:[-*\u2022]|[0-9]{1,2}[.)])?[ \t]{0,4}[A-Za-z0-9]{4,12}(?:[- ][A-Za-z0-9]{4,12})?)",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex RecoveryCodes();

    // ODBC quotes a value in braces and escapes a closing brace by doubling it.
    [GeneratedRegex(@"(?<lead>;\s*)?(?:Password|Pwd|AccountKey|SharedAccessKey)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|\{(?<braced>)(?<value>(?:[^}\r\n]|\}\}){0,512})\}|(?<value>[^;""'{\r\n][^;\r\n]{0,511}))(?<trail>\s*;)?", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])sig=(?<value>[A-Za-z0-9%+/=]{16,})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SasSignature();

    [GeneratedRegex(@"aws_?secret_?access_?key[""']?\s*(?::|=>|=)\s*[""']?(?<value>[A-Za-z0-9/+=]{40})(?![A-Za-z0-9/+=])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AwsSecretAccessKey();

    // Tried only where a keyword starts (KeywordStarts), hence \G. After the keyword: a qualifier in parentheses, then an
    // assignment, a Markdown label or table cell, an arrow or dash, a label with the value on the next line, up to six words
    // then ":", up to sixteen then "is", "to", "es" or "a", "new password", or a quote straight after the keyword
    // (SQL's PASSWORD 'x').
    [GeneratedRegex(
        @"\G(?<lead>(?<=;[ \t]{0,8}))?(?:(?<pw>" + PasswordWords + @")|(?<secret>" + SecretWords + @"))"
        + @"(?<suffix>(?>(?:[A-Za-z0-9_.]|-(?!>)){0,32}))(?:\([^()\r\n]{0,32}\))?"
        + @"(?:[*_`""'\]]{0,3}[ \t]*(?:(?<explicit>:=|=>|[:=](?![/\\]))|->|(?<pipe>\|)|[\u2192\u2014])[ \t]*[*_`]{0,3}[ \t]*"
        + @"|(?:[*_`""'\]]{0,3}[ \t]*(?<explicit>[:=])[ \t]*[*_`]{0,3}|\*\*)[ \t]*\r?\n[ \t]{0,64}(?<next>)"
        + @"|[ \t]+[-\u2192\u2014\u2013][ \t]+"
        + @"|(?<prose>(?:[ \t]+(?<word>" + Word + @")){0,16}?[ \t]+(?<verb>is|are|was|were|will[ \t]+be|be|es|era|ser[a\u00E1]|to|en|a|como)[ \t]*[:=]?[ \t]+)"
        + @"|(?:[ \t]+(?<word>" + Word + @")){1,6}?[ \t]*[*_`]{0,3}[ \t]*(?<explicit>[:=](?![/\\]))[ \t]*[*_`]{0,3}[ \t]*"
        + @"|(?<prose>(?<=\b(?:new|nueva|nuevo)[ \t]{1,4}\w{2,24})[ \t]+(?=\S))"
        + @"|[ \t]+(?=N?['""]))"
        + @"(?:ConvertTo-SecureString[ \t]+(?:-String[ \t]+)?|N(?=['""]))?"
        + @"(?:" + QuotedValue + @"|\{[ \t]*""value""[ \t]*:[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""|(?<value>[^\s][^\r\n]{0,511}))",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex KeywordAssignment();

    // "password X", "contrase\u00F1a temporal X", "y pass X": a keyword, an optional adjective, then the value, with no separator.
    [GeneratedRegex(
        @"(?<![\w-])(?:password|passwd|passphrase|pwd|contrase(?:\u00F1|n)a|clave|(?<=\b(?:the|a|an|el|la|y|and|your|my|tu|mi)[ \t]+|/)pass)"
        + @"(?:[ \t]+(?:temp|temporal|temporary|initial|inicial|provisoria|provisional|new|nueva|nuevo|old|vieja|viejo|default))?"
        + @"[ \t]+(?<value>[^\s]{8,64})(?=[\s,;]|\.?$)",
        IgnoreCase | RegexOptions.Multiline,
        RegexTimeoutMilliseconds)]
    private static partial Regex BareKeywordValue();

    // "X is the sa password", "X es la contrase\u00F1a del sa".
    [GeneratedRegex(@"(?<![^\s""'`(])(?<value>[^\s""'`]{8,64})[ \t]+(?:is|es)[ \t]+(?:(?:the|la|el|my|mi|our|nuestra|your|tu)[ \t]+)?(?:[\w-]+[ \t]+){0,2}(?:password|passwd|contrase(?:\u00F1|n)a|clave)\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex ValueBeforeKeyword();

    // A line that is only a password label ("Password", "### Password", "**Password**"), then a line with the value.
    [GeneratedRegex(@"^[ \t]*(?:#{1,6}[ \t]+)?[*_]{0,2}(?:password|passwd|passphrase|pwd|contrase(?:\u00F1|n)a|clave)[*_]{0,2}[ \t]*\r?\n[ \t]*(?<value>[^\s]{8,64})[ \t]*\r?$", IgnoreCase | RegexOptions.Multiline, RegexTimeoutMilliseconds)]
    private static partial Regex LabelLineValue();

    // RSA-4096, PBKDF2-SHA512, SHA256withRSA: an algorithm named after a key or password word is not its value.
    [GeneratedRegex(@"^(?:(?:RSA|DSA|EC|ECDSA|ECDH|Ed25519|X25519|AES|DES|3DES|SHA|HMAC|PBKDF2|bcrypt|scrypt|argon2(?:id|i|d)?|MD5|ChaCha20)[\w-]*|\w+with\w+)$", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AlgorithmName();

    // A secret named in a sibling field: YAML and Kubernetes "- name: X" then "value: \u2026", JSON {"name": X, "value": \u2026}, and
    // .NET's <add key="X" value="\u2026"/>.
    [GeneratedRegex(
        @"-?[ \t]{0,64}name:[ \t]{0,16}[""']?(?<name>[\w.-]{1,128})[""']?[ \t]{0,16}\r?\n[ \t]{0,64}(?:-[ \t]{0,16})?value:[ \t]{0,16}(?:" + QuotedValue + @"|(?<value>[^\s""'][^\r\n]{0,511}))"
        + @"|""(?:name|key)""[ \t]*:[ \t]*""(?<name>[^""\r\n]{1,128})""[ \t]*,[ \t]*""value""[ \t]*:[ \t]*(?:" + QuotedValue + @"|(?<value>[^\s,}\]""']+))"
        + @"|<add[ \t]+key[ \t]*=[ \t]*""(?<name>[^""\r\n]{1,128})""[ \t]+value[ \t]*=[ \t]*(?:" + QuotedValue + @")",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex NameValuePair();

    // One object, element or YAML list item, whose name and value fields may come in any order.
    [GeneratedRegex(@"\{[^{}]{1,512}\}|<(?:add|input|setParameter|parameter|param|property)\b[^<>]{1,512}>|^(?<indent>[ \t]{0,32})-[ \t]+[^\r\n]{1,256}(?:\r?\n\k<indent>[ \t]{1,32}[^\s-][^\r\n]{0,256}){1,16}", IgnoreCase | RegexOptions.Multiline, RegexTimeoutMilliseconds)]
    private static partial Regex FieldGroup();

    [GeneratedRegex(@"(?<![\w-])[""']?(?:name|key)[""']?[ \t]*[:=][ \t]*[""']?(?<name>[\w.:-]{1,128})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NameField();

    [GeneratedRegex(@"(?<![\w-])[""']?value[""']?[ \t]*[:=][ \t]*(?:" + QuotedValue + @"|(?<value>[^\s,}'""<>/][^\s,}<>]{0,511}))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex ValueField();

    // "adminPassword": { "type": "securestring", "value": "\u2026" } written as text, the value within four lines.
    [GeneratedRegex(@"""(?<name>[\w.-]{0,64}(?:pass|pwd|secret|token|key)[\w.-]{0,64})""[ \t]*:[ \t]*\{(?:[^{}\r\n]*\r?\n){0,4}?[^{}\r\n]*?""value""[ \t]*:[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex WrappedValue();

    [GeneratedRegex(@"\bvariable[ \t]+""(?<name>[^""\r\n]{1,128})""[ \t]*\{[^{}]{0,512}?\bdefault[ \t]*=[ \t]*(?:" + QuotedValue + ")", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex TerraformVariableDefault();

    // password: |- (a YAML block scalar): the first indented line under it is the value.
    [GeneratedRegex(@"(?<![\w.-])(?<name>[\w.-]{1,64})[ \t]*:[ \t]*[|>][+-]?[0-9]?[ \t]*\r?\n[ \t]+(?<value>[^\s][^\r\n]{0,511})", Options, RegexTimeoutMilliseconds)]
    private static partial Regex YamlBlockScalar();

    [GeneratedRegex(@"<setting\b[^<>]{0,256}?\bname[ \t]*=[ \t]*[""'](?<name>[^""'\r\n]{1,128})[""'][^<>]{0,256}>\s{0,64}<value>(?<q>[^<\r\n]{1,512})</value>", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SettingElement();

    // PowerShell's Format-List: a "Name : X" line, then "Value : Y".
    [GeneratedRegex(@"^Name[ \t]*:[ \t]*(?<name>[^\r\n]{1,128}?)[ \t]*\r?\nValue[ \t]*:[ \t]*(?<value>[^\s][^\r\n]{0,511})", RegexOptions.Multiline | Options, RegexTimeoutMilliseconds)]
    private static partial Regex FormatListPair();

    // args:\n  - --password\n  - X: a flag and its value as two items of a YAML sequence.
    [GeneratedRegex(@"^[ \t]*-[ \t]+[""']?(?<name>--?[\w-]{0,40}(?:pass|pwd|secret|token|key)[\w-]{0,40})[""']?[ \t]*\r?\n[ \t]*-[ \t]+(?:" + QuotedValue + @"|(?<value>[^\s""'][^\r\n]{0,255}))", IgnoreCase | RegexOptions.Multiline, RegexTimeoutMilliseconds)]
    private static partial Regex YamlArgumentPair();

    // { "Password", "X" }, ("Password" "X"): a quoted keyword name, then a quoted value.
    [GeneratedRegex(@"(?<!:[ \t]*)""(?<name>[\w.:-]{1,64})""[ \t]*(?:,|[ \t])[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""(?![ \t]*:)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex QuotedPair();

    [GeneratedRegex(@"NetworkCredential\([ \t]*""[^""\r\n]*""[ \t]*,[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""", Options, RegexTimeoutMilliseconds)]
    private static partial Regex NetworkCredentialPassword();

    // The next non-empty line after a command that prints one secret.
    [GeneratedRegex(@"(?:Get-AzKeyVaultSecret\b[^\r\n]*-AsPlainText\b|jsonpath=['""]?\{\.data\.[^}\r\n]*\}['""]?[^\r\n]*\|[ \t]*base64[ \t]+(?:-d|--decode)\b|--query[ \t]+[""']?[\w.\[\]]*(?:key|password|secret|token|value)[\w.\[\]]*[""']?[ \t]+(?:-o|--output)[ \t]+tsv\b)[^\r\n]*\r?\n(?:[ \t]*\r?\n){0,4}[ \t]*(?<value>[^\s]{1,512})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex PrintedSecret();

    [GeneratedRegex(@"\btype[ \t]*=[ \t]*[""']?password\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex PasswordInputType();

    [GeneratedRegex(@"^https://[\w.-]{1,128}\.vault\.(?:azure\.net|azure\.cn|usgovcloudapi\.net|microsoftazure\.de)(?::443)?/secrets/", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex KeyVaultSecretUrl();

    [GeneratedRegex(@"""(?<name>[^""\\\r\n]{1,128})""[ \t]*:[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)*)""", Options, RegexTimeoutMilliseconds)]
    private static partial Regex JsonStringProperty();

    // Terraform state: random_password and random_string keep the value in "result", and "sensitive_attributes" names others.
    [GeneratedRegex(@"""type""[ \t]*:[ \t]*""random_(?:password|string)""[\s\S]{0,4096}?""result""[ \t]*:[ \t]*""(?<q>(?:[^""\\\r\n]|\\.)+)""", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TerraformRandomResult();

    [GeneratedRegex(@"""sensitive_attributes""\s*:\s*\[", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TerraformSensitiveAttributes();

    [GeneratedRegex(@"""type""\s*:\s*""get_attr""\s*,\s*""value""\s*:\s*""(?<name>[^""\r\n]{1,128})""", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TerraformAttributePath();

    [GeneratedRegex(@"<(?<name>[A-Za-z_][\w:.-]{0,63})(?:[ \t][^<>\r\n]{0,256})?>[ \t]*(?:\r?\n[ \t]{0,64})?(?:<!\[CDATA\[(?<q>(?:[^\]\r\n]|\](?!\]>)){1,512})\]\]>|(?<q>[^<\s](?:[^<\r\n]{0,510}[^<\s])?))[ \t]*(?:\r?\n[ \t]{0,64})?</\k<name>[ \t]*>", Options, RegexTimeoutMilliseconds)]
    private static partial Regex XmlElement();

    // .netrc writes the password straight after its word, on a line that names a machine or login, or on its own line.
    [GeneratedRegex(@"\bpassword[ \t]+(?<value>\S+)", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NetrcPassword();

    [GeneratedRegex(@"^[ \t]*(?:machine|default)\b", IgnoreCase | RegexOptions.Multiline, RegexTimeoutMilliseconds)]
    private static partial Regex NetrcLine();

    [GeneratedRegex(@"^[ \t]*password[ \t]+(?<value>\S+)[ \t]*\r?$", IgnoreCase | RegexOptions.Multiline, RegexTimeoutMilliseconds)]
    private static partial Regex NetrcPasswordAlone();

    [GeneratedRegex(@"(?:(?<![A-Za-z0-9])key|(?-i:(?<=[a-z])Key))(?<suffix>[A-Za-z0-9_.-]{0,32}?)[""']?[ \t]*(?::|=>|=)[ \t]*(?:""(?<value>(?:[^""\\\r\n]|\\.)*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s""',;]+))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex KeyField();

    // Azure returns its keys (storage, Service Bus, Cosmos DB) as 44, 64 or 88 base64 characters in a "value" or "*key" field.
    [GeneratedRegex(@"(?:value|key)\w{0,24}[""']?[ \t]*[:=][ \t]*[""']?(?<value>[A-Za-z0-9+/]{86}==|[A-Za-z0-9+/]{43}=|[A-Za-z0-9+/]{64})(?![A-Za-z0-9+/=])", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AzureKey();

    [GeneratedRegex(@"Authorization[""']?\s*[:=]\s*[""']?(?:Basic|Bearer|Token|Digest|SharedKey)\s+(?<value>[^\s""',;]{16,})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex(@"\bBasic\s+(?<value>[A-Za-z0-9+/]{8,}={0,2})", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex BasicCredential();

    [GeneratedRegex(@"(?<![A-Za-z0-9+.-])[A-Za-z][A-Za-z0-9+.-]{1,20}://[^\s:/@'""<>]{0,128}:(?<value>[^\s/'""<>]{1,256})@(?=[^\s/@'""<>]{1,256}(?:[/:?#\s'""<>]|$))", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UrlPassword();

    [GeneratedRegex(@"(?<![A-Za-z0-9+.-])[A-Za-z][A-Za-z0-9+.-]{1,20}://(?<value>[^\s:/@'""<>]{16,256})@", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UrlToken();

    [GeneratedRegex(@"\bIDENTIFIED[ \t]+(?:WITH[ \t]+\w+[ \t]+)?BY[ \t]+(?:PASSWORD[ \t]+)?N?(?:'(?<value>(?:[^'\r\n]|'')*)'|""(?<value>[^""\r\n]*)""|(?<value>[^\s;'""]+))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SqlIdentifiedBy();

    // Any option named for a secret (PowerShell's -Password, keytool's -storepass too), followed by a space, "=" or ":".
    [GeneratedRegex(@"(?<![\w-])-{1,2}(?<flag>[\w-]{0,40}?(?:" + FlagWords + @")[\w-]{0,40})(?:[ \t]+|=|:)(?:""(?<value>(?:[^""\\\r\n]|\\.)*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s""'|;&()]+))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SecretFlag();

    [GeneratedRegex(@"""(?<flag>-{1,2}[\w-]{0,40}?(?:" + FlagWords + @")[\w-]{0,40})""[ \t]*,[ \t]*""(?<value>(?:[^""\\\r\n]|\\.)*)""", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex JsonSecretFlag();

    // sqlcmd and bcp take -P.
    [GeneratedRegex(@"(?<![\w-])-P(?:[ \t]+|=)(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UppercasePasswordFlag();

    // MySQL clients take the password attached to -p; "-pass..." is a long option (-password, -passin), not "-p" and "ass...".
    [GeneratedRegex(@"(?<![\w-])-p(?=[^\s=:-])(?!ass)(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex AttachedPasswordFlag();

    [GeneratedRegex(@"(?<![\w-])-p[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex SpacedPasswordFlag();

    [GeneratedRegex(@"\b(?:mysql|mysqldump|mysqladmin|mariadb|sshpass|docker[ \t]+login|podman[ \t]+login|az(?:[ \t]+[\w-]+){0,3}?[ \t]+login|az[ \t]+sql|az[ \t]+(?:postgres|mysql)[ \t]+flexible-server|certutil|signtool|dotnet[ \t]+(?:dev-certs|nuget)|nuget|mongosh|mongo|psexec(?:64)?)\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex PasswordFlagCommand();

    // signtool /p, FreeRDP /p:, cmdkey /pass: and PsExec's /p.
    [GeneratedRegex(@"(?<![\w/:\\-])/p(?:ass)?(?::|[ \t]+)(?:" + ArgumentValue + ")", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SlashPasswordFlag();

    [GeneratedRegex(@"\b(?:signtool|[wx]freerdp|sdl-freerdp|cmdkey|psexec(?:64)?)\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SlashPasswordCommand();

    [GeneratedRegex(@"(?<![\w-])-a[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex RedisPasswordFlag();

    [GeneratedRegex(@"(?<![\w-])-w[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex LdapPasswordFlag();

    [GeneratedRegex(@"\bldap\w*", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex LdapCommand();

    [GeneratedRegex(@"(?<![\w/])/rp[ \t]+(?:" + ArgumentValue + ")", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SchtasksPasswordFlag();

    [GeneratedRegex(@"\bschtasks\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SchtasksCommand();

    // az keyvault secret set --value, az pipelines variable \u2026 --secret true --value, keys set --key-value, -SecretValue.
    [GeneratedRegex(@"(?<![\w-])(?:--value|--key-value|-SecretValue)(?:[ \t]+|=)(?:" + ArgumentValue + ")", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SecretValueFlag();

    [GeneratedRegex(@"\bkeyvault[ \t]+secret[ \t]+set\b|\bvariable(?:-group)?\b[^\r\n]*--secret[ \t]+true\b|\bkeys[ \t]+set\b|\bSet-AzKeyVaultSecret\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SecretSetCommand();

    // mysql -p followed by a password that starts with "ass", only after a mysql command on the line.
    [GeneratedRegex(@"(?<![\w-])-p(?=ass)(?<value>[^\s""']+)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex MysqlPassPassword();

    [GeneratedRegex(@"\b(?:mysql|mysqldump|mysqladmin|mariadb)\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex MysqlCommand();

    // setx NAME X, fish's set -x NAME X, [Environment]::SetEnvironmentVariable("NAME", "X"), dotnet user-secrets set "a:Password" X.
    [GeneratedRegex(
        @"\b(?:setx(?:[ \t]+/m)?|set[ \t]+-[gUux]{1,3})[ \t]+(?<name>[\w.-]{1,128})[ \t]+(?:" + ArgumentValue + ")"
        + @"|SetEnvironmentVariable\([ \t]*[""'](?<name>[^""'\r\n]{1,128})[""'][ \t]*,[ \t]*(?:" + QuotedValue + ")"
        + @"|user-secrets[ \t]+set[ \t]+[""']?(?<name>[^\s""']{1,128})[""']?[ \t]+(?:" + ArgumentValue + ")",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex NamedVariableValue();

    // printf '%s' 'X' | \u2026 login, \u2026 login \u2026 <<< 'X', and PowerShell's 'X' | ConvertTo-SecureString.
    [GeneratedRegex(
        @"\bprintf[ \t]+(?:(?:'[^'\r\n]*%s[^'\r\n]*'|""[^""\r\n]*%s[^""\r\n]*"")[ \t]+)?(?:" + ArgumentValue + @")[ \t]*\|[^\r\n|]{0,160}?(?:\blogin\b|--password-stdin|ConvertTo-SecureString)"
        + @"|(?:\blogin\b|--password-stdin)[^\r\n]{0,160}?<<<[ \t]*(?:" + ArgumentValue + ")"
        + @"|(?<![^\s;(=])(?:""(?<value>[^""\r\n]{1,256})""|'(?<value>[^'\r\n]{1,256})')[ \t]*\|[ \t]*(?:ConvertTo-SecureString\b|[^\r\n|]{0,128}?--password-stdin)",
        IgnoreCase,
        RegexTimeoutMilliseconds)]
    private static partial Regex PipedPassword();

    [GeneratedRegex(@"\bredis-cli\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex RedisCommand();

    [GeneratedRegex(@"(?<![\w-])-k[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex OpensslKeyFlag();

    [GeneratedRegex(@"\bopenssl\b", Options, RegexTimeoutMilliseconds)]
    private static partial Regex OpensslCommand();

    // curl -u and --user take "user:password"; smbclient -U takes "user%password".
    [GeneratedRegex(@"(?<![\w-])(?:-u|--user)(?:[ \t]+|=)[""']?[^\s:'""]{0,128}:(?<value>[^\s'""]+)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UserColonPassword();

    [GeneratedRegex(@"(?<![\w-])(?:-U|--user(?:name)?)(?:[ \t]+|=)[""']?[^\s%'""]{1,128}%(?<value>[^\s'""]+)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UserPercentPassword();

    [GeneratedRegex(@"ConvertTo-SecureString[ \t]+(?:-String[ \t]+)?(?:""(?<value>(?:[^""`\r\n]|`.)*)""|'(?<value>(?:[^'\r\n]|'')*)')", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex SecureStringLiteral();

    // openssl's -pass, -passin and -passout take "pass:<password>".
    [GeneratedRegex(@"(?<![\w-])pass:(?<value>[^\s'""]+)", Options, RegexTimeoutMilliseconds)]
    private static partial Regex OpensslPassArgument();

    [GeneratedRegex(@"\bnet[ \t]+user[ \t]+(?:""[^""\r\n]+""|[^\s""]+)[ \t]+(?:""(?<value>[^""\r\n]*)""|(?<value>[^\s/*""]\S*))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NetUserPassword();

    [GeneratedRegex(@"\bnet[ \t]+use[ \t]+(?:[A-Za-z]:[ \t]+|\*[ \t]+)?\\\\\S+[ \t]+(?:""(?<value>[^""\r\n]*)""|(?<value>[^\s/*""]\S*))", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex NetUsePassword();

    [GeneratedRegex(@"\bhtpasswd[ \t]+-[A-Za-z]*b[A-Za-z]*[ \t]+(?:-\S+[ \t]+){0,4}(?:\S+[ \t]+)?\S+[ \t]+(?:" + ArgumentValue + ")", Options, RegexTimeoutMilliseconds)]
    private static partial Regex HtpasswdPassword();

    [GeneratedRegex(@"\becho[ \t]+(?:-n[ \t]+)?(?:""(?<value>[^""\r\n]*)""|'(?<value>[^'\r\n]*)'|(?<value>[^\s|]+))[ \t]*\|[ \t]*(?:sudo[ \t]+)?(?:docker|podman|helm|oras|nerdctl|az)\b[^\r\n|]{0,128}?\blogin\b", Options, RegexTimeoutMilliseconds)]
    private static partial Regex EchoIntoLogin();

    [GeneratedRegex(@"\b(?:use|usa|us\u00E1)[ \t]+(?<value>[^\s]{1,256})[ \t]+(?:as|como)[ \t]+(?:(?:the|a|your|my|la|tu|su|new|nueva)[ \t]+){0,2}(?:password|passphrase|pwd|contrase(?:\u00F1|n)a|clave)\b", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex UseAsPassword();

    [GeneratedRegex(@"(?<pw>" + PasswordWords + @")|(?<secret>" + SecretWords + ")", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex KeywordInName();

    // Soft line breaks (quoted-printable "=" and a shell's "\"), string concatenations and line breaks.
    [GeneratedRegex(@"=\r?\n|[""'][ \t]*\+[ \t]*\r?\n?[ \t]*[""']|\\\r?\n[ \t]*|\r?\n[ \t]*", Options, RegexTimeoutMilliseconds)]
    private static partial Regex Joined();


    [GeneratedRegex(@"(?<![\w.])(?:(?:0x[0-9A-Fa-f]{1,2}|[0-9]{1,3})(?:[ \t]*,\s*|[ \t]+)){7,4096}(?:0x[0-9A-Fa-f]{1,2}|[0-9]{1,3})(?![\w.])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex CharacterCodes();

    // A run of character escapes ("\143\141\156…", "\x63\x61…") decoded on its own, so a hit lands on the run.
    [GeneratedRegex(@"(?:\\(?:u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{2}|[0-7]{2,3})){4,4096}", Options, RegexTimeoutMilliseconds)]
    private static partial Regex EscapeRun();

    [GeneratedRegex(@"<(?<name>/?[A-Za-z][A-Za-z0-9]{0,15})(?:[ \t][^<>\r\n]{0,256})?/?>", Options, RegexTimeoutMilliseconds)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\\(?:u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{2}|[0-7]{2,3}|[ntr""'\\/])", Options, RegexTimeoutMilliseconds)]
    private static partial Regex StringEscape();

    [GeneratedRegex(@"^\.(?:txt|json|ya?ml|xml|env|key|pem|pfx|ps1|sh|conf|config|ini|csv|log)$", IgnoreCase, RegexTimeoutMilliseconds)]
    private static partial Regex FileExtension();

    [GeneratedRegex(@";[ \t]*[A-Za-z][A-Za-z0-9 _.]{0,40}=", Options, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringTail();

    [GeneratedRegex(@"\G[ \t]*[A-Za-z][A-Za-z0-9 _.]{0,40}=", Options, RegexTimeoutMilliseconds)]
    private static partial Regex ConnectionStringNextField();

    [GeneratedRegex(@"^[A-Z][a-z]+$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TitleWord();

    [GeneratedRegex(@"^(?:[A-Za-z]+(?:[_.-][A-Za-z0-9]+)+|[A-Z][A-Z0-9_]*)$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex IdentifierShaped();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z_.-]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex LettersOnlyName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.-]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex TemplateName();

    [GeneratedRegex(@"^\{[^{}\s""':]+\}$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex BracedValue();

    [GeneratedRegex(@"^[0-9A-Fa-f]{32,}$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex HexKey();

    // Code that computes the value rather than holding it: a call, an index, a constructor, an await, a statement's end.
    [GeneratedRegex(
        @"^(?![A-Za-z]+\([0-9]+\)[!?.]?$)(?:(?:new|await|return|raise|throw|yield|lambda|not|typeof|nameof|default|async|var|let|const)[ \t]+[A-Za-z_(]"
        + @"|\((?:await\b|new\b|[A-Z][a-z]+-[A-Z])|[A-Z][a-z]+-[A-Z][A-Za-z]+(?:[ \t]|$)|(?:true|false|null|-?[0-9]+(?:\.[0-9]+)?)[ \t]*[,}\]]"
        + @"|[A-Za-z_]\w*(?:\??\.[A-Za-z_]\w*)*(?:<[^<>\r\n]{0,64}>)?[ \t]*(?:\((?:[^()\r\n]|\([^()\r\n]*\))*\)|\[[^\]\r\n]*\]|\?\?|\?\.|\|\||&&|;[ \t]*$|\)[;,]?[ \t]*$))",
        Options,
        RegexTimeoutMilliseconds)]
    private static partial Regex CodeExpression();

    // Templates and variables, ARM expressions and masks, code that reads a secret from somewhere rather than holding it,
    // App Service Key Vault references, resource types, e-mail addresses, YAML tags, word lists and a word ending a sentence.
    [GeneratedRegex(
        @"^(?![A-Za-z]+\([0-9]+\)[!?.]?$)(?:\{\{.*\}\}|<[A-Za-z_][A-Za-z _.-]{0,40}>|\$\(.*\)|\$\{.*\}|#\{[^}]*\}#|%[A-Za-z_]\w*%|\$\$?(?:env:)?[A-Za-z_][A-Za-z_]*|\[.*\]|\*+"
        + @"|[a-z_][A-Za-z_]*(?:\.[A-Za-z_][A-Za-z_]*)+(?:\[[^\]]*\]|\([^)]*\))*[;,]?|[A-Za-z_][\w.]*\(.*\)[;,]?"
        + @"|@Microsoft\.KeyVault\(.*\)|[A-Za-z]+\.[A-Za-z]+/[\w/.-]+@[0-9]{4}-[0-9]{2}-[0-9]{2}(?:-preview)?|[\w.+-]+@[A-Za-z][\w-]*(?:\.[A-Za-z][\w-]*)+"
        + @"|!(?:vault|Ref|Sub|GetAtt|ImportValue|Join|Select|Split|If|Equals|Not|And|Or|FindInMap|Base64|Cidr|GetAZs|Condition|include|env|unsafe|encrypted)\b(?:[ \t].*)?"
        + @"|[A-Za-z][A-Za-z_-]*(?:,[ \t]*[A-Za-z][A-Za-z_-]*)+|\p{L}+[.,;:)""'\]}?\u2026]{1,4}|\w+=[^,\s]*(?:,\w+=[^,\s]*)+"
        + @"|(?:\.{1,2}/|~/|/)[\w./-]*|[\w-]+\.(?:txt|json|ya?ml|xml|env|key|pem|pfx|crt|cer|ps1|sh|conf|config|ini|csv|log)"
        + @"|[0-9]{4}-[0-9]{2}-[0-9]{2}(?:[T ][0-9:.]+Z?)?|[0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?|[0-9]+h(?:[0-9]+m)?(?:[0-9]+s)?"
        + @"|[0-9]+(?:\.[0-9]+)?[ \t]*(?:ms|s|m|h|d|min|mins|minutes?|hours?|days?|weeks?|months?|years?|%|bytes|kb|mb|gb|characters?|chars?|per[ \t]+\w+)"
        + @"|(?:env|file|fd):\S+|stdin|@[A-Za-z_]+)$",
        Options,
        RegexTimeoutMilliseconds)]
    private static partial Regex NotAValue();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*://[^@\s]*$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex UrlWithoutCredentials();

    [GeneratedRegex(@"^[ \t]*-+(?:[ \t]+-+)+[ \t]*\r?$|^[ \t]*-{2,}[ \t]*\r?$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex DashRule();

    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-{3,}:?[ \t]*(?:\|[ \t]*:?-{3,}:?[ \t]*)+\|?[ \t]*\r?$", Options, RegexTimeoutMilliseconds)]
    private static partial Regex MarkdownRule();
}
