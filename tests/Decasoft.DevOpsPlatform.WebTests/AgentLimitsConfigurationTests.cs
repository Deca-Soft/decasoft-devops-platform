using Decasoft.DevOpsPlatform.Application.Conversations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class AgentLimitsConfigurationTests
{
    [TestMethod]
    [DataRow("MaxMessageCharacters", "16001", "must be from 1 to 16000")]
    [DataRow("MaxUserMessages", "201", "must be from 1 to 200")]
    [DataRow("MaxModelCallsPerMessage", "21", "must be from 1 to 20")]
    [DataRow("MaxToolCallsPerMessage", "41", "must be from 1 to 40")]
    [DataRow("MessageDeadline", "00:10:01", "must be more than zero and at most 00:10:00")]
    [DataRow("ToolTimeout", "00:01:01", "must be more than zero and at most 00:01:00")]
    [DataRow("MaxToolResultBytes", "65537", "must be from 1 to 65536")]
    public void AValueAboveItsCeilingStopsTheHost(string setting, string value, string expected)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { [$"Agent:{setting}"] = value });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains($"Agent:{setting} {expected}", exception.Message);
    }

    [TestMethod]
    public void AClaudeCredentialInTheWebHostsConfigurationStopsTheWebHost()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { ["Claude:Credential:Secret"] = "not-a-real-credential" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Claude:Credential:Secret is set", exception.Message);
        Assert.DoesNotContain("not-a-real-credential", exception.Message);
    }

    [TestMethod]
    [DataRow("MaxMessageCharacters", "0")]
    [DataRow("MessageDeadline", "00:00:00")]
    public void AValueOfNothingStopsTheHost(string setting, string value)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { [$"Agent:{setting}"] = value });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains($"Agent:{setting}", exception.Message);
    }

    [TestMethod]
    [DataRow("00:03:15", "00:03:00", "00:00:30", "Agent:LeaseDuration must be more than Agent:ModelCallTimeout plus 15 seconds.", DisplayName = "Lease not above the model call timeout plus 15 s")]
    [DataRow("00:01:30", "00:01:00", "00:00:20", "Agent:LeaseDuration must be more than the tool-call timeout (75 seconds) plus 15 seconds.", DisplayName = "Lease not above the tool-call timeout plus 15 s")]
    [DataRow("00:03:30", "00:03:00", "00:00:53", "Agent:LeaseRenewAfter must be at most a quarter of Agent:LeaseDuration.", DisplayName = "Renewal above a quarter of the lease")]
    public void ALeaseSettingThatBreaksItsStartUpRuleStopsTheHost(string leaseDuration, string modelCallTimeout, string leaseRenewAfter, string expected)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Agent:LeaseDuration"] = leaseDuration,
            ["Agent:ModelCallTimeout"] = modelCallTimeout,
            ["Agent:LeaseRenewAfter"] = leaseRenewAfter,
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains(expected, exception.Message);
    }

    [TestMethod]
    public void TheHostStartsWithTheLeaseJustAboveEachRule()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Agent:LeaseDuration"] = "00:01:31",
            ["Agent:ModelCallTimeout"] = "00:01:15",
            ["Agent:LeaseRenewAfter"] = "00:00:22.750",
            ["Agent:ClaimWait"] = "00:00:25",
        });

        using var client = factory.CreateHttpsClient();

        Assert.AreEqual("00:01:31|00:01:15|00:00:22.7500000|00:00:25", string.Join('|',
            factory.Services.GetRequiredService<AgentLimits>().LeaseDuration.ToString("c"),
            factory.Services.GetRequiredService<AgentLimits>().ModelCallTimeout.ToString("c"),
            factory.Services.GetRequiredService<AgentLimits>().LeaseRenewAfter.ToString("c"),
            factory.Services.GetRequiredService<AgentLimits>().ClaimWait.ToString("c")));
    }

    [TestMethod]
    public void TheHostStartsWithEveryLimitAtItsCeilingAndReadsThemThroughOneType()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Agent:Enabled"] = "false",
            ["Agent:MaxMessageCharacters"] = "16000",
            ["Agent:MaxUserMessages"] = "200",
            ["Agent:MaxModelCallsPerMessage"] = "20",
            ["Agent:MaxToolCallsPerMessage"] = "40",
            ["Agent:MessageDeadline"] = "00:10:00",
            ["Agent:ToolTimeout"] = "00:01:00",
            ["Agent:MaxToolResultBytes"] = "65536",
        });

        using var client = factory.CreateHttpsClient();
        var limits = factory.Services.GetRequiredService<AgentLimits>();

        Assert.AreEqual("False|16000|200|20|40|00:10:00|00:01:00|65536", string.Join('|',
            limits.Enabled, limits.MaxMessageCharacters, limits.MaxUserMessages, limits.MaxModelCallsPerMessage, limits.MaxToolCallsPerMessage,
            limits.MessageDeadline.ToString("c"), limits.ToolTimeout.ToString("c"), limits.MaxToolResultBytes));
    }

    [TestMethod]
    public void WithoutConfigurationTheLimitsAreTheDesignsDefaults()
    {
        using var factory = new WebHostFactory();

        using var client = factory.CreateHttpsClient();
        var limits = factory.Services.GetRequiredService<AgentLimits>();

        Assert.AreEqual("True|4000|40|8|16|00:05:00|00:00:15|24576", string.Join('|',
            limits.Enabled, limits.MaxMessageCharacters, limits.MaxUserMessages, limits.MaxModelCallsPerMessage, limits.MaxToolCallsPerMessage,
            limits.MessageDeadline.ToString("c"), limits.ToolTimeout.ToString("c"), limits.MaxToolResultBytes));
    }
}
