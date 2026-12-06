using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class InventoryConfigurationTests
{
    private const string Subscription = "00000000-0000-0000-0000-0000000000a1";

    [TestMethod]
    [DataRow("rg-a", "rg-a")]
    [DataRow("rg-a", "RG-A")]
    public void TheHostRefusesToStartWhenAResourceGroupIsListedTwice(string first, string second)
    {
        using var factory = new WebHostFactory(settings: Groups((Subscription, first), (Subscription, second)));

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains($"Inventory:ResourceGroups lists resource group {first} of subscription {Subscription} more than once", exception.Message);
    }

    [TestMethod]
    public void TheSameNameInTwoSubscriptionsIsTwoGroups()
    {
        using var factory = new WebHostFactory(settings: Groups((Subscription, "rg-a"), ("00000000-0000-0000-0000-0000000000b2", "rg-a")));

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    [DataRow("23:59:59")]
    [DataRow("00:00:00")]
    [DataRow("-30.00:00:00")]
    public void TheHostRefusesToStartWhenScanRetentionIsUnderADay(string retention)
    {
        var settings = Groups((Subscription, "rg-a"));
        settings["Inventory:ScanRetention"] = retention;
        using var factory = new WebHostFactory(settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Inventory:ScanRetention must be at least 1 day.", exception.Message);
    }

    // Far past the limit, now - retention falls before year 1 and every pass would throw.
    [TestMethod]
    [DataRow("3650.00:00:01")]
    [DataRow("800000.00:00:00")]
    public void TheHostRefusesToStartWhenScanRetentionIsOverTenYears(string retention)
    {
        var settings = Groups((Subscription, "rg-a"));
        settings["Inventory:ScanRetention"] = retention;
        using var factory = new WebHostFactory(settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Inventory:ScanRetention must be at most 3650 days.", exception.Message);
    }

    [TestMethod]
    [DataRow("1.00:00:00")]
    [DataRow("3650.00:00:00")]
    public void AScanRetentionFromOneDayToTenYearsIsAccepted(string retention)
    {
        var settings = Groups((Subscription, "rg-a"));
        settings["Inventory:ScanRetention"] = retention;
        using var factory = new WebHostFactory(settings: settings);

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }

    [TestMethod]
    [DataRow("00:00:59")]
    [DataRow("1.00:00:01")]
    public void TheHostRefusesToStartWhenTheLeaseDurationIsOutsideAMinuteToADay(string duration)
    {
        var settings = Groups((Subscription, "rg-a"));
        settings["Inventory:LeaseDuration"] = duration;
        settings["Inventory:LeaseRenewAfter"] = "00:00:05";
        using var factory = new WebHostFactory(settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Inventory:LeaseDuration must be from 1 minute to 1 day.", exception.Message);
    }

    [TestMethod]
    [DataRow("00:00:04")]
    [DataRow("00:02:31")]
    public void TheHostRefusesToStartWhenTheLeaseRenewalIsUnderFiveSecondsOrOverHalfTheLease(string renewAfter)
    {
        var settings = Groups((Subscription, "rg-a"));
        settings["Inventory:LeaseDuration"] = "00:05:00";
        settings["Inventory:LeaseRenewAfter"] = renewAfter;
        using var factory = new WebHostFactory(settings: settings);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Inventory:LeaseRenewAfter must be at least 5 seconds and at most half of Inventory:LeaseDuration.", exception.Message);
    }

    private static Dictionary<string, string> Groups(params (string SubscriptionId, string ResourceGroup)[] groups)
    {
        var settings = new Dictionary<string, string>();
        for (var i = 0; i < groups.Length; i++)
        {
            settings[$"Inventory:ResourceGroups:{i}:SubscriptionId"] = groups[i].SubscriptionId;
            settings[$"Inventory:ResourceGroups:{i}:ResourceGroup"] = groups[i].ResourceGroup;
        }

        return settings;
    }
}
