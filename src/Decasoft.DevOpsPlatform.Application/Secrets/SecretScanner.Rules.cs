using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

public sealed partial class SecretScanner
{
    private const int MinimumPasswordLength = 6;
    private const int MinimumSingleClassPasswordLength = 12;
    private const double MinimumPasswordEntropy = 2.0;
    private const double MinimumSingleClassPasswordEntropy = 3.0;
    private const int MinimumSecretLength = 8;
    private const double MinimumSecretEntropy = 2.5;
    private const int MinimumStrongLength = 16;
    private const double MinimumStrongEntropy = 3.5;
    private const int MinimumSqlPasswordLength = 3;

    private static readonly string[] KeywordStems = ["pass", "pw", "psw", "secret", "token", "key", "credential", "clave", "contrase"];

    /// <summary>Where each keyword of <see cref="KeywordAssignment"/> can start: the pattern is tried there and nowhere else.</summary>
    private static readonly string[] KeywordStarts =
        ["pass", "pw", "psw", "secret", "token", "api", "access", "private", "account", "primary", "secondary", "master", "credential", "clave", "contrase", "sas"];

    // Each detector runs only when the text holds one of its words (one from each list): an ordinary text skips most of them.
    private static readonly Detector[] Detectors =
    [
        new(SecretKind.PrivateKey, PrivateKeyBlock(), Whole, [["-----begin", "putty-user-key"]], TokenShape: true),
        new(SecretKind.Jwt, Jwt(), Whole, [["eyj"]], TokenShape: true),
        new(SecretKind.EntraClientSecret, EntraClientSecret(), Whole, [["q~"]], TokenShape: true),
        new(SecretKind.AzureDevOpsPat, AzureDevOpsPat(), Whole, [["azdo"]], TokenShape: true),
        new(SecretKind.AzureDevOpsLegacyPat, LegacyAzureDevOpsPat(), Whole, [], TokenShape: true),
        new(SecretKind.GitHubToken, GitHubToken(), Whole, [["ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_"]], TokenShape: true),
        new(SecretKind.AnthropicKey, AnthropicKey(), Whole, [["sk-ant-"]], TokenShape: true),
        new(SecretKind.AwsAccessKeyId, AwsAccessKeyId(), Whole, [["akia", "asia", "abia", "acca"]], TokenShape: true),
        new(SecretKind.ConnectionStringSecret, ConnectionStringSecret(), JudgeConnectionString, [["password", "pwd", "accountkey", "sharedaccesskey"]]),
        new(SecretKind.SasSignature, SasSignature(), Value(_ => true), [["sig="]]),
        new(SecretKind.AwsSecretAccessKey, AwsSecretAccessKey(), Value(_ => true), [["secret"]]),
        new(SecretKind.KeywordToken, KeywordAssignment(), JudgeKeyword, [KeywordStems], Anchors: KeywordStarts),
        new(SecretKind.KeywordToken, NameValuePair(), JudgeNamedValue, [["name", "key"], KeywordStems]),
        new(SecretKind.KeywordToken, XmlElement(), JudgeNamedValue, [["</"], KeywordStems]),
        new(SecretKind.KeywordToken, NetrcPassword(), OnLineAfter(NetrcLine()), [["password"], ["machine", "login", "default"]]),
        new(SecretKind.KeywordToken, NetrcPasswordAlone(), Value(Keyword.Password.Accepts), [["password"]]),
        new(SecretKind.KeyField, KeyField(), Value(IsStrong), [["key"]]),
        new(SecretKind.AzureKey, AzureKey(), JudgeAzureKey, [["value", "key"]]),
        new(SecretKind.AuthorizationHeader, AuthorizationHeader(), Value(_ => true), [["authorization"]]),
        new(SecretKind.UrlCredential, UrlPassword(), Value(Keyword.Password.Accepts), [["://"], ["@"]]),
        new(SecretKind.UrlCredential, UrlToken(), Value(Keyword.Secret.Accepts), [["://"], ["@"]]),
        new(SecretKind.SqlPassword, SqlIdentifiedBy(), Value(value => value.Length >= MinimumSqlPasswordLength && !IsNotAValue(value)), [["identified"]]),
        new(SecretKind.CommandLinePassword, SecretFlag(), JudgeFlag, [["-"], ["pass", "pw", "secret", "key", "token"]]),
        new(SecretKind.CommandLinePassword, JsonSecretFlag(), JudgeFlag, [["\"-"], ["pass", "pw", "secret", "key", "token"]]),
        new(SecretKind.CommandLinePassword, UppercasePasswordFlag(), Value(Keyword.Password.Accepts), [["-p"]]),
        new(SecretKind.CommandLinePassword, AttachedPasswordFlag(), Value(Keyword.Password.Accepts), [["-p"]]),
        new(SecretKind.CommandLinePassword, SpacedPasswordFlag(), OnLineAfter(PasswordFlagCommand()), [["-p"], ["mysql", "mariadb", "sshpass", "login", "sql"]]),
        new(SecretKind.CommandLinePassword, OpensslKeyFlag(), OnLineAfter(OpensslCommand()), [["-k"], ["openssl"]]),
        new(SecretKind.CommandLinePassword, UserColonPassword(), Value(Keyword.Password.Accepts), [["-u", "--user"], [":"]]),
        new(SecretKind.CommandLinePassword, SecureStringLiteral(), Value(value => value.Length > 0 && !IsNotAValue(value)), [["convertto-securestring"]]),
        new(SecretKind.CommandLinePassword, OpensslPassArgument(), Value(Keyword.Password.Accepts), [["pass:"]]),
        new(SecretKind.CommandLinePassword, NetUserPassword(), Value(Keyword.Password.Accepts), [["net"], ["user"]]),
        new(SecretKind.CommandLinePassword, HtpasswdPassword(), Value(Keyword.Password.Accepts), [["htpasswd"]]),
        new(SecretKind.CommandLinePassword, EchoIntoLogin(), Value(Keyword.Password.Accepts), [["echo"], ["login"]]),
    ];

