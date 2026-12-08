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
    [DataRow("MaxMessageCharacters", "0")]
    [DataRow("MessageDeadline", "00:00:00")]
    public void AValueOfNothingStopsTheHost(string setting, string value)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { [$"Agent:{setting}"] = value });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains($"Agent:{setting}", exception.Message);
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
