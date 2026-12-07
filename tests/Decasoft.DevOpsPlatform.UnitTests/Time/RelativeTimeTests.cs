using System.Globalization;
using Decasoft.DevOpsPlatform.Web.UI.Time;

namespace Decasoft.DevOpsPlatform.UnitTests.Time;

[TestClass]
public sealed class RelativeTimeTests
{
    private const string BuenosAires = "America/UTC/Buenos_Aires";
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-12-05T10:00:00Z", CultureInfo.InvariantCulture);

    [TestMethod]
    [DataRow(0, "Just now")]
    [DataRow(59, "Just now")]
    [DataRow(60, "1 min ago")]
    [DataRow(59 * 60, "59 min ago")]
    [DataRow(60 * 60, "1 h ago")]
    [DataRow((24 * 60 * 60) - 1, "23 h ago")]
    [DataRow(24 * 60 * 60, "1 day ago")]
    [DataRow(2 * 24 * 60 * 60, "2 days ago")]
    [DataRow((7 * 24 * 60 * 60) - 1, "6 days ago")]
    public void ATimeWithinAWeekSaysHowLongAgo(int secondsAgo, string expected)
    {
        var time = LocalTimeFormatter.Relative(At.AddSeconds(-secondsAgo), At, BuenosAires);

        Assert.AreEqual(expected, time.Text);
    }

    [TestMethod]
    public void AnOlderTimeShowsAsADateInTheViewersZoneAndEveryTimeKeepsItsUtcInstant()
    {
        var then = At.AddDays(-8);

        var time = LocalTimeFormatter.Relative(then, At, BuenosAires);

        Assert.AreEqual(LocalTimeFormatter.Format(then, BuenosAires), time);
        Assert.AreEqual("2026-12-05T09:59:00Z", LocalTimeFormatter.Relative(At.AddMinutes(-1), At, BuenosAires).UtcAttribute);
    }
}
