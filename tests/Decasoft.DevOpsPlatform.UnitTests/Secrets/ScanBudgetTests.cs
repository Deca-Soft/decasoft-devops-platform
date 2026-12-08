using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// The time budget read from clocks a busy machine does not move: scripted ones, and this process's processor time, which
// other tests in this process running beside these would move. A cost is bounded as a ratio to a scan of as much prose, as
// a hosted agent's core is slower than a developer's and the process's other threads count too.
[TestClass]
[DoNotParallelize]
public sealed class ScanBudgetTests
{
    // Measured at most about 1.3 (a quarter megabyte; names filling their column up to 2.4 in a fresh process built for Release),
    // 7.5 (a repeated shape; 15 built for Release) and 0.4 (the canaries). A slowdown that prose pays too leaves these ratios
    // where they were: ProseRatio bounds prose itself.
    private const int QuarterMegabyteRatio = 6;
    private const int RepeatedShapeRatio = 20;
    private const int CanaryRatio = 2;

    // Measured 13 to 21, warmed up, alone in a fresh Release process. A pass over the text before each line, which leaves the
    // ratios above where they were, measured 200 to 240 built for Release and about 1,000 in Debug.
    private const int ProseRatio = 60;
    private const int ProseWarmUpScans = 5;
    private const string Prose = "The password for the build agent is rotated every 90 days by the platform team.\n";

    private static readonly TimeSpan SampleLength = TimeSpan.FromMilliseconds(50);
    private static readonly SecretScanner ProseScanner = new(CanarySet.None, new FakeTimeProvider());

    // Compiled rather than generated: a dynamic method is optimized at once, while generated code would still be tiering up
    // during the samples.
    private static readonly Regex Words = new(@"\w+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public TestContext TestContext { get; set; } = null!;

    // The third budget is margin for the stretch between two clock readings, which a busy processor core lengthens. The nested
    // escapes make the one line decode into about ten readings, each read whole, so the text costs several budgets.
    [TestMethod]
    public void AScanStopsWithinTwoBudgetsOfItsOwnWork()
    {
        var text = @"%2541 &amp;amp; \\\\x41 " + string.Concat(Enumerable.Repeat("pwd curl ", 250 * 1024 / 9));
        var scanner = new SecretScanner(CanarySet.None, new ProcessorTimeProvider());
        var started = Environment.CpuUsage.TotalTime;

        var scan = scanner.Scan(text);

        var spent = Environment.CpuUsage.TotalTime - started;
        Assert.Contains(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), "the scan finished, so its stop was not tested");
        Assert.IsLessThan(SecretScanner.TimeBudget * 3, spent, $"took {spent.TotalMilliseconds} ms");
    }

