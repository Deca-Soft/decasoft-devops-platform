using Decasoft.DevOpsPlatform.Application.Secrets;
using static Decasoft.DevOpsPlatform.UnitTests.Secrets.FakeSecrets;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

// Timed: other tests in this process running beside these would measure the machine, not the scan.
[TestClass]
[DoNotParallelize]
public sealed class ScanCostTests
{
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
        ["bearer words", "Bearer Bearer ", 125],
        ["tool names on one line", "curl plink lftp winrs rar ssh-keygen gh secret set nuget push kubectl pulumi vault kv get variable ", 125],
        ["misspelled keywords", "pasword: p@ssw0rd p a s s w o r d contra ", 125],
        ["one-token lines under a label", "the new password\nTq7abc9x9\n", 125],
        ["tokens before a keyword", "Tq7abc9x9 a b c d e f g password ", 125],
    ];

    // A quarter megabyte of an IIS log, read with a clock that runs twice as fast as the real one.
    [TestMethod]
    public void AQuarterMegabyteWebLogFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        var line = "2026-12-06 10:15:23 10.0.0.4 GET /search q=storage%20account&amp;page=2 443 - \"Mozilla/5.0\" C:\\inetpub\\logs\\LogFiles\\W3SVC1\\u_ex261206.log 200 0 0 182\n";
        var log = string.Concat(Enumerable.Repeat(line, 250 * 1024 / line.Length));

        var scan = new SecretScanner(CanarySet.FromValues([Canary("weblog")]), new ScaledTimeProvider(2)).Scan(log);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void AQuarterMegabyteOfTerraformStateFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        const string piece = "{\"attributes\": {\"name\": \"db\", \"value\": \"x\"}, \"sensitive_attributes\": [[{\"type\": \"get_attr\", \"value\": \"value\"}]]},\n";
        var state = string.Concat(Enumerable.Repeat(piece, 250 * 1024 / piece.Length));

        var scan = new SecretScanner(CanarySet.None, new ScaledTimeProvider(2)).Scan(state);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void AQuarterMegabyteOfFlagSoupFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        const string piece = " -password-token-secret-";
        var soup = string.Concat(Enumerable.Repeat(piece, 250 * 1024 / piece.Length));

        var scan = new SecretScanner(CanarySet.None, new ScaledTimeProvider(2)).Scan(soup);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // "contra" is judged by the lines around it: one quarter-megabyte line full of it must not cost the square of its length.
    [TestMethod]
    public void AQuarterMegabyteLineOfContraFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        const string sentence = "El script corre contra el servidor de pruebas. ";
        var line = string.Concat(Enumerable.Repeat(sentence, 250 * 1024 / sentence.Length));

        var scan = new SecretScanner(CanarySet.None, new ScaledTimeProvider(2)).Scan(line);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    public void AQuarterMegabyteLineOfContraBeforeValuesFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        var sentence = "Pros: rapido. Contra: " + Chars(Alphanumeric, 10, "contra") + "#7 ";
        var line = string.Concat(Enumerable.Repeat(sentence, 250 * 1024 / sentence.Length));

        var scan = new SecretScanner(CanarySet.None, new ScaledTimeProvider(2)).Scan(line);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // Building the copies counts against the budget too: a quarter megabyte of code fences must not stall them.
    [TestMethod]
    public void AQuarterMegabyteOfCodeFencesFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        var fences = string.Concat(Enumerable.Repeat("```", 250 * 1024 / 3));
        var started = TimeProvider.System.GetTimestamp();

        var scan = new SecretScanner(CanarySet.FromValues([Canary("fences")]), new ScaledTimeProvider(2)).Scan(fences);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
        Assert.IsLessThan(SecretScanner.TimeBudget * 2, TimeProvider.System.GetElapsedTime(started));
    }

    // A fresh scanner's first scan: one attempt and the scanner's own retry, nothing repeated by the test.
    [TestMethod]
    public void AFreshScannersFirstScanOfAQuarterMegabyteFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        var scan = new SecretScanner(CanarySet.FromValues([Canary("cold")]), new ScaledTimeProvider(2)).Scan(MixedLines());

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // A pause while the copies are built counts against the budget, and a scan past it fails closed.
    [TestMethod]
    public void AScanWhoseCopiesOutlastTheBudgetFailsClosed()
    {
        var text = string.Concat(Enumerable.Repeat("password: x\n", 2_000));

        var scan = new SecretScanner(CanarySet.None, new SteppingTimeProvider(SecretScanner.TimeBudget * 2)).Scan(text);

        Assert.Contains(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    // One tag in a quarter megabyte of mixed lines must not make every line pay for an HTML copy.
    [TestMethod]
    public void AQuarterMegabyteOfMixedLinesWithOneTagFinishesWithinTheBudgetOfAClockRunningTwiceAsFast()
    {
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("mixed")]), new ScaledTimeProvider(2));
        var text = MixedLines();

        var (scan, _) = Fastest(() => scanner.Scan(text));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
    }

    [TestMethod]
    [DynamicData(nameof(Repetitions))]
    public void SixtyFourKilobytesOfOneRepeatedShapeScanWithinTheirBound(string label, string piece, int milliseconds)
    {
        var text = string.Concat(Enumerable.Repeat(piece, (64 * 1024 / piece.Length) + 1));
        var scanner = new SecretScanner(CanarySet.FromValues([Canary("cost")]), TimeProvider.System);

        var (scan, elapsed) = Fastest(() => scanner.Scan(text));

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList(), label);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(milliseconds), elapsed, $"{label} took {elapsed.TotalMilliseconds} ms");
    }

    [TestMethod]
    public void SixteenCanaryLengthsOverSixtyFourKilobytesOfJsonFinishWellUnderTheBudget()
    {
        var canaries = Enumerable.Range(0, CanarySet.MaximumDistinctLengths)
            .Select(index => Chars(Alphanumeric, CanarySet.MinimumLength + index, "speed" + index))
            .ToList();
        var row = "{\"id\":\"/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-billing/providers/Microsoft.Compute/virtualMachines/vm-01\",\"tags\":{\"owner\":\"team-billing\"}},";
        var json = "[" + string.Concat(Enumerable.Repeat(row, (64 * 1024 / row.Length) + 1)) + "]";
        var scanner = new SecretScanner(CanarySet.FromValues(canaries), TimeProvider.System);

        var (scan, elapsed) = Fastest(() => scanner.Scan(json));

        Assert.IsEmpty(scan.Hits);
        Assert.IsLessThan(SecretScanner.TimeBudget / 2, elapsed, $"took {elapsed.TotalMilliseconds} ms");
    }

    [TestMethod]
    public void APauseOnlyInTheFirstAttemptDoesNotFailTheScan()
    {
        var token = "ghp_" + Chars(Alphanumeric, 36, "pause");

        var scan = new SecretScanner(CanarySet.None, new PausingTimeProvider(SecretScanner.TimeBudget * 2, pausedReadings: 3)).Scan("use " + token);

        Assert.DoesNotContain(SecretKind.ScanIncomplete, scan.Hits.Select(hit => hit.Kind).ToList());
        Assert.Contains(new SecretHit(SecretKind.GitHubToken, 4, token.Length), scan.Hits);
    }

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
