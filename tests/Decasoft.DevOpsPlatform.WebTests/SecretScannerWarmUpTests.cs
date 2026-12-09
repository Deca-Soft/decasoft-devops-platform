using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// Program.cs as it starts: the warm-up runs before the host serves, and nothing it does stops the host.
[TestClass]
public sealed class SecretScannerWarmUpTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void StartingTheHostScansTheWarmUpTextOnceBeforeServingARequest()
    {
        var scanner = new StandInScanner(_ => SecretScan.Clean);
        using var factory = new WebHostFactory(configureServices: services => UseScanner(services, scanner));

        using var client = factory.CreateHttpsClient();

        var scanned = Assert.ContainsSingle(scanner.Texts);
        Assert.AreEqual(SecretScannerWarmUp.Text, scanned);
    }

    // The real scanner on a clock that never moves, so a slow machine cannot change the outcome.
    [TestMethod]
    public async Task TheRealScannersWarmUpLogsItsTimeAndOutcomeButNoScannedText()
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(timeProvider: new FakeTimeProvider(), configureServices: services => services.AddSingleton<ILoggerProvider>(log));

        using var client = factory.CreateHttpsClient();

        var line = Assert.ContainsSingle(log.Lines.Where(line => line.EventName == "SecretScannerWarmedUp").ToList());
        Assert.AreEqual(LogLevel.Information, line.Level);
        Assert.Contains($"Outcome={SecretScannerWarmUp.Complete}", line.Values);
        Assert.Contains("Scans=1", line.Values);
        Assert.ContainsSingle(line.Values.Where(value => value.StartsWith("ElapsedMilliseconds=", StringComparison.Ordinal)).ToList());
        AssertHoldsNoScannedText(line);
    }

    [TestMethod]
    public async Task AWarmUpThatThrowsLeavesTheHostServingAndLogsOnlyTheErrorType()
    {
        var log = new LogRecorder();
        var scanner = new StandInScanner(_ => throw new InvalidOperationException("Stand-in failure holding " + SecretScannerWarmUp.Text[..40]));
        await using var factory = new WebHostFactory(configureServices: services =>
        {
            UseScanner(services, scanner);
            services.AddSingleton<ILoggerProvider>(log);
        });
        using var client = factory.CreateHttpsClient();

        using var page = await client.GetAsync(new Uri("/signed-out", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        var line = Assert.ContainsSingle(log.Lines.Where(line => line.EventName == "SecretScannerWarmUpFailed").ToList());
        Assert.AreEqual(LogLevel.Warning, line.Level);
        Assert.Contains("ErrorType=InvalidOperationException", line.Values);
        Assert.IsNull(line.Exception);
        AssertHoldsNoScannedText(line);
    }

    [TestMethod]
    public async Task AWarmUpOutOfTimeLeavesTheHostServingAndLogsItsOutcome()
    {
        var log = new LogRecorder();
        var scanner = new StandInScanner(text => new SecretScan([new SecretHit(SecretKind.ScanIncomplete, 0, text.Length)]) { Incomplete = ScanLimit.OutOfTime });
        await using var factory = new WebHostFactory(configureServices: services =>
        {
            UseScanner(services, scanner);
            services.AddSingleton<ILoggerProvider>(log);
        });
        using var client = factory.CreateHttpsClient();

        using var page = await client.GetAsync(new Uri("/signed-out", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
        Assert.HasCount(SecretScannerWarmUp.MostScans, scanner.Texts);
        var line = Assert.ContainsSingle(log.Lines.Where(line => line.EventName == "SecretScannerWarmedUp").ToList());
        Assert.AreEqual(LogLevel.Warning, line.Level);
        Assert.Contains($"Outcome={SecretScannerWarmUp.OutOfTime}", line.Values);
        Assert.Contains($"Scans={SecretScannerWarmUp.MostScans}", line.Values);
    }

    private static void UseScanner(IServiceCollection services, StandInScanner scanner)
    {
        services.RemoveAll<ISecretScanner>();
        services.AddSingleton<ISecretScanner>(scanner);
    }

    private static void AssertHoldsNoScannedText(LogLine line)
    {
        foreach (var scannedLine in SecretScannerWarmUp.Text.Split('\n').Where(scannedLine => scannedLine.Length > 8).Distinct())
        {
            Assert.DoesNotContain(scannedLine, line.Everything);
        }
    }

    private sealed class StandInScanner(Func<string, SecretScan> answer) : ISecretScanner
    {
        private readonly ConcurrentQueue<string> _texts = new();

        public IReadOnlyList<string> Texts => [.. _texts];

        public SecretScan Scan(string text)
        {
            _texts.Enqueue(text);
            return answer(text);
        }

        public JsonSecretScan ScanJson(JsonElement json) => throw new NotSupportedException("The warm-up scans text only.");
    }
}