    // A pause while the copies are built counts against the budget, and a scan past it fails closed.
    [TestMethod]
    public void AScanWhoseCopiesOutlastTheBudgetFailsClosed()
    {
        var text = string.Concat(Enumerable.Repeat("password: x\n", 2_000));

        var scan = new SecretScanner(CanarySet.None, new SteppingTimeProvider(SecretScanner.TimeBudget * 2)).Scan(text);

        Assert.Contains(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
        Assert.AreEqual(ScanLimit.OutOfTime, scan.Incomplete);
    }

    [TestMethod]
    public void APauseOnlyInTheFirstAttemptDoesNotFailTheScan()
    {
        var token = "ghp_" + Chars(Alphanumeric, 36, "pause");

        var scan = new SecretScanner(CanarySet.None, new PausingTimeProvider(SecretScanner.TimeBudget * 2, pausedReadings: 3)).Scan("use " + token);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
        Assert.Contains(new SecretHit(SecretKind.GitHubToken, 4, token.Length), scan.Hits);
    }

    public static IEnumerable<object[]> RepeatedShapes => ScanCostTests.Repetitions.Select(row => new[] { row[0], row[1] });

    [TestMethod]
    [DynamicData(nameof(ScanCostTests.QuarterMegabyteTexts), typeof(ScanCostTests))]
    public void AQuarterMegabyteCostsAtMostSixTimesAsMuchAsProse(string label, string text, bool withCanary)
    {
        var scanner = new SecretScanner(withCanary ? CanarySet.FromValues([Canary("quarter")]) : CanarySet.None, new FakeTimeProvider());
        var prose = ProseOf(text.Length);

        var (scan, cost) = CostPerScan(() => scanner.Scan(text));
        var (_, proseCost) = CostPerScan(() => ProseScanner.Scan(prose));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), label);
        Assert.IsLessThanOrEqualTo(proseCost * QuarterMegabyteRatio, cost, $"{label}: {cost.TotalMilliseconds} ms, prose {proseCost.TotalMilliseconds} ms");
    }

    // The quarter megabyte of names filling their column times the name paths only if its rows reach them: its first two rows,
    // which name a password.
    [TestMethod]
    public void ThePasswordNamedRowsOfTheNamesFillingTheirColumnTextAreCaught()
    {
        var text = ScanCostTests.NamesFillingTheirColumn(2);

        var scan = new SecretScanner(CanarySet.None, new FakeTimeProvider()).Scan(text);

        Assert.IsTrue(Covers(scan, text, @"C:\Windows\x0"), $"the row filling its column by its readable characters: {string.Join(", ", scan.Hits)}");
        Assert.IsTrue(Covers(scan, text, @"C:\Windows\x1"), $"the row filling its column by its written characters: {string.Join(", ", scan.Hits)}");
    }

    [TestMethod]
    [DynamicData(nameof(RepeatedShapes))]
    public void SixtyFourKilobytesOfOneRepeatedShapeCostAtMostTwentyTimesAsMuchAsProse(string label, string piece)
    {
        var text = ScanCostTests.Repeated(piece);
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("cost")]), new FakeTimeProvider());
        var prose = ProseOf(text.Length);

        var (scan, cost) = CostPerScan(() => scanner.Scan(text));
        var (_, proseCost) = CostPerScan(() => ProseScanner.Scan(prose));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), label);
        Assert.IsLessThanOrEqualTo(proseCost * RepeatedShapeRatio, cost, $"{label}: {cost.TotalMilliseconds} ms, prose {proseCost.TotalMilliseconds} ms");
    }

    [TestMethod]
    public void SixteenCanaryLengthsOverSixtyFourKilobytesOfJsonCostAtMostTwiceAsMuchAsProseWithNone()
    {
        var scanner = new SecretScanner(ScanCostTests.SixteenCanaryLengths(), new FakeTimeProvider());
        var json = ScanCostTests.ResourceJson();
        var prose = ProseOf(json.Length);

        var (scan, cost) = CostPerScan(() => scanner.Scan(json));
        var (_, proseCost) = CostPerScan(() => ProseScanner.Scan(prose));

        Assert.IsEmpty(scan.Hits);
        Assert.IsLessThanOrEqualTo(proseCost * CanaryRatio, cost, $"{cost.TotalMilliseconds} ms, prose {proseCost.TotalMilliseconds} ms");
    }

    // A fixed workload over the same text is the yardstick, as a slower machine slows it as much as the scan.
    [TestMethod]
    public void AQuarterMegabyteOfProseCostsAtMostSixtyTimesAsMuchAsCountingItsWords()
    {
        var prose = ProseOf(250 * 1024);

        // A fresh process recompiles the scanner on background threads as it runs, and their time counts as this process's.
        for (var warmUp = 0; warmUp < ProseWarmUpScans; warmUp++)
        {
            ProseScanner.Scan(prose);
        }

        // A background collection of earlier scans' garbage counts as this process's time: it would inflate the count.
        GC.Collect();
        var wordsCost = CostPerRun(() => Words.Count(prose));
        GC.Collect();
        var (scan, cost) = CostPerScan(() => ProseScanner.Scan(prose));

        TestContext.WriteLine($"prose scan {cost.TotalMilliseconds} ms, word count {wordsCost.TotalMilliseconds} ms, ratio {cost / wordsCost:F1}");
        Assert.IsEmpty(scan.Hits, "a scan that ran out of time or past 256 KB did not run the detectors");
        Assert.IsLessThanOrEqualTo(wordsCost * ProseRatio, cost, $"{cost.TotalMilliseconds} ms, words {wordsCost.TotalMilliseconds} ms");
    }

    private static bool Covers(SecretScan scan, string text, string value)
    {
        var at = text.IndexOf(value, StringComparison.Ordinal);
        return scan.Hits.Any(hit => hit.Start <= at && hit.Start + hit.Length >= at + value.Length);
    }

    internal static string ProseOf(int length) => string.Concat(Enumerable.Repeat(Prose, (length / Prose.Length) + 1));

    private static (SecretScan Scan, TimeSpan Cost) CostPerScan(Func<SecretScan> scan)
    {
        var result = SecretScan.Clean;
        var cost = CostPerRun(() => result = scan());
        return (result, cost);
    }

    // Windows reads a process's processor time in steps of 15.6 ms: each sample repeats the run until it has cost 50 ms, and
    // the cheapest of three leaves out the first run's compiling and other threads' bursts.
    private static TimeSpan CostPerRun(Action run)
    {
        var cheapest = TimeSpan.MaxValue;
        for (var sample = 0; sample < 3; sample++)
        {
            var started = Environment.CpuUsage.TotalTime;
            var runs = 0;
            TimeSpan spent;
            do
            {
                run();
                runs++;
                spent = Environment.CpuUsage.TotalTime - started;
            }
            while (spent < SampleLength);

            if (spent / runs < cheapest)
            {
                cheapest = spent / runs;
            }
        }

        return cheapest;
    }

    private sealed class ProcessorTimeProvider : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Environment.CpuUsage.TotalTime.Ticks;
    }

    /// <summary>The first readings each jump the clock, as a pause would; after them the clock stands still.</summary>
    private sealed class PausingTimeProvider(TimeSpan jump, int pausedReadings) : TimeProvider
    {
        private long _ticks;
        private int _readings;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() =>
            Interlocked.Increment(ref _readings) <= pausedReadings ? Interlocked.Add(ref _ticks, jump.Ticks) : Interlocked.Read(ref _ticks);
    }
}
