using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class NotificationCleanupConfigurationTests
{
    [TestMethod]
    [DataRow("NotificationCleanup:Interval", "00:59:59", "NotificationCleanup:Interval must be from 1 hour to 7 days.")]
    [DataRow("NotificationCleanup:Interval", "7.00:00:01", "NotificationCleanup:Interval must be from 1 hour to 7 days.")]
    [DataRow("NotificationCleanup:LeaseDuration", "00:00:59", "NotificationCleanup:LeaseDuration must be from 1 minute to 1 day.")]
    [DataRow("NotificationCleanup:LeaseRenewAfter", "00:05:01", "NotificationCleanup:LeaseRenewAfter must be at least 5 seconds and at most half of NotificationCleanup:LeaseDuration.")]
    [DataRow("NotificationCleanup:LeaseRenewAfter", "00:00:04", "NotificationCleanup:LeaseRenewAfter must be at least 5 seconds and at most half of NotificationCleanup:LeaseDuration.")]
    public void TheHostRefusesToStartWithACleanupSettingOutOfItsRange(string key, string value, string message)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { [key] = value });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(message, exception.Message);
    }

    [TestMethod]
    public void TheDefaultsStart()
    {
        using var factory = new WebHostFactory();

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }
}
