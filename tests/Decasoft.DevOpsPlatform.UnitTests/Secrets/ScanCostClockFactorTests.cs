namespace Decasoft.DevOpsPlatform.UnitTests.Secrets;

[TestClass]
public sealed class ScanCostClockFactorTests
{
    [TestMethod]
    public void AnUnsetFactorRunsTheClockTwiceAsFast() => Assert.AreEqual(2L, ScanCostTests.ClockFactorOf(null));

    [TestMethod]
    [DataRow("1", 1L)]
    [DataRow("16", 16L)]
    public void AWholeNumberFromOneToSixteenIsTheFactor(string value, long factor) =>
        Assert.AreEqual(factor, ScanCostTests.ClockFactorOf(value));

    [TestMethod]
    [DataRow("")]
    [DataRow("0")]
    [DataRow("17")]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow(" 1")]
    [DataRow("two")]
    public void AnyOtherValueFailsNamingTheVariable(string value)
    {
        var refusal = Assert.ThrowsExactly<InvalidOperationException>(() => ScanCostTests.ClockFactorOf(value));

        Assert.Contains(ScanCostTests.ClockFactorVariable, refusal.Message);
    }
}
