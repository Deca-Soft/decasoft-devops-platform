using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class SecretScannerWarmUpTests
{
    [TestMethod]
    public void TheWarmUpTextScansToItsEndWithinTheLimitsOfTheRealScanner()
    {
        var scan = new SecretScanner(CanarySet.None, new FakeTimeProvider()).Scan(SecretScannerWarmUp.Text);

        Assert.IsNull(scan.Incomplete);
        Assert.IsLessThan(SecretScanner.MaxTextLength / 16, SecretScannerWarmUp.Text.Length);
    }

    [TestMethod]
    public void AWarmUpThatCompletesScansOnce()
    {
        var scanner = new CountingScanner(outOfTimeScans: 0, ScanLimit.OutOfTime);

        var result = SecretScannerWarmUp.Run(scanner);

        Assert.AreEqual(new SecretScannerWarmUpResult(1, null), result);
        Assert.AreEqual(SecretScannerWarmUp.Complete, result.Outcome);
        Assert.AreEqual(1, scanner.Scans);
    }

    // A cold scan on slow hosting can run out of time before every detector ran and was compiled; the next scan goes on from there.
    [TestMethod]
    public void AWarmUpOutOfTimeScansAgainUntilAScanCompletes()
    {
        var scanner = new CountingScanner(outOfTimeScans: 2, ScanLimit.OutOfTime);

        var result = SecretScannerWarmUp.Run(scanner);

        Assert.AreEqual(new SecretScannerWarmUpResult(3, null), result);
        Assert.AreEqual(3, scanner.Scans);
    }

    [TestMethod]
    public void AWarmUpOutOfTimeStopsAfterTheMostScans()
    {
        var scanner = new CountingScanner(outOfTimeScans: int.MaxValue, ScanLimit.OutOfTime);

        var result = SecretScannerWarmUp.Run(scanner);

        Assert.AreEqual(new SecretScannerWarmUpResult(SecretScannerWarmUp.MostScans, ScanLimit.OutOfTime), result);
        Assert.AreEqual(SecretScannerWarmUp.OutOfTime, result.Outcome);
        Assert.AreEqual(SecretScannerWarmUp.MostScans, scanner.Scans);
    }

    // Too long stops the same way however often it is tried.
    [TestMethod]
    public void AWarmUpTooLongIsNotScannedAgain()
    {
        var scanner = new CountingScanner(outOfTimeScans: int.MaxValue, ScanLimit.TextTooLong);

        var result = SecretScannerWarmUp.Run(scanner);

        Assert.AreEqual(new SecretScannerWarmUpResult(1, ScanLimit.TextTooLong), result);
        Assert.AreEqual(SecretScannerWarmUp.TextTooLong, result.Outcome);
        Assert.AreEqual(1, scanner.Scans);
    }

    private sealed class CountingScanner(int outOfTimeScans, ScanLimit limit) : ISecretScanner
    {
        public int Scans { get; private set; }

        public SecretScan Scan(string text)
        {
            Assert.AreEqual(SecretScannerWarmUp.Text, text);
            Scans++;
            return Scans <= outOfTimeScans
                ? new SecretScan([new SecretHit(SecretKind.ScanIncomplete, 0, text.Length)]) { Incomplete = limit }
                : SecretScan.Clean;
        }

        public JsonSecretScan ScanJson(JsonElement json) => throw new NotSupportedException("The warm-up scans text only.");
    }
}
