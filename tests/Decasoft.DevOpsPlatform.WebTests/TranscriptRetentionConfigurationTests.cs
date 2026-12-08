using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class TranscriptRetentionConfigurationTests
{
    [TestMethod]
    [DataRow("89.00:00:00", DisplayName = "Under 90 days")]
    [DataRow("00:00:00", DisplayName = "Zero")]
    [DataRow("3651.00:00:00", DisplayName = "Over 3650 days")]
    [DataRow("365.12:00:00", DisplayName = "Not whole days")]
    public void TheHostRefusesToStartWithATranscriptRetentionOutOfItsRange(string value)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { ["Agent:TranscriptRetention"] = value });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Agent:TranscriptRetention must be a whole number of days from 90 to 3650.", exception.Message);
    }

    [TestMethod]
    [DataRow("90.00:00:00")]
    [DataRow("3650.00:00:00")]
    public void TheHostStartsWithATranscriptRetentionAtItsLimits(string value)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { ["Agent:TranscriptRetention"] = value });

        using var client = factory.CreateHttpsClient();

        Assert.IsNotNull(client);
    }
}
