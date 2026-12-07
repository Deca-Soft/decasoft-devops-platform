using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Web.UI.Notifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Shell;

[TestClass]
public sealed class NotificationTextTests
{
    [TestMethod]
    [DataRow(0, false, "Notifications, none unread", null)]
    [DataRow(1, false, "1 unread notification", "1")]
    [DataRow(3, false, "3 unread notifications", "3")]
    [DataRow(99, false, "99 unread notifications", "99")]
    [DataRow(99, true, "More than 99 unread notifications", "99+")]
    public void TheBellNamesItsCountInWordsAndDrawsItCappedAt99(int unread, bool more, string name, string? drawn)
    {
        var badge = new NotificationBadgeDto(UserId: 7, unread, more);

        Assert.AreEqual(name, NotificationText.BellLabel(badge, unavailable: false));
        Assert.AreEqual(drawn, NotificationText.Count(badge, unavailable: false));
    }

    [TestMethod]
    public void ABellNotReadYetClaimsNoCountNotEvenNone()
    {
        Assert.AreEqual("Notifications", NotificationText.BellLabel(null, unavailable: false));
        Assert.IsNull(NotificationText.Count(null, unavailable: false));
    }

    [TestMethod]
    public void ABellWhoseReadFailedSaysItsCountIsUnavailableWhateverItReadBefore()
    {
        var earlier = new NotificationBadgeDto(UserId: 7, 3, MoreThanCounted: false);

        Assert.AreEqual("Notifications, count unavailable", NotificationText.BellLabel(earlier, unavailable: true));
        Assert.AreEqual("Notifications, count unavailable", NotificationText.BellLabel(null, unavailable: true));
        Assert.IsNull(NotificationText.Count(earlier, unavailable: true));
    }
}
