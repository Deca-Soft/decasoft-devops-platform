using System.Text.RegularExpressions;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A time formatted outside LocalTimeFormatter shows in UTC, or in the server's zone, whatever the viewer's zone is (DOP-13).
/// Read as text: a format passed in a variable is not seen.
/// </summary>
[TestClass]
public sealed partial class TimeFormattingTests
{
    private const string Formatter = "src/Decasoft.DevOpsPlatform.Web.UI/Time/LocalTimeFormatter.cs";

    [TestMethod]
    public void OnlyTheFormatterFormatsATime()
    {
        var root = UiSources.RepositoryRoot();
        var sources = UiSources.Files()
            .Select(file => (RelativePath: Path.GetRelativePath(root, file).Replace('\\', '/'), Source: File.ReadAllText(file)))
            .ToList();

        var offenders = FilesFormattingATime(sources);

        Assert.IsTrue(sources.Any(source => source.RelativePath == Formatter && FormatsATime(source.Source)),
            "The formatter no longer formats a time the way the check looks for: the check no longer matches the sources.");
        Assert.IsEmpty(offenders, $"Only {Formatter} may format a time; found in: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    [DataRow("""value.UtcDateTime.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture)""")]
    [DataRow("value.UtcDateTime.ToString(format, culture)")]
    [DataRow("value.LocalDateTime.ToString()")]
    [DataRow("""at.ToString("MMM d")""")]
    [DataRow("""at.ToString(@"yyyy-MM-dd")""")]
    [DataRow("""at.ToString("o", CultureInfo.InvariantCulture)""")]
    [DataRow("""at.ToString(format: "u")""")]
    [DataRow("""elapsed.ToString(@"hh\:mm")""")]
    [DataRow("""$"Scanned at {at:HH:mm}." """)]
    [DataRow("""$"Scanned on {at:MMM d}." """)]
    [DataRow("""string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd}", at)""")]
    [DataRow("""<span>@($"{row.Seen:t}")</span>""")]
    public void TheCheckFindsATimeFormattedWithAFormat(string source)
    {
        var offenders = FilesFormattingATime([("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Offender.razor", source)]);

        Assert.HasCount(1, offenders, source);
    }

    [TestMethod]
    [DataRow("""subscriptionId.ToString("D")""")]
    [DataRow("""count.ToString("N0", CultureInfo.InvariantCulture)""")]
    [DataRow("""ratio.ToString("0.00", CultureInfo.InvariantCulture)""")]
    [DataRow("look.Tone.ToString().ToLowerInvariant()")]
    [DataRow("""$"Removed {count:D} resources of {names} at {LocalTimeFormatter.Format(at, zone).Text}." """)]
    [DataRow("{ Status: InventoryScanStatus.Running } scan => Describe(scan),")]
    [DataRow("""{ Kind: s } => "odd" """)]
    [DataRow("""$"{(failed ? "add" : "odd")}" """)]
    [DataRow("public string Name { get; set; }")]
    public void TheCheckLeavesOtherFormatsAlone(string source)
    {
        var offenders = FilesFormattingATime([("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Innocent.cs", source)]);

        Assert.IsEmpty(offenders, source);
    }

    [TestMethod]
    public void TheFormatterItselfIsAllowed()
    {
        var offenders = FilesFormattingATime([(Formatter, """value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)""")]);

        Assert.IsEmpty(offenders);
    }

    private static IReadOnlyList<string> FilesFormattingATime(IEnumerable<(string RelativePath, string Source)> sources) =>
        [.. sources.Where(source => source.RelativePath != Formatter && FormatsATime(source.Source)).Select(source => source.RelativePath)];

    private static bool FormatsATime(string source) =>
        DateTimeToString().IsMatch(source)
        || ToStringWithLiteral().Matches(source).Any(match => IsTimeFormat(match.Groups["format"].Value))
        || InterpolationFormat().Matches(source).Any(match => IsTimeFormat(match.Groups["format"].Value));

    // Quoted literals and escapes are text; what is left must be date and time specifiers only. A single letter is a
    // standard format, counted only where no number or Guid format uses it (d, D, f, F, g, G and r, R are both).
    private static bool IsTimeFormat(string format)
    {
        if (format.Length == 1)
        {
            return "oOsuUtTMmYy".Contains(format[0], StringComparison.Ordinal);
        }

        var specifiers = QuotedOrEscaped().Replace(format, string.Empty);
        return specifiers.Any(char.IsLetter) && specifiers.All(c => "dfFghHKmMstyz:/-., ".Contains(c, StringComparison.Ordinal));
    }

    [GeneratedRegex(@"\b(?:Utc|Local)DateTime\s*\.\s*ToString\b")]
    private static partial Regex DateTimeToString();

    [GeneratedRegex("""\.\s*ToString\s*\(\s*(?:format\s*:\s*)?[@$]*"(?<format>[^"]*)"\s*[,)]""")]
    private static partial Regex ToStringWithLiteral();

    // An interpolation hole or composite item whose format follows the colon directly; a pattern's colon is followed by a space.
    [GeneratedRegex("""\{[^{}"\r\n]*:(?<format>[^{}"\s][^{}"\r\n]*)\}""")]
    private static partial Regex InterpolationFormat();

    [GeneratedRegex("""'[^']*'|"[^"]*"|\\.""")]
    private static partial Regex QuotedOrEscaped();
}
