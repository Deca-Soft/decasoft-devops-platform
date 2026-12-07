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

        Assert.AreEqual(name, NotificationText.BellLabel(badge));
        Assert.AreEqual(drawn, NotificationText.Count(badge));
    }

    [TestMethod]
    public void ABellNotReadYetNamesNoCount()
    {
        Assert.AreEqual("Notifications, none unread", NotificationText.BellLabel(null));
        Assert.IsNull(NotificationText.Count(null));
    }
}
