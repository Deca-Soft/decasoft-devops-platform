using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A time formatted outside LocalTimeFormatter shows in UTC, or in the server's zone, whatever the viewer's zone is (DOP-13).
/// .cs files are compiled and checked by type; .razor files are read as text, so a time in their @code C# is seen only
/// through its member's name.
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
        Assert.IsTrue(CompiledFindings([.. sources.Where(source => source.RelativePath.EndsWith(".cs", StringComparison.Ordinal))]).ContainsKey(Formatter),
            "The compiled check finds no time printed even in the formatter: the UI sources no longer bind to their types.");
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

    [TestMethod]
    [DataRow("""$"Started {scan.StartedAtUtc}" """)]
    [DataRow("""TimedText.Of($"Removed at {at}")""")]
    [DataRow("""at.ToString("g", culture)""")]
    [DataRow("at.ToString(culture)")]
    [DataRow("at.ToString()")]
    [DataRow("local.ToShortTimeString()")]
    [DataRow("local.ToLongDateString()")]
    [DataRow("""string.Format("{0}", at)""")]
    [DataRow("""string.Format(culture, "{0} and {1}", count, maybe)""")]
    [DataRow("maybe?.ToString()")]
    [DataRow("maybe.ToString()")]
    [DataRow("\"Seen \" + scan.StartedAtUtc")]
    [DataRow("new StringBuilder().Append(local)")]
    [DataRow("(object)at")]
    public void TheCompiledCheckFindsATimeTurnedIntoText(string expression)
    {
        var offenders = FilesFormattingATime([(ProbeFile, InProbe(expression))]);

        Assert.HasCount(1, offenders, expression);
    }

    [TestMethod]
    [DataRow("LocalTimeFormatter.Format(at, zone).Text")]
    [DataRow("""TimedText.Of($"Removed {count} at {LocalTimeFormatter.Format(scan.StartedAtUtc, zone)}")""")]
    [DataRow("""subscriptionId.ToString("D")""")]
    [DataRow("count.ToString(culture)")]
    [DataRow("at < DateTimeOffset.UnixEpoch")]
    [DataRow("at.AddHours(1)")]
    [DataRow("at.UtcDateTime.Year.ToString(culture)")]
    [DataRow("""$"{count} resources in {zone}" """)]
    public void TheCompiledCheckLeavesTimesThatStayTimesAlone(string expression)
    {
        var offenders = FilesFormattingATime([(ProbeFile, InProbe(expression))]);

        Assert.IsEmpty(offenders, expression);
    }

    [TestMethod]
    [DataRow("<span>@scan.StartedAtUtc</span>")]
    [DataRow("<p>@refusal.ApprovedAt</p>")]
    [DataRow("<td>@(row.SeenTime)</td>")]
    [DataRow("<td>@row?.LastScan.FinishedAtUtc</td>")]
    [DataRow("""@code { private string Line => $"Scanning since {scan.StartedAtUtc}"; }""")]
    public void TheMarkupCheckFindsATimeShownOutsideTheTimeComponents(string markup)
    {
        var offenders = FilesFormattingATime([("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Offender.razor", markup)]);

        Assert.HasCount(1, offenders, markup);
    }

    [TestMethod]
    [DataRow("""<LocalTime Value="row.LastSeen" />""")]
    [DataRow("""<TimedTextView Value="scanLine" />""")]
    [DataRow("""<LocalTime Value="@LocalTimeFormatter.Format(scan.StartedAtUtc, TimeZone.TimeZoneId)" />""")]
    [DataRow("<span>@row.Name · @row.Location</span>")]
    [DataRow("@inject IUserTimeZone TimeZone")]
    [DataRow("<p>@(LocalTimeFormatter.Format(scan.StartedAtUtc, zone).Text)</p>")]
    public void TheMarkupCheckLeavesTheTimeComponentsAndOtherValuesAlone(string markup)
    {
        var offenders = FilesFormattingATime([("src/Decasoft.DevOpsPlatform.Web.UI/Pages/Innocent.razor", markup)]);

        Assert.IsEmpty(offenders, markup);
    }

    [TestMethod]
    [DataRow("at")]
    [DataRow("local")]
    [DataRow("maybe")]
    [DataRow("(DateTime?)local")]
    public void ATimedTextCannotTakeARawTime(string hole)
    {
        var diagnostics = Compile(InProbe($$"""TimedText.Of($"Removed at {{{hole}}}")""")).GetDiagnostics();

        var refused = Assert.ContainsSingle(diagnostic => diagnostic.Id == "CS0619", diagnostics, string.Join(Environment.NewLine, diagnostics));
        Assert.Contains("LocalTimeFormatter", refused.GetMessage(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void TheProbeCompilesAgainstTheRealTypes()
    {
        var errors = Compile(InProbe("LocalTimeFormatter.Format(at, zone).Text")).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
    }

    private const string ProbeFile = "src/Decasoft.DevOpsPlatform.Web.UI/Inventory/Probe.cs";

    private static string InProbe(string expression) => $$"""
        using System;
        using System.Globalization;
        using System.Text;
        using Decasoft.DevOpsPlatform.Web.UI.Time;

        public sealed record LastScan(DateTimeOffset? FinishedAtUtc);

        public sealed record ScanProbe(DateTimeOffset StartedAtUtc);

        public static class Probe
        {
            public static void Show(DateTimeOffset at, DateTime local, DateTimeOffset? maybe, CultureInfo culture, ScanProbe scan, Guid subscriptionId, int count, string? zone)
            {
                _ = {{expression}};
            }
        }
        """;

    private static CSharpCompilation Compile(string source) => Compile([(ProbeFile, source)]);

    // The UI's own types come from source; Web.UI.dll is referenced as well, and its source wins (CS0436, a warning).
    private static CSharpCompilation Compile(IEnumerable<(string RelativePath, string Source)> sources) =>
        CSharpCompilation.Create(
            "UiSources",
            sources.Select(source => CSharpSyntaxTree.ParseText(source.Source, path: source.RelativePath))
                .Append(CSharpSyntaxTree.ParseText(ImplicitUsings, path: "ImplicitUsings.cs")),
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // What ImplicitUsings gives Web.UI (Razor SDK) and the host (Web SDK); without it no UI file binds to System's types.
    private const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Builder;
        global using Microsoft.AspNetCore.Hosting;
        global using Microsoft.AspNetCore.Http;
        global using Microsoft.AspNetCore.Routing;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Extensions.Hosting;
        global using Microsoft.Extensions.Logging;
        """;

    // What this test run itself loads: the .NET and ASP.NET Core frameworks, Web.UI, the host and every package they use.
    private static readonly Lazy<MetadataReference[]> References = new(() =>
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path))]);

    /// <summary>Each offending file, with the line and the way a time is turned into text there.</summary>
    private static IReadOnlyList<string> FilesFormattingATime(IEnumerable<(string RelativePath, string Source)> sources)
    {
        var all = sources.ToList();
        var compiled = CompiledFindings([.. all.Where(source => source.RelativePath.EndsWith(".cs", StringComparison.Ordinal))]);
        return [.. all
            .Where(source => source.RelativePath != Formatter)
            .Select(source => (source.RelativePath, Findings: (compiled.GetValueOrDefault(source.RelativePath) ?? [])
                .Concat(FormatsATime(source.Source) ? ["a date format"] : [])
                .Concat(source.RelativePath.EndsWith(".razor", StringComparison.Ordinal) ? MarkupFindings(source.Source) : [])
                .Distinct(StringComparer.Ordinal)
                .ToList()))
            .Where(file => file.Findings.Count > 0)
            .Select(file => $"{file.RelativePath} ({string.Join("; ", file.Findings)})")];
    }

    // In .cs files, by type: a DateTime or DateTimeOffset (or either nullable) printed through ToString, ToShort*/ToLong*,
    // an interpolation hole, or a conversion to object, string or IFormattable (a string.Format argument, a "+" with a string).
    private static Dictionary<string, List<string>> CompiledFindings(IReadOnlyList<(string RelativePath, string Source)> files)
    {
        var findings = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (files.Count == 0)
        {
            return findings;
        }

        var compilation = Compile(files);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (Finding(model, node) is { } finding)
                {
                    var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    if (!findings.TryGetValue(tree.FilePath, out var list))
                    {
                        findings[tree.FilePath] = list = [];
                    }

                    list.Add(string.Create(CultureInfo.InvariantCulture, $"line {line}: {finding}"));
                }
            }
        }

        return findings;
    }

    private static readonly HashSet<string> TextMethods =
        new(StringComparer.Ordinal) { "ToString", "ToShortDateString", "ToShortTimeString", "ToLongDateString", "ToLongTimeString" };

    private static string? Finding(SemanticModel model, SyntaxNode node)
    {
        switch (node)
        {
            case InterpolationSyntax hole when IsTime(model.GetTypeInfo(hole.Expression).Type):
                return "a time in an interpolation hole";
            case InvocationExpressionSyntax call
                when (model.GetSymbolInfo(call).Symbol ?? model.GetSymbolInfo(call).CandidateSymbols.FirstOrDefault()) is IMethodSymbol method
                    && TextMethods.Contains(method.Name) && IsTime(method.ContainingType):
                return $"{method.Name} on a time";
            case CastExpressionSyntax cast when IsText(model.GetTypeInfo(cast).Type) && IsTime(model.GetTypeInfo(cast.Expression).Type):
                return "a time cast to text";
            case ExpressionSyntax expression when model.GetTypeInfo(expression) is { Type: var type, ConvertedType: var converted }
                && IsTime(type) && IsText(converted):
                return $"a time converted to {converted!.Name}";
            default:
                return null;
        }
    }

    private static bool IsTime(ITypeSymbol? type) =>
        type is { SpecialType: SpecialType.System_DateTime }
            or INamedTypeSymbol { Name: "DateTimeOffset", ContainingNamespace.Name: "System", ContainingNamespace.ContainingNamespace.IsGlobalNamespace: true }
        || (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable && IsTime(nullable.TypeArguments[0]));

    private static bool IsText(ITypeSymbol? type) =>
        type is { SpecialType: SpecialType.System_Object or SpecialType.System_String or SpecialType.System_ValueType }
            or INamedTypeSymbol { Name: "IFormattable" or "ISpanFormattable" or "IUtf8SpanFormattable", ContainingNamespace.Name: "System" };

    // In .razor files, by name: an @ expression or an interpolation hole whose last member ends in Utc, At or Time,
    // anywhere but inside a LocalTime or TimedTextView tag.
    private static IEnumerable<string> MarkupFindings(string markup)
    {
        var outside = TimeComponent().Replace(markup, string.Empty);
        return ImplicitExpression().Matches(outside)
            .Concat(ExplicitExpression().Matches(outside))
            .Concat(InterpolatedMember().Matches(outside))
            .Select(match => match.Groups["last"].Value)
            .Where(member => TimeLikeName().IsMatch(member))
            .Select(member => $"{member} shown outside LocalTime");
    }

    [GeneratedRegex(@"<(?:LocalTime|TimedTextView)\b[^>]*>")]
    private static partial Regex TimeComponent();

    [GeneratedRegex(@"@(?:[A-Za-z_]\w*\??\.)*(?<last>[A-Za-z_]\w*)")]
    private static partial Regex ImplicitExpression();

    [GeneratedRegex(@"@\((?:[^()]|\([^()]*\))*?(?<last>[A-Za-z_]\w*)\s*\)")]
    private static partial Regex ExplicitExpression();

    [GeneratedRegex(@"\{(?:[A-Za-z_]\w*\??\.)*(?<last>[A-Za-z_]\w*)(?::[^{}]*)?\}")]
    private static partial Regex InterpolatedMember();

    [GeneratedRegex("(?:Utc|At|Time)$")]
    private static partial Regex TimeLikeName();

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
