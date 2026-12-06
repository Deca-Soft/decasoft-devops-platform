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
