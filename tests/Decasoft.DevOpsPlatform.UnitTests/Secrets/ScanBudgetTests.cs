using Decasoft.DevOpsPlatform.Application.Secrets;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// The time budget read from clocks a busy machine does not move: scripted ones, and this process's processor time, which
// other tests in this process running beside these would move.
[TestClass]
[DoNotParallelize]
public sealed class ScanBudgetTests
{
    // Other processes do not move this process's processor time, but a hosted agent's core is slower than a developer's.
    private const int ProcessorMargin = 2;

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

    [TestMethod]
    [DynamicData(nameof(ScanCostTests.QuarterMegabyteTexts), typeof(ScanCostTests))]
    public void AQuarterMegabyteFinishesWithinTheBudgetOnTheProcessorClock(string label, string text, bool withCanary)
    {
        var scanner = new SecretScanner(withCanary ? CanarySet.FromValues([Canary("quarter")]) : CanarySet.None, new ProcessorTimeProvider());

        var scan = scanner.Scan(text);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), label);
    }

    [TestMethod]
    [DynamicData(nameof(ScanCostTests.Repetitions), typeof(ScanCostTests))]
    public void SixtyFourKilobytesOfOneRepeatedShapeStayWithinTheirProcessorTime(string label, string piece, int milliseconds)
    {
        var text = ScanCostTests.Repeated(piece);
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("cost")]), new ProcessorTimeProvider());

        var (scan, spent) = Cheapest(() => scanner.Scan(text));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), label);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(milliseconds * ProcessorMargin), spent, $"{label} took {spent.TotalMilliseconds} ms");
    }

    [TestMethod]
    public void SixteenCanaryLengthsOverSixtyFourKilobytesOfJsonStayWellUnderTheBudget()
    {
        var scanner = new SecretScanner(ScanCostTests.SixteenCanaryLengths(), new ProcessorTimeProvider());
        var json = ScanCostTests.ResourceJson();

        var (scan, spent) = Cheapest(() => scanner.Scan(json));

        Assert.IsEmpty(scan.Hits);
        Assert.IsLessThan(SecretScanner.TimeBudget / 2, spent, $"took {spent.TotalMilliseconds} ms");
    }

    private static (SecretScan Scan, TimeSpan Spent) Cheapest(Func<SecretScan> scan)
    {
        scan();
        var cheapest = (Scan: SecretScan.Clean, Spent: TimeSpan.MaxValue);
        for (var run = 0; run < 5; run++)
        {
            var started = Environment.CpuUsage.TotalTime;
            var result = scan();
            var spent = Environment.CpuUsage.TotalTime - started;
            if (spent < cheapest.Spent)
            {
                cheapest = (result, spent);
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
