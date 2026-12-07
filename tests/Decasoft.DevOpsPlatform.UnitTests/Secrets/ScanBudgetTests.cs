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
    // Measured at most about 1.3 (a quarter megabyte), 5 (a repeated shape) and 0.4 (the canaries); a pass that turns
    // quadratic costs far more.
    private const int QuarterMegabyteRatio = 6;
    private const int RepeatedShapeRatio = 20;
    private const int CanaryRatio = 2;
    private const string Prose = "The password for the build agent is rotated every 90 days by the platform team.\n";

    private static readonly TimeSpan SampleLength = TimeSpan.FromMilliseconds(50);
    private static readonly SecretScanner ProseScanner = new(CanarySet.None, new FakeTimeProvider());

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

    private static string ProseOf(int length) => string.Concat(Enumerable.Repeat(Prose, (length / Prose.Length) + 1));

    // Windows reads a process's processor time in steps of 15.6 ms: each sample repeats the scan until it has cost 50 ms, and
    // the cheapest of three leaves out the first scan's compiling and other threads' bursts.
    private static (SecretScan Scan, TimeSpan Cost) CostPerScan(Func<SecretScan> scan)
    {
        var cheapest = (Scan: SecretScan.Clean, Cost: TimeSpan.MaxValue);
        for (var sample = 0; sample < 3; sample++)
        {
            var started = Environment.CpuUsage.TotalTime;
            var scans = 0;
            SecretScan result;
            TimeSpan spent;
            do
            {
                result = scan();
                scans++;
                spent = Environment.CpuUsage.TotalTime - started;
            }
            while (spent < SampleLength);

            if (spent / scans < cheapest.Cost)
            {
                cheapest = (result, spent / scans);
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
