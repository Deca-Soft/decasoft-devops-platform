using System.Globalization;
using Decasoft.DevOpsPlatform.Web.UI.Time;

namespace Decasoft.DevOpsPlatform.UnitTests.Time;

[TestClass]
public sealed class LocalTimeFormatterTests
{
    private const string BuenosAires = "America/UTC/Buenos_Aires";
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-12-05T10:00:00Z", CultureInfo.InvariantCulture);

    [TestMethod]
    public void ATimeShowsInTheGivenZone()
    {
        var time = LocalTimeFormatter.Format(At, BuenosAires);

        Assert.AreEqual("Dec 5, 07:00", time.Text);
    }

    [TestMethod]
    public void AnUnknownZoneFallsBackToUtcAndSaysSo()
    {
        var time = LocalTimeFormatter.Format(At, "Mars/Olympus_Mons");

        Assert.AreEqual("Dec 5, 10:00 UTC", time.Text);
    }

    [TestMethod]
    public void NoZoneFallsBackToUtcAndSaysSo()
    {
        var time = LocalTimeFormatter.Format(At, timeZoneId: null);

        Assert.AreEqual("Dec 5, 10:00 UTC", time.Text);
    }

    [TestMethod]
    [DataRow(BuenosAires)]
    [DataRow("Mars/Olympus_Mons")]
    [DataRow(null)]
    public void EveryTimeCarriesTheExactUtcTime(string? timeZoneId)
    {
        var time = LocalTimeFormatter.Format(At.AddSeconds(7), timeZoneId);

        Assert.AreEqual("2026-12-05 10:00:07 UTC", time.UtcTitle);
        Assert.AreEqual("2026-12-05T10:00:07Z", time.UtcAttribute);
    }

    [TestMethod]
    public void AnOffsetGivenWithTheTimeDoesNotChangeTheInstantShown()
    {
        var sameInstant = DateTimeOffset.Parse("2026-12-05T12:00:00+02:00", CultureInfo.InvariantCulture);

        var time = LocalTimeFormatter.Format(sameInstant, BuenosAires);

        Assert.AreEqual("Dec 5, 07:00", time.Text);
        Assert.AreEqual("2026-12-05 10:00:00 UTC", time.UtcTitle);
    }

    [TestMethod]
    public void ATimeAfterMidnightUtcCanBeTheDayBeforeInTheZone()
    {
        var time = LocalTimeFormatter.Format(DateTimeOffset.Parse("2026-12-05T02:30:00Z", CultureInfo.InvariantCulture), BuenosAires);

        Assert.AreEqual("Dec 4, 23:30", time.Text);
    }

    [TestMethod]
    [DataRow("2026-01-15T10:00:00Z", "Jan 15, 11:00")]
    [DataRow("2026-07-15T10:00:00Z", "Jul 15, 12:00")]
    public void DaylightSavingTimeFollowsTheDateOfEachTime(string utc, string shown)
    {
        var time = LocalTimeFormatter.Format(DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture), "Europe/Madrid");

        Assert.AreEqual(shown, time.Text);
    }

    [TestMethod]
    public void TheUtcZoneItselfIsAKnownZoneAndNeedsNoSuffix()
    {
        var time = LocalTimeFormatter.Format(At, "UTC");

        Assert.AreEqual("Dec 5, 10:00", time.Text);
    }

    [TestMethod]
    public void AKnownZoneIsKept()
    {
        Assert.AreEqual(BuenosAires, LocalTimeFormatter.KnownTimeZoneId(BuenosAires));
    }

    // The id comes from the browser; on Linux the runtime looks it up as a file under /usr/share/zoneinfo.
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("Mars/Olympus_Mons")]
    [DataRow("../../etc/passwd")]
    [DataRow("/etc/localtime")]
    [DataRow("America/../Europe/Madrid")]
    [DataRow("C:\\Windows\\win.ini")]
    [DataRow("America/UTC/Buenos_Aires\0")]
    [DataRow("UTC Standard Time")]
    [DataRow("America/UTC/Buenos_Aires/America/UTC/Buenos_Aires/America/UTC")]
    public void AnUnknownOrHostileZoneIsDropped(string? timeZoneId)
    {
        Assert.IsNull(LocalTimeFormatter.KnownTimeZoneId(timeZoneId));
        Assert.AreEqual("Dec 5, 10:00 UTC", LocalTimeFormatter.Format(At, timeZoneId).Text);
    }
}