    private static readonly string[] NameSuffixes =
    [
        "name", "id", "ids", "uri", "url", "ref", "reference", "count", "type", "path", "file", "version", "length", "expiry",
        "expires", "expiresat", "expiration", "lifetime", "endpoint", "header", "policy", "policies", "profile", "profiles",
        "hint", "reset", "required", "changed", "field", "label", "prompt", "minlength", "maxlength", "complexity", "rotation",
        "store", "vault", "env", "variable", "param", "parameter", "mode", "enabled", "disabled", "status", "stdin", "provider",
    ];

    private static readonly HashSet<string> PlaceholderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "changeme", "change-me", "password", "passwd", "secret", "token", "none", "null", "nil", "empty", "redacted", "todo",
        "tbd", "example", "sample", "placeholder", "yourpassword", "your-password", "your_password", "mypassword", "true",
        "false", "undefined", "string", "required", "optional", "hidden", "masked", "secure", "securestring", "notset",
        "not-set", "unset",
    };

    private delegate (int Start, int Length)? Judge(Match match, CopyText copy);

    private static (int Start, int Length)? Whole(Match match, CopyText copy) => (match.Index, match.Length);

    private static Judge Value(Func<string, bool> accept) =>
        (match, _) => match.Groups["value"] is { Success: true } value && accept(value.Value) ? (value.Index, value.Length) : null;

    // "pw.txt |" is a file and a shell pipe, not a key and a Markdown cell: a cell needs a table row around it.
    private static (int Start, int Length)? JudgeKeyword(Match match, CopyText copy)
    {
        if (FileExtension().IsMatch(match.Groups["suffix"].Value)
            || (match.Groups["pipe"].Success && !copy.Text.AsSpan(copy.LineStart(match.Index), match.Index - copy.LineStart(match.Index)).Contains('|')))
        {
            return null;
        }

        return JudgeValue(match, Keyword.Of(match), connectionString: match.Groups["lead"].Success, prose: match.Groups["prose"].Success);
    }

    private static (int Start, int Length)? JudgeNamedValue(Match match, CopyText copy) =>
        Keyword.OfName(match.Groups["name"].Value) is { } keyword ? JudgeValue(match, keyword, connectionString: false, prose: false) : null;

    /// <summary>
    /// A quoted value is judged whole. An unquoted one is judged as the rest of its line and as its first token, so a value
    /// holding a comma, a semicolon or a space is still read whole; a connection string's field ends at its semicolon.
    /// </summary>
    private static (int Start, int Length)? JudgeValue(Match match, Keyword keyword, bool connectionString, bool prose)
    {
        if (match.Groups["q"] is { Success: true } quoted)
        {
            return quoted.Length > 0 && keyword.Accepts(quoted.Value) ? (quoted.Index, quoted.Length) : null;
        }

        if (match.Groups["value"] is not { Success: true } value)
        {
            return null;
        }

        var rest = value.Value.TrimEnd().TrimEnd('|', '*', '`').TrimEnd();
        if (rest.Length == 0 || rest[0] is '{' or '[' or '(')
        {
            return null;
        }

        var token = rest.Split([' ', '\t'], 2)[0];
        var field = token.Split([';', ','], 2)[0];
        var segment = rest.Split(';', 2)[0].TrimEnd();
        string[] candidates = keyword.NameLike ? [field]
            : connectionString || ConnectionStringTail().IsMatch(rest) ? [segment]
            : prose ? [token]
            : [rest, token];

        foreach (var candidate in candidates)
        {
            if (candidate.Length > 0 && keyword.Accepts(candidate))
            {
                return (value.Index, candidate.Length);
            }
        }

        return null;
    }

    private static (int Start, int Length)? JudgeConnectionString(Match match, CopyText copy)
    {
        var value = match.Groups["value"];
        var text = value.Value.TrimEnd();
        var braced = match.Groups["braced"].Success;
        var accepted = (match.Groups["lead"].Success || match.Groups["trail"].Success)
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

    private static (int Start, int Length)? JudgeFlag(Match match, CopyText copy)
    {
        var keyword = Keyword.OfName(match.Groups["flag"].Value.TrimStart('-'));
        var value = match.Groups["value"];
        return keyword is not null && value.Success && !value.Value.StartsWith('-') && keyword.Accepts(value.Value) ? (value.Index, value.Length) : null;
    }

    /// <summary>A flag that means a password only on the command line of some tools: mysql's -p, sshpass's -p, openssl's -k.</summary>
    private static Judge OnLineAfter(Regex command) =>
        (match, copy) => match.Groups["value"] is { Success: true } value
            && copy.CommandBefore(command, match.Index)
            && Keyword.Password.Accepts(value.Value)
                ? (value.Index, value.Length)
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

    // A secret, token or key is machine-made: a name made only of letters ("order_id", "DefaultAzureCredential") is a reference.
    private static bool IsSecretValue(string value)
    {
        value = value.Trim();
        return !IsNotAValue(value)
            && !LettersOnlyName().IsMatch(value)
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

    /// <summary>A placeholder, a variable, a reference to code or configuration, a mask, or a URL with no password in it.</summary>
    private static bool IsNotAValue(string value)
    {
        value = value.Trim();
        return value.Length == 0
            || PlaceholderWords.Contains(value)
            || value.Distinct().Count() == 1
            || IsPlaceholderName(value)
            || NotAValue().IsMatch(value)
            || UrlWithoutCredentials().IsMatch(value);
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

    private sealed record Detector(SecretKind Kind, Regex Pattern, Judge Judge, string[][] Needles, bool TokenShape = false, string[]? Anchors = null)
    {
        public bool MayMatch(string text) =>
            Needles.All(anyOf => anyOf.Any(needle => text.Contains(needle, StringComparison.OrdinalIgnoreCase)));

        // A pattern with many alternatives behind lookbehinds is slow to try at every position; one starting with \G is tried
        // only where an anchor word starts.
        public IEnumerable<Match> Matches(string text)
        {
            if (Anchors is null)
            {
                foreach (Match match in Pattern.Matches(text))
                {
                    yield return match;
                }

                yield break;
            }

            var starts = new List<int>();
            foreach (var anchor in Anchors)
            {
                for (var at = text.IndexOf(anchor, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(anchor, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    starts.Add(at);
                }
            }

            starts.Sort();
            var next = 0;
            foreach (var start in starts)
            {
                if (start < next)
                {
                    continue;
                }

                var match = Pattern.Match(text, start);
                if (match.Success)
                {
                    next = match.Index + Math.Max(1, match.Length);
                    yield return match;
                }
            }
        }
    }

    /// <summary>The keyword a match or a name carries, and how strictly its value is judged.</summary>
    private sealed class Keyword(bool password, bool nameLike)
    {
        public static readonly Keyword Password = new(password: true, nameLike: false);

        public static readonly Keyword Secret = new(password: false, nameLike: false);

        public bool NameLike { get; } = nameLike;

        public bool Accepts(string value) => NameLike ? IsStrong(value) : password ? IsPassword(value) : IsSecretValue(value);

        public static Keyword Of(Match match) =>
            new(match.Groups["pw"].Success, IsNameSuffix(match.Groups["suffix"].Value));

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

    /// <summary>A copy's text, with the line starts a rule asks for worked out once.</summary>
    private sealed class CopyText(string text)
    {
        private readonly Dictionary<Regex, Dictionary<int, int>> _commands = [];
        private int[]? _lineStarts;

        public string Text { get; } = text;

        public int LineStart(int index)
        {
            _lineStarts ??= [0, .. Text.Select((character, at) => (character, at)).Where(pair => pair.character == '\n').Select(pair => pair.at + 1)];
            var line = Array.BinarySearch(_lineStarts, index);
            return _lineStarts[line >= 0 ? line : ~line - 1];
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
