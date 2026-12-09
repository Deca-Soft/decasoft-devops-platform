using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.IntegrationTests;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Timed by the wall clock, so a busy machine fails them: they run in the nightly pipeline and on demand, not in CI. Other
// tests in this process running beside these would measure the machine, not the scan.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(EnabledVariable)]
[DoNotParallelize]
public sealed class ScanCostTests
{
    public const string EnabledVariable = "DEVOPSAPP_TIMING_TESTS";
    public const string ClockFactorVariable = "DEVOPSAPP_TIMING_CLOCK_FACTOR";
    private const long DefaultClockFactor = 2;
    private const long MaximumClockFactor = 16;

    // Twice the real clock on a developer's machine, as margin for slower hosting. The nightly sets 1: its agent stands in for
    // the smallest hosting, so there the scaled clock is the real budget (DOP-182).
    private static long s_clockFactor = DefaultClockFactor;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static void ReadClockFactor(TestContext context) =>
        s_clockFactor = ClockFactorOf(Environment.GetEnvironmentVariable(ClockFactorVariable));

    internal static long ClockFactorOf(string? value)
    {
        if (value is null)
        {
            return DefaultClockFactor;
        }

        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var factor) && factor is >= 1 and <= MaximumClockFactor)
        {
            return factor;
        }

        throw new InvalidOperationException(
            $"{ClockFactorVariable} must be a whole number from 1 to {MaximumClockFactor}, or unset for {DefaultClockFactor}; it is '{value}'.");
    }

    // mysql's line was quadratic in round 2, so it keeps the 50 ms the round set; the others must stay well under the budget.
    public static IEnumerable<object[]> Repetitions =>
    [
        ["mysql", "mysql ", 50],
        ["mysql and -p", "mysql -p ", 125],
        ["openssl", "openssl -k ", 125],
        ["password words", "password word ", 125],
        ["machine and login", "machine login ", 125],
        ["url schemes", "https://a:", 125],
        ["escapes", "\u001B]", 125],
        ["percent escapes", "%25", 125],
        ["html escapes", "&amp;", 125],
        ["base64 run", "QUJD", 125],
        ["begin private key", "-----BEGIN PRIVATE KEY-----", 125],
        ["flag soup", " -password-token-secret-", 125],
        ["blank runs before a name", new string(' ', 4096) + "name password\n", 125],
        ["password labels", "Password:\n", 125],
        ["objects", "{name: x, value: y} ", 125],
        ["argument arrays", "[\"mysql\",\"-p\",", 125],
        ["key vault ids", "\"id\": \"https://kv.vault.azure.net/secrets/a\", ", 125],
        ["base64 fields", "auth: QUJDREVGR0hJSktMTU5PUA== ", 125],
        ["table headers", "user\tpassword\n", 125],
        ["terraform sensitive attributes", "\"sensitive_attributes\": [[{\"type\": \"get_attr\", \"value\": \"value\"}]], \"value\": \"x\", ", 125],
        ["verb chains", "the password is a b c d e f to g en h ", 125],
        ["html tags", "<td>password</td><td>x</td> ", 125],
        ["sensitive placeholders", "<sensitive>", 125],
        ["sensitive placeholder assignments", "x = <sensitive> ", 125],
        ["bearer words", "Bearer Bearer ", 125],
        ["tool names on one line", "curl plink lftp winrs rar ssh-keygen gh secret set nuget push kubectl pulumi vault kv get variable ", 125],
        ["misspelled keywords", "pasword: p@ssw0rd p a s s w o r d contra ", 125],
        ["one-token lines under a label", "the new password\nTq7abc9x9\n", 125],
        ["tokens before a keyword", "Tq7abc9x9 a b c d e f g password ", 125],
    ];

    public static IEnumerable<object[]> QuarterMegabyteTexts =>
    [
        ["web log", WebLog(), true],
        ["terraform state", TerraformState(), false],
        ["flag soup", FlagSoup(), false],
        ["a line of contra", ContraLine(), false],
        ["a line of contra before values", ContraBeforeValues(), false],
        ["a line of sensitive placeholders", LineOf("<sensitive>"), false],
        ["a line of sensitive placeholder assignments", LineOf("x = <sensitive> "), false],
        ["code fences", CodeFences(), true],
        ["mixed lines with one tag", MixedLines(), true],
        ["name and value table rows with an invisible character in each name", NameValueRows(), false],
        ["name and value tables past a PATH row and a line of dots, six-word names holding an invisible character", NamesFillingTheirColumn(5_150), false],
    ];

    public static IEnumerable<object[]> TimedTexts => [.. QuarterMegabyteTexts, ["prose", ScanBudgetTests.ProseOf(250 * 1024), false]];

    // Named by the label alone: a quarter megabyte in each test's name would fill the logs and the results file.
    public static string LabelOf(System.Reflection.MethodInfo method, object[] row) => $"{method.Name} ({row[0]})";

    [TestMethod]
    public void AQuarterMegabyteWebLogFinishesWithinTheBudgetOfTheScaledClock()
    {
        var scan = ScanOnTheScaledClock(CanarySet.FromValues([Canary("weblog")]), WebLog());

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void AQuarterMegabyteOfTerraformStateFinishesWithinTheBudgetOfTheScaledClock()
    {
        var scan = ScanOnTheScaledClock(CanarySet.None, TerraformState());

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void AQuarterMegabyteOfFlagSoupFinishesWithinTheBudgetOfTheScaledClock()
    {
        var scan = ScanOnTheScaledClock(CanarySet.None, FlagSoup());

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // "contra" is judged by the lines around it: one quarter-megabyte line full of it must not cost the square of its length.
    [TestMethod]
    public void AQuarterMegabyteLineOfContraFinishesWithinTheBudgetOfTheScaledClock()
    {
        var scan = ScanOnTheScaledClock(CanarySet.None, ContraLine());

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // Terraform's "<sensitive>" is read as an HTML tag: a quarter-megabyte line of them is one tagged run laid out as text.
    [TestMethod]
    [DataRow("bare", "<sensitive>")]
    [DataRow("assigned", "x = <sensitive> ")]
    public void AQuarterMegabyteLineOfSensitivePlaceholdersFinishesWithinTheBudgetOfTheScaledClock(string label, string piece)
    {
        var scan = ScanOnTheScaledClock(CanarySet.None, LineOf(piece), label);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void AQuarterMegabyteLineOfContraBeforeValuesFinishesWithinTheBudgetOfTheScaledClock()
    {
        var scan = ScanOnTheScaledClock(CanarySet.None, ContraBeforeValues());

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // Building the copies counts against the budget too: a quarter megabyte of code fences must not stall them.
    [TestMethod]
    public void AQuarterMegabyteOfCodeFencesFinishesWithinTheBudgetOfTheScaledClock()
    {
        var fences = CodeFences();
        var started = TimeProvider.System.GetTimestamp();

        var scan = ScanOnTheScaledClock(CanarySet.FromValues([Canary("fences")]), fences);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
        Assert.IsLessThan(SecretScanner.TimeBudget * 2, TimeProvider.System.GetElapsedTime(started));
    }

    // A fresh scanner's first scan after the host's start-up warm-up is not refused: one attempt and the scanner's own retry,
    // nothing repeated by the test.
    [TestMethod]
    public void AFreshScannersFirstScanOfAQuarterMegabyteFinishesWithinTheBudgetOfTheScaledClock()
    {
        var canaries = CanarySet.FromValues([Canary("cold")]);
        var warmUpStarted = TimeProvider.System.GetTimestamp();
        var warmUp = SecretScannerWarmUp.Run(new SecretScanner(canaries, new ScaledTimeProvider(s_clockFactor)));
        var warmUpWall = TimeProvider.System.GetElapsedTime(warmUpStarted);

        var scan = ScanOnTheScaledClock(canaries, MixedLines(), string.Create(CultureInfo.InvariantCulture,
            $"after a warm-up of {warmUpWall.TotalMilliseconds:F1} ms over {warmUp.Scans} scans, {warmUp.Outcome}"));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // One tag in a quarter megabyte of mixed lines must not make every line pay for an HTML copy.
    [TestMethod]
    public void AQuarterMegabyteOfMixedLinesWithOneTagFinishesWithinTheBudgetOfTheScaledClock()
    {
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("mixed")]), new ScaledTimeProvider(s_clockFactor));
        var text = MixedLines();

        var (scan, _) = Fastest(() => scanner.Scan(text));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // A clock that never moves lets every scan run to its end, so the wall clock reads its whole cost, past the budget too.
    // Processor time is the whole process's, in steps of 15.6 ms on Windows. First, as in production after a start, the host's
    // warm-up and then one scan in a fresh scanner on the real clock, which must not be refused.
    [TestMethod]
    [DynamicData(nameof(TimedTexts), DynamicDataDisplayName = nameof(LabelOf))]
    public void EachQuarterMegabyteTextScansWithinTheBudgetByTheWallClock(string label, string text, bool withCanary)
    {
        var canaries = withCanary ? CanarySet.FromValues([Canary("timed")]) : CanarySet.None;
        SecretScannerWarmUp.Run(new SecretScanner(canaries, TimeProvider.System));
        var firstStarted = TimeProvider.System.GetTimestamp();
        var first = new SecretScanner(canaries, TimeProvider.System).Scan(text);
        var firstWall = TimeProvider.System.GetElapsedTime(firstStarted);
        var scanner = new SecretScanner(canaries, new FakeTimeProvider());

        var timings = Enumerable.Range(0, 6).Select(_ => Timed(() => scanner.Scan(text))).ToList();

        var fastest = timings.Skip(1).Min(timing => timing.Wall);
        var firstOutcome = first.Incomplete?.ToString() ?? (firstWall > SecretScanner.TimeBudget ? "retried" : "complete");
        TestContext.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Scan time: {label} | first after warm-up ms {firstWall.TotalMilliseconds:F1} {firstOutcome} | wall ms {Milliseconds(timings.Select(timing => timing.Wall))} | processor ms {Milliseconds(timings.Select(timing => timing.Processor))}"));
        Assert.IsNull(first.Incomplete, $"{label}: the first scan after the warm-up was refused after {firstWall.TotalMilliseconds} ms");
        Assert.IsLessThan(SecretScanner.TimeBudget, fastest, $"{label}: fastest warm scan {fastest.TotalMilliseconds} ms");
    }

    [TestMethod]
    [DynamicData(nameof(Repetitions))]
    public void SixtyFourKilobytesOfOneRepeatedShapeScanWithinTheirBound(string label, string piece, int milliseconds)
    {
        var text = Repeated(piece);
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("cost")]), TimeProvider.System);

        var (scan, elapsed) = Fastest(() => scanner.Scan(text));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), label);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(milliseconds), elapsed, $"{label} took {elapsed.TotalMilliseconds} ms");
    }

    [TestMethod]
    public void SixteenCanaryLengthsOverSixtyFourKilobytesOfJsonFinishWellUnderTheBudget()
    {
        var scanner = new SecretScanner(SixteenCanaryLengths(), TimeProvider.System);
        var json = ResourceJson();

        var (scan, elapsed) = Fastest(() => scanner.Scan(json));

        Assert.IsEmpty(scan.Hits);
        Assert.IsLessThan(SecretScanner.TimeBudget / 2, elapsed, $"took {elapsed.TotalMilliseconds} ms");
    }

    internal static string Repeated(string piece) => string.Concat(Enumerable.Repeat(piece, (64 * 1024 / piece.Length) + 1));

    internal static CanarySet SixteenCanaryLengths() =>
        CanarySet.FromValues([.. Enumerable.Range(0, CanarySet.MaximumDistinctLengths)
            .Select(index => Chars(Alphanumeric, CanarySet.MinimumLength + index, "speed" + index))]);

    internal static string ResourceJson()
    {
        var row = "{\"id\":\"/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-billing/providers/Microsoft.Compute/virtualMachines/vm-01\",\"tags\":{\"owner\":\"team-billing\"}},";
        return "[" + string.Concat(Enumerable.Repeat(row, (64 * 1024 / row.Length) + 1)) + "]";
    }

    private static string WebLog()
    {
        var line = "2026-12-06 10:15:23 10.0.0.4 GET /search q=storage%20account&amp;page=2 443 - \"Mozilla/5.0\" C:\\inetpub\\logs\\LogFiles\\W3SVC1\\u_ex261206.log 200 0 0 182\n";
        return string.Concat(Enumerable.Repeat(line, 250 * 1024 / line.Length));
    }

    private static string TerraformState()
    {
        const string piece = "{\"attributes\": {\"name\": \"db\", \"value\": \"x\"}, \"sensitive_attributes\": [[{\"type\": \"get_attr\", \"value\": \"value\"}]]},\n";
        return string.Concat(Enumerable.Repeat(piece, 250 * 1024 / piece.Length));
    }

    private static string FlagSoup()
    {
        const string piece = " -password-token-secret-";
        return string.Concat(Enumerable.Repeat(piece, 250 * 1024 / piece.Length));
    }

    private static string LineOf(string piece) => string.Concat(Enumerable.Repeat(piece, 250 * 1024 / piece.Length));

    private static string ContraLine()
    {
        const string sentence = "El script corre contra el servidor de pruebas. ";
        return string.Concat(Enumerable.Repeat(sentence, 250 * 1024 / sentence.Length));
    }

    private static string ContraBeforeValues()
    {
        var sentence = "Pros: rapido. Contra: " + Chars(Alphanumeric, 10, "contra") + "#7 ";
        return string.Concat(Enumerable.Repeat(sentence, 250 * 1024 / sentence.Length));
    }

    // Each name is padded by its characters as written, so every row is laid out by the copy's columns and the scanned text's.
    private static string NameValueRows()
    {
        var builder = new System.Text.StringBuilder();
        for (var row = 0; builder.Length < 250 * 1024; row++)
        {
            if (row % 500 == 0)
            {
                builder.Append("Name                           Value\n----                           -----\n");
            }

            builder.Append(System.Globalization.CultureInfo.InvariantCulture, $"VAR\u200B_{row,-25} C:\\Windows\\x{row}\n");
        }

        return builder.ToString();
    }

    // Past a PATH row and a line of dots, even rows fill the name column by their readable characters and odd ones by their written
    // ones; each table's first two name a password. Rows inside a 1,000-line table window are judged as names, odd ones by
    // scanned columns too; the few past it are read as prose.
    internal static string NamesFillingTheirColumn(int rows)
    {
        var builder = new System.Text.StringBuilder();
        for (var row = 0; row < rows; row++)
        {
            if (row % 500 == 0)
            {
                builder.Append("Name                           Value\n----                           -----\nPATH                           /usr/bin\n...\n");
            }

            var stem = row % 500 < 2 ? "Azure SQL\u200B Admin Pass For Prod" : "Azure SQL\u200B Admin Port For Prod";
            var name = row % 2 == 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{stem}{row % 10}") : stem;
            builder.Append(System.Globalization.CultureInfo.InvariantCulture, $"{name} C:\\Windows\\x{row}\n");
        }

        return builder.ToString();
    }

    private static string CodeFences() => string.Concat(Enumerable.Repeat("```", 250 * 1024 / 3));

    private static string MixedLines()
    {
        string[] lines =
        [
            "2026-12-06 10:15:23 10.0.0.4 GET /search q=storage%20account&amp;page=2 443 - 200 0 0 182",
            "The password is rotated every 90 days; ask the owner of kv-billing.",
            "  - script: dotnet test --configuration Release -p:TreatWarningsAsErrors=true",
            "{\"name\": \"db-password\", \"enabled\": true, \"expires\": \"2027-01-01T00:00:00Z\"}",
            "| db-password | data team | 90 days |",
            "La contrase\u00F1a est\u00E1 en el vault del equipo, pedila al due\u00F1o.",
            "  + administrator_login_password = (sensitive value)",
            "curl -H \"Authorization: Bearer $TOKEN\" https://management.azure.com/",
        ];
        var builder = new System.Text.StringBuilder("Replace <placeholder> with the value.\n");
        while (builder.Length < 250 * 1024)
        {
            builder.AppendJoin('\n', lines).Append('\n');
        }

        return builder.ToString();
    }

    private SecretScan ScanOnTheScaledClock(CanarySet canaries, string text, string? label = null)
    {
        var scanner = new SecretScanner(canaries, new ScaledTimeProvider(s_clockFactor));
        var started = TimeProvider.System.GetTimestamp();
        var scan = scanner.Scan(text);
        var wall = TimeProvider.System.GetElapsedTime(started);
        // Past one budget on its own clock a complete scan ran out of time once and was retried: not refused, but not within
        // one attempt either.
        var outcome = scan.Incomplete?.ToString() ?? (wall * s_clockFactor > SecretScanner.TimeBudget ? "retried" : "complete");
        var name = label is null ? TestContext.TestName : $"{TestContext.TestName} ({label})";
        TestContext.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Scan time: {name} | clock factor {s_clockFactor} | wall ms {wall.TotalMilliseconds:F1} | {outcome}"));
        return scan;
    }

    private static (TimeSpan Wall, TimeSpan Processor) Timed(Func<SecretScan> scan)
    {
        var processor = Environment.CpuUsage.TotalTime;
        var started = TimeProvider.System.GetTimestamp();
        var result = scan();
        var wall = TimeProvider.System.GetElapsedTime(started);
        Assert.IsNull(result.Incomplete, "a scan whose clock never moves stopped short");
        return (wall, Environment.CpuUsage.TotalTime - processor);
    }

    private static string Milliseconds(IEnumerable<TimeSpan> times) =>
        string.Join(" ", times.Select(time => time.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)));

    // The fastest of five runs: test processes running beside this one slow single runs, never all of them.
    private static (SecretScan Scan, TimeSpan Elapsed) Fastest(Func<SecretScan> scan)
    {
        scan();
        var fastest = (Scan: SecretScan.Clean, Elapsed: TimeSpan.MaxValue);
        for (var run = 0; run < 5; run++)
        {
            var started = TimeProvider.System.GetTimestamp();
            var result = scan();
            var elapsed = TimeProvider.System.GetElapsedTime(started);
            if (elapsed < fastest.Elapsed)
            {
                fastest = (result, elapsed);
            }
        }

        return fastest;
    }

    private sealed class ScaledTimeProvider(long factor) : TimeProvider
    {
        public override long TimestampFrequency => System.TimestampFrequency;

        public override long GetTimestamp() => System.GetTimestamp() * factor;
    }
}
